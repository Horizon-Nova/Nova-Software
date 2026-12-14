using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Service;
using HelixStudio.Views;

namespace HelixStudio;

/// <summary>這個應用程式：啟動時讀一次連線與設定，直接開主視窗（進平台不用授權）</summary>
public partial class App : Application
{
    /// <summary>字級四階原本多大：第一次套用時記下來，之後每次都從原本的大小乘倍率</summary>
    private readonly Dictionary<string, double> baseline = [];

    /// <summary>這台電腦的資料庫連線：啟動時從保險箱讀一次，每一個 Store 與要用資料庫的工具都用這一份；要換就重啟</summary>
    public static string Connection { get; private set; } = string.Empty;

    /// <summary>現在的那一份設定：啟動時與改過設定時讀一次</summary>
    public static SettingsLogic.SetupView Setup { get; private set; } = new();

    /// <summary>平台自己的使用者動作記進日誌用的那一份（不掛在任何一支工具底下）</summary>
    public static Contract.IActionLog Actions { get; } = new Journal();

    /// <summary>這台電腦這個帳號只開一個平台：兩個同時開，工具會各做一次同一件事（例如同一筆 InSpec 結果記兩次）</summary>
    private static readonly Mutex Only = new(true, @"Local\HelixStudio", out First);

    /// <summary>這一個是不是第一個開起來的</summary>
    private static readonly bool First;

    /// <summary>開起來：權限與只開一份、讀資料庫連線、補上這台電腦的設定、照設定套用一次，開主視窗</summary>
    /// <param name="e">啟動參數</param>
    protected override void OnStartup(StartupEventArgs e)
    {
        // 換一個權限重開（例如軟體監控的「以系統管理員重新開啟」）：命令列帶著舊的那一份的 PID，等它關掉、接手同一把鎖
        var after = e.Args.SkipWhile(one => one != "--after").Skip(1).Select(one => int.TryParse(one, out var pid) ? pid : 0).FirstOrDefault();
        var admin = Elevation.Administrator();

        // 操作員同意過一次（這一份是那次 UAC 提權起來的，帶著 --register-elevation）：把提權登記成工作排程器的工作，之後每次開起來就是系統管理員
        new[] { 0 }.Where(_ => admin && e.Args.Contains("--register-elevation")).ToList().ForEach(_ => Elevation.Register());

        // 一般權限、而且提權的工作已經登記：已經有一份開著就叫它回前面，否則請工作排程器把系統管理員那一份叫起來，這一份結束；叫不動才照一般權限開下去
        if (!admin && Elevation.Scheduled() && (Elevation.Bring() > 0 || Elevation.Run(Environment.ProcessId)))
        {
            Shutdown();
            return;
        }

        // 等舊的那一份關掉、放開鎖；拿不到鎖就是已經開著一個：叫它回前面，這一個不開
        var first = First || (after > 0 && Elevation.Take(Only, after));

        if (!first)
        {
            Elevation.Bring();
            Shutdown();
            return;
        }

        // 這台電腦的資料庫連線：啟動時讀一次
        Connection = Vault.Connection();

        // 補上這台電腦的套件庫資料夾建議值。這也是第一次碰資料庫，放在另一條執行緒做，做完看它有沒有出錯
        var filling = Task.Run(() => new SettingsService().LoadFilled());

        Task.WhenAny(filling).Wait();

        var failed = filling.Exception?.InnerExceptions.ToList() ?? [];

        // 不是連不上的錯誤照樣丟出去
        failed.Where(one => one is not (DbException or InvalidOperationException)).Take(1).ToList().ForEach(one => ExceptionDispatchInfo.Capture(one).Throw());

        // 這台電腦的資料庫用不了（沒有連線資訊、服務沒在執行、被移除、安裝沒做完少了資料表）：寫出資料庫自己的原文、說怎麼修，不往下開（錯誤也記不進日誌）
        if (failed.Count > 0)
        {
            MessageBox.Show(
                $"HelixStudio 的資料庫用不了：\n\n{failed[0].GetBaseException().Message}\n\n再執行一次 HelixStudio 安裝檔，它會把資料庫補好；資料都還在。",
                "HelixStudio", MessageBoxButton.OK, MessageBoxImage.Warning);

            Shutdown();
            return;
        }

        // 沒人接住的錯誤：畫面執行緒的由 Fail 接；背景執行緒與沒人等的工作也一樣記進日誌
        AppDomain.CurrentDomain.UnhandledException += (_, one) => Logged((Exception)one.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, one) =>
        {
            Logged(one.Exception);
            one.SetObserved();
        };

        Apply();

        base.OnStartup(e);

        new MainWindow().Show();

        // 畫面卡住不是例外，上面兩種都接不到：看門狗看到畫面執行緒一直忙超過 5 秒就記一筆 HelixStudio 自己那一刻的狀況（寫不進去時掛在頂端）
        Watchdog.Start(Dispatcher, stall => Journal.Kept(() => new LogService().LoadHung(stall)));

        // 過完的月份封存成檔：在背景做，不擋著開平台；有該封存的月份才記進日誌（寫不成的那幾個月紀錄還在資料庫，下次開再封存）
        Task.Run(() =>
        {
            try
            {
                var archive = new ArchiveService();
                var due = archive.LoadDue();

                due.Take(1).ToList().ForEach(_ =>
                {
                    var act = Actions.Start("封存紀錄", "ArchiveLogic.Archive", ("月份", string.Join("、", due)));

                    try
                    {
                        var answer = archive.LoadArchived();

                        new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
                        // 寫不成：有錯誤原文（資料夾連不到、沒有權限）就連整條呼叫堆疊一起記，沒有就記原因
                        answer.faults.Take(1).ToList().ForEach(act.Fail);
                        new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
                    }
                    catch (Exception error)
                    {
                        act.Fail(error);
                        throw;
                    }
                });
            }
            catch (Exception error) when (error is DbException or InvalidOperationException)
            {
                Report(error.Message);
            }
        });
    }

    /// <summary>照設定把畫面與這台裝置擺成該有的樣子：啟動時做一次，使用者改了設定也做一次</summary>
    /// <remarks>顏色、圖示寫在 App.xaml，這裡只照設定換掉會變的那幾個值。</remarks>
    public void Apply()
    {
        // 這一次的設定：開機自動啟動、螢幕不休眠已經照它擺好
        var setup = new SettingsService().LoadApplied();

        Setup = setup;

        // 高對比：文字與框線換成對比更高的那一組；關掉時換回平常那一組
        var ink = (ResourceDictionary)Resources[setup.contrast ? "ContrastInk" : "PlainInk"];

        ink.Keys.OfType<string>().ToList().ForEach(one => Resources[one] = ink[one]);

        // 字級四階原本多大，第一次套用時記下來，之後每次都從原本的大小乘倍率，不會愈套愈大
        Sized.Where(one => !baseline.ContainsKey(one)).ToList().ForEach(one => baseline[one] = (double)Resources[one]);
        Sized.ToList().ForEach(one => Resources[one] = baseline[one] * setup.scale);

        // 按鈕與輸入框的高度：比框裡那一行字大一階（內文行高 × 1.25），文字放大時跟著放大；大按鈕模式再墊到它的高度
        Resources["ControlHeight"] = Math.Max(setup.height, Math.Round((double)Resources["TextLine"] * Step));
    }

    /// <summary>接住沒人處理的失誤：程式不終止，原文掛在畫面上並給一條出路，記進日誌</summary>
    /// <param name="sender">送出這件事的來源</param>
    /// <param name="e">這一次失誤</param>
    private void Fail(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 先記進日誌，掛到畫面時再出錯也留得下原本那一次
        Logged(e.Exception);

        e.Handled = true;

        // 已經擺好畫面的視窗才有地方掛（視窗開到一半出錯時，它還沒有 Model）
        var shown = Windows.OfType<MainWindow>().Where(one => one.DataContext is CatalogLogic.ShellView).ToList();

        // 連不上資料庫（整條例外鏈裡有資料庫或連線的錯）掛「連不上資料庫」那一條，停到重試讀到；其他的掛「出錯了」那一條：哪一個動作沒做完、真正的原因、日誌裡那一筆
        var unreachable = Unreachable(e.Exception);

        shown.Where(_ => unreachable).ToList().ForEach(one => one.Fail(Cause(e.Exception).Message));
        shown.Where(_ => !unreachable).ToList().ForEach(one => one.Broke(Journal.ActionOf(e.Exception), e.Exception.GetBaseException().Message, LogLogic.RowOf(e.Exception)));

        // 一個擺好的視窗都沒有（開到一半就出錯）：沒有地方掛，照實說出來、關掉，不留一個看不到的程式在背景
        if (shown.Count == 0)
        {
            MessageBox.Show($"HelixStudio 開到一半出錯，沒有開起來：\n\n{e.Exception.Message}", "HelixStudio", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
        }
    }

    /// <summary>把一次錯誤記進日誌；資料庫連不上時記不進去，就把記不進去的原因也掛到畫面上，不讓記錄本身把平台關掉</summary>
    /// <remarks>動作做到一半出錯時，工具或平台自己已經連同那一次的輸入記過了（<see cref="Contract.IAction.Fail(Exception)"/>），這裡不再記一次。</remarks>
    /// <param name="error">這一次錯誤</param>
    private void Logged(Exception error)
    {
        var fresh = new[] { error }.Where(one => !LogLogic.Logged(one)).ToList();
        var logging = Task.Run(() => fresh.ForEach(one => new LogService().LoadFailed(one, null)));

        Task.WhenAny(logging).Wait();

        var unsaved = logging.Exception?.InnerExceptions.ToList() ?? [];

        unsaved.Where(one => one is DbException or InvalidOperationException).ToList().ForEach(one => Report(Cause(one).Message));

        unsaved.Where(one => one is not (DbException or InvalidOperationException)).Take(1).ToList()
            .ForEach(one => ExceptionDispatchInfo.Capture(one).Throw());
    }

    /// <summary>讀不到、寫不進資料庫：原文掛到主視窗頂端（停到重試讀到為止）；哪一條執行緒呼叫都可以</summary>
    /// <param name="detail">系統回報的原文</param>
    public static void Report(string detail) =>
        Current?.Dispatcher.BeginInvoke(() => Current.Windows.OfType<MainWindow>().Where(one => one.DataContext is CatalogLogic.ShellView).ToList().ForEach(one => one.Fail(detail)));

    /// <summary>連不上資料庫時掛出來的原文：例外鏈裡第一個資料庫的錯（例：Failed to connect to 127.0.0.1:5433），不寫外面包著的「可能是暫時的錯誤」</summary>
    /// <param name="error">那一個錯誤</param>
    private static Exception Cause(Exception error) =>
        error is DbException || error.InnerException is null ? error : Cause(error.InnerException);

    /// <summary>這個錯誤是連不上資料庫（整條例外鏈裡有資料庫或網路連線的錯）</summary>
    /// <param name="error">那一個錯誤</param>
    private static bool Unreachable(Exception? error) =>
        error is not null && (error is DbException or System.Net.Sockets.SocketException || Unreachable(error.InnerException));

    #region 對照

    /// <summary>一階：框比裡面那一行字大多少</summary>
    private const double Step = 1.25;

    /// <summary>會跟著文字大小一起放大的每一個代幣</summary>
    private static IReadOnlyCollection<string> Sized { get; } =
        ["Text", "Title", "Special", "TextLine", "TitleLine", "SpecialLine"];

    #endregion
}
