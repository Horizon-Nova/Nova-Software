using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HelixStudio.Contract;
using InSpecTool.Logic;
using InSpecTool.Service;

namespace InSpecTool;

/// <summary>InSpecTool 的量測頁：左邊條碼與欄位，右邊量測程式與最近執行；先確認再填與跑完的結果蓋在整頁上</summary>
/// <remarks>畫面上的控制器：使用者的一個動作一支，交給 InspecService，拿回來的 Model 整份綁上（DataContext 只在畫面顯示出來時與每一個動作的最後設）。
/// 會留下紀錄的動作（執行、停止、重新查找）記進平台的日誌。畫面上每一格都在 XAML 綁著 Model，這裡不改任何一格；標籤與說明的字寫在 XAML。</remarks>
public partial class Measure : UserControl, ITool, IData, IActions, IArchive
{
    /// <summary>平台載入後塞進來的保險箱；這支工具用不到，只為符合合約</summary>
    public ISecrets Secrets { get; set; } = null!;

    /// <summary>平台載入後塞進來的資料庫連線</summary>
    public string Connection { get; set; } = string.Empty;

    /// <summary>平台載入後塞進來的日誌</summary>
    public IActionLog Actions { get; set; } = null!;

    /// <summary>平台載入後塞進來的封存</summary>
    public IArchiveReader Archive { get; set; } = null!;

    /// <summary>這支工具的串接；第一次顯示出來時照平台塞進來的連線與封存建立</summary>
    private InspecService? service;

    /// <summary>InSpec 寫入那個檔時 Windows 送來的通知</summary>
    private FileSystemWatcher? watcher;

    /// <summary>條碼停止輸入多久後開始解析（畫布指定的條碼解析間隔）</summary>
    private readonly DispatcherTimer pause = new();

    /// <summary>歸檔視窗；沒開著是 null</summary>
    private Manual? manual;

    /// <summary>先確認再填那一個視窗蓋著時，等操作員按確認填入或停止</summary>
    private DispatcherFrame? asking;

    /// <summary>現在綁著的那一份</summary>
    private InspecLogic.MeasureModel Model => (InspecLogic.MeasureModel)DataContext;

    /// <summary>備好這一頁：條碼停手就解析；設定頁改了設定就照新的設定重新擺</summary>
    public Measure()
    {
        InitializeComponent();

        pause.Tick += (_, _) => Parsed();
        Setup.Changed += (_, _) => Dispatcher.BeginInvoke(Settled, DispatcherPriority.Background);
    }

    #region 量測

    /// <summary>量測頁顯示出來（第一次打開、切回這支工具）：照 vw_inspec 擺一次，開始聽 InSpec 寫入，收下還沒收的，掃一次搜尋資料夾；藏起來時先不聽；正在跑時只接著聽，跑完自己會擺</summary>
    /// <param name="sender">這一頁</param>
    /// <param name="e">顯示或藏起來</param>
    private async void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 藏起來：先不聽 InSpec 寫入，再顯示出來時接著收
        if (!IsVisible)
        {
            if (watcher is not null) watcher.EnableRaisingEvents = false;
            return;
        }

        // 正在跑：接著聽，不在畫面上時寫進來的接著收
        if (DataContext is InspecLogic.MeasureModel { running: true })
        {
            watcher!.EnableRaisingEvents = true;
            Received();
            return;
        }

        // 上次沒有收尾的記下來、InSpec 寫入的檔所在的資料夾建起來，再照 vw_inspec 擺一次：打過的欄位值與最近執行的搜尋留著
        service ??= new InspecService(Connection, Archive);
        service.LoadOpen();
        DataContext = service.LoadPage(DataContext as InspecLogic.MeasureModel, string.Empty, null, true, null);

        // InSpec 寫入那個檔就收下來（Windows 的檔案通知）；聽的是設定裡現在的那個檔
        watcher?.Dispose();
        watcher = new FileSystemWatcher(Path.GetDirectoryName(Model.input_file)!, Path.GetFileName(Model.input_file))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        watcher.Changed += (_, _) => Dispatcher.BeginInvoke(Received, DispatcherPriority.Background);
        watcher.Created += (_, _) => Dispatcher.BeginInvoke(Received, DispatcherPriority.Background);

        // 平台關著時 InSpec 寫進去的先收下來；等著歸檔的一打開就跳出歸檔視窗
        Received();

        // 游標放進條碼框：等這一頁真的擺上畫面之後才給得進去（顯示出來的那一刻還不能拿焦點）；歸檔視窗跳著時不搶它的焦點
        _ = Dispatcher.BeginInvoke(() => new[] { manual }.Where(one => one is null).ToList().ForEach(_ => Barcode.Focus()), DispatcherPriority.Input);

        // 掃一次搜尋資料夾；掃不了（例：有一層沒有權限開）就回到掃之前的樣子，錯誤照樣往上交給平台
        var before = Model;
        DataContext = service.LoadScanning(Model);
        try
        {
            await service.LoadScan();
            DataContext = service.LoadPage(Model, "scan", null, true, null);
        }
        catch (Exception)
        {
            DataContext = before;
            throw;
        }
    }

    /// <summary>設定頁改了一項設定或欄位結構（改設定要立即生效）：沒在跑就照新的設定重新掃搜尋資料夾、重新擺；在跑就等跑完（跑完自己會照新的擺）</summary>
    private async void Settled()
    {
        if (service is null || DataContext is not InspecLogic.MeasureModel { running: false, scanning: false } before) return;

        DataContext = service.LoadScanning(Model);
        try
        {
            await service.LoadScan();
            DataContext = service.LoadPage(Model, "scan", null, true, null);
        }
        catch (Exception)
        {
            DataContext = before;
            throw;
        }
    }

    /// <summary>打了條碼（掃描器或手打寫進 Model 時）：條碼停止輸入「條碼解析間隔」那麼久之後才解析，打到一半不動欄位</summary>
    /// <param name="sender">條碼框</param>
    /// <param name="e">這一次寫進 Model</param>
    private void Typed(object sender, System.Windows.Data.DataTransferEventArgs e)
    {
        pause.Stop();
        pause.Interval = TimeSpan.FromMilliseconds(Model.interval);
        pause.Start();
    }

    /// <summary>條碼停手了：開頭的 | 去掉、含 _ 擋下、以 | 分段依序填入每一個欄位，找量測程式</summary>
    private void Parsed()
    {
        pause.Stop();

        if (Model.running) return;

        DataContext = service!.LoadPage(Model, "barcode", null, false, null);
    }

    /// <summary>改了一個欄位（離開那一格）：條碼跟著欄位的值，重新找量測程式</summary>
    /// <param name="sender">那一格</param>
    /// <param name="e">離開這一格</param>
    private void Edited(object sender, RoutedEventArgs e)
    {
        if (Model.running) return;

        DataContext = service!.LoadPage(Model, "fields", null, false, null);
    }

    /// <summary>清除：條碼與每一個欄位都清空，游標回條碼框</summary>
    /// <param name="sender">清除</param>
    /// <param name="e">這一次點擊</param>
    private void Clear(object sender, RoutedEventArgs e)
    {
        pause.Stop();
        DataContext = service!.LoadPage(Model, "barcode", string.Empty, false, null);
        Barcode.Focus();
        Barcode.SelectAll();
    }

    /// <summary>重新查找：重新掃一次搜尋資料夾，再照欄位現在的值找；掃的時候清單寫查找中</summary>
    /// <param name="sender">重新查找</param>
    /// <param name="e">這一次點擊</param>
    private async void Again(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("重新查找量測程式", "InspecLogic.Scan", ("搜尋資料夾", Model.search_folder));
        var before = Model;

        try
        {
            DataContext = service!.LoadScanning(Model);
            await service.LoadScan();
            DataContext = service.LoadPage(Model, "scan", null, true, null);
            act.Done();
        }
        catch (Exception error)
        {
            // 掃不了：回到掃之前的樣子（不停在「查找中…」），錯誤記進日誌、交給平台掛在上方
            DataContext = before;
            act.Fail(error);
            throw;
        }
    }

    /// <summary>按下中間的分隔要開始拖：拖的時候左欄最窄 280，最寬到右欄還留得下 630（只在拖的時候限制；視窗變窄時左欄照原本的寬，右欄跟著變窄）</summary>
    /// <param name="sender">分隔</param>
    /// <param name="e">按下滑鼠</param>
    private void Dragging(object sender, MouseButtonEventArgs e)
    {
        // 分隔開始拖的那一刻就照左右兩欄的最小、最大寬度算拖得到哪裡，所以先把最寬設好、排一次版
        LeftColumn.MaxWidth = Math.Max(LeftColumn.MinWidth, ActualWidth - 12 - 630);
        UpdateLayout();
    }

    /// <summary>拖完中間的分隔：拿掉拖的時候的最寬限制，記住左欄多寬，下次打開照這個寬度</summary>
    /// <param name="sender">分隔</param>
    /// <param name="e">這一次拖曳</param>
    private void Resized(object sender, DragCompletedEventArgs e)
    {
        LeftColumn.MaxWidth = double.PositiveInfinity;
        service!.LoadRemember("leftWidth", (decimal)Math.Round(LeftColumn.ActualWidth), null);
        DataContext = service.LoadPage(Model, string.Empty, null, false, null);
    }

    /// <summary>清單上按鍵：Enter 執行選中的那一支；跑的時候上下鍵不換選到的那一列</summary>
    /// <param name="sender">清單</param>
    /// <param name="e">按下的鍵</param>
    private void ProgramKey(object sender, KeyEventArgs e)
    {
        if (Model.running)
        {
            e.Handled = e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter;
            return;
        }

        if (e.Key != Key.Enter) return;

        e.Handled = true;
        Run(Model.selected);
    }

    /// <summary>跑的時候點清單：不換選到的那一列，只有執行中那一列的「停止」按得到</summary>
    /// <param name="sender">清單</param>
    /// <param name="e">按下滑鼠</param>
    private void ProgramPress(object sender, MouseButtonEventArgs e)
    {
        if (!Model.running) return;

        e.Handled = !(e.OriginalSource is DependencyObject hit && FindButton(hit));
    }

    /// <summary>點兩下一列：執行那一支</summary>
    /// <param name="sender">那一列</param>
    /// <param name="e">這一次點擊</param>
    private void RunTwice(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject hit && FindButton(hit)) return;

        Run(((FrameworkElement)sender).DataContext as InspecLogic.ProgramItem);
    }

    /// <summary>選到的那一列的「執行」</summary>
    /// <param name="sender">執行</param>
    /// <param name="e">這一次點擊</param>
    private void RunPicked(object sender, RoutedEventArgs e)
    {
        Run(((FrameworkElement)sender).DataContext as InspecLogic.ProgramItem);
    }

    /// <summary>執行量測：先確認直接填的欄位都有值，開副本、自動填提示、InSpec 跑完才歸檔；跑的時候左邊不能改，跑完清單上方寫結果，照設定蓋上這一次的結果；按了停止就回條碼框</summary>
    /// <param name="program">要跑的那一支；沒選是 null</param>
    private async void Run(InspecLogic.ProgramItem? program)
    {
        if (program is null || Model.running) return;

        var act = Actions.Start("執行量測", "InspecLogic.Run", ("程式", program.program_name), ("條碼", Model.barcode));
        var before = Model;

        try
        {
            pause.Stop();
            DataContext = service!.LoadRunning(Model);
            var ran = await service.LoadRun(Model, program, Ask);
            DataContext = service.LoadPage(Model, string.Empty, null, true, ran);

            // 照結果記做完：歸檔了是成功；開不了、停止、沒有歸檔記原因（Logic 交回的：vw_inspec 寫好的字，或系統回報的原文）
            if (ran.kind == "success") act.Done();
            if (ran.kind != "success") act.Fail(ran.message);
        }
        catch (Exception error)
        {
            // 跑到一半出錯：回到按下執行之前的樣子（不停在「執行中」），錯誤記進日誌、交給平台掛在上方
            DataContext = before;
            act.Fail(error);
            throw;
        }

        // 蓋上結果就把焦點放在關閉；沒有蓋就回條碼框
        if (Model.result is not null)
        {
            CloseButton.Focus();
            return;
        }

        Barcode.Focus();
        Barcode.SelectAll();
    }

    /// <summary>停止（執行中那一列、確認視窗）：關掉 InSpec、不歸檔，最近執行多一列寫已停止；確認視窗蓋著就收起來</summary>
    /// <param name="sender">停止</param>
    /// <param name="e">這一次點擊</param>
    private void Stop(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("停止量測", "InspecLogic.Stop", ("程式", Model.selected?.program_name ?? string.Empty));

        try
        {
            service!.LoadStop();
            DataContext = service.LoadAsked(Model);
            if (asking is not null) asking.Continue = false;
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>勾了或取消結果左下角的勾選框：記下下次跑完要不要顯示結果</summary>
    /// <param name="sender">勾選框</param>
    /// <param name="e">這一次點擊</param>
    private void ResultDisplay(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("改工具設定", "InspecLogic.Display", ("設定", "showResult"), ("值", $"{Model.result?.enabled}"));

        try
        {
            service!.LoadDisplay(Model);
            DataContext = service.LoadPage(Model, string.Empty, null, false, null);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>關掉這次的結果，游標回條碼框</summary>
    /// <param name="sender">關閉</param>
    /// <param name="e">這一次點擊</param>
    private void CloseResult(object sender, RoutedEventArgs e)
    {
        DataContext = service!.LoadPage(service.LoadClosed(Model), string.Empty, null, false, null);
        Barcode.Focus();
        Barcode.SelectAll();
    }

    /// <summary>結果蓋著的時候按 Esc 就是關閉</summary>
    /// <param name="sender">結果那一層</param>
    /// <param name="e">按下的鍵</param>
    private void ResultKeys(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        e.Handled = true;
        CloseResult(sender, e);
    }

    /// <summary>InSpec 問到「先確認再填」的欄位：把 HelixStudio 叫到 InSpec 前面、蓋上確認視窗，游標在值上、全選，等操作員按確認填入（或停止），交回確認後的值；按了停止是 null</summary>
    /// <param name="name">欄位名稱</param>
    /// <param name="prompt">InSpec 的提示文字</param>
    /// <param name="value">條碼帶出來的值</param>
    private string? Ask(string name, string prompt, string value)
    {
        DataContext = service!.LoadAsking(Model, name, prompt, value);

        // InSpec 開起來會蓋住整個畫面：不叫到前面，操作員只看得到 InSpec 空著的提示框（2026-11-17 VM）
        var window = Window.GetWindow(this);
        window?.Activate();
        new[] { window }.OfType<Window>().Where(one => !one.IsActive).ToList().ForEach(one => { one.Topmost = true; one.Topmost = false; });
        ConfirmValue.Focus();
        ConfirmValue.SelectAll();

        asking = new DispatcherFrame();
        Dispatcher.PushFrame(asking);
        asking = null;

        var confirmed = Model.confirm?.value.Trim();
        DataContext = service.LoadAsked(Model);

        return confirmed;
    }

    /// <summary>在確認視窗裡打字：框下面的原因拿掉</summary>
    /// <param name="sender">值</param>
    /// <param name="e">這一次寫進 Model</param>
    private void ConfirmTyped(object sender, System.Windows.Data.DataTransferEventArgs e)
    {
        if (Model.confirm is not { empty: true } now) return;

        DataContext = service!.LoadAsking(Model, now.name, now.prompt, now.value);
    }

    /// <summary>確認填入：值是空的不送，原因寫在框下面；有值就讓 InSpec 接著跑</summary>
    /// <param name="sender">確認填入</param>
    /// <param name="e">這一次點擊</param>
    private void ConfirmDone(object sender, RoutedEventArgs e)
    {
        DataContext = service!.LoadConfirmed(Model);

        if (Model.confirm is { done: true } && asking is not null) asking.Continue = false;
    }

    /// <summary>確認視窗：Enter 就是確認填入；Esc 不關，不跑了按停止</summary>
    /// <param name="sender">值或確認填入</param>
    /// <param name="e">按下的鍵</param>
    private void ConfirmKeys(object sender, KeyEventArgs e)
    {
        e.Handled = e.Key is Key.Enter or Key.Escape;

        if (e.Key == Key.Enter) ConfirmDone(sender, e);
    }

    #endregion

    #region 最近執行

    /// <summary>最近執行那張表的工具列換了搜尋或日子（打字、從日曆選了日子、清除搜尋），或封存資料夾連不到時按了重試：照工具列上的字再看一次</summary>
    /// <param name="sender">最近執行那張表</param>
    /// <param name="e">搜尋框與兩個日期框現在的字</param>
    private void Filtered(object? sender, Table.Act e)
    {
        DataContext = service!.LoadPage(service.LoadSearched(Model, e.Text, e.From, e.To), string.Empty, null, true, null);
    }

    /// <summary>調了最近執行那張表（欄的順序、寬度、隱藏、凍結、排序）：記下來，下次打開照這樣</summary>
    /// <param name="sender">最近執行那張表</param>
    /// <param name="e">新的版面</param>
    private void Arranged(object? sender, Table.Act e)
    {
        service!.LoadRemember("recentLayout", null, e.Text);
        DataContext = service.LoadPage(Model, string.Empty, null, false, null);
    }

    #endregion

    #region 歸檔視窗

    /// <summary>InSpec 寫入了（Windows 的檔案通知、顯示出來時）：每一筆記下來，再照 vw_inspec 擺一次；有等著歸檔的就打開歸檔視窗，開著就換成它；
    /// 那個檔被別的程式開著收不下來：記進日誌，系統回報的原文蓋在整頁上</summary>
    private void Received()
    {
        var received = service!.LoadReceive(Model);
        DataContext = service.LoadPage(Model, string.Empty, null, true, null);

        if (received.kind == "error")
        {
            Actions.Start("收下 InSpec 寫入", "InspecLogic.Receive", ("檔案", Model.input_file)).Fail(received.message);
            DataContext = service.LoadRefused(Model, received);
        }

        if (Model.pending == 0) return;

        if (manual is null)
        {
            manual = new Manual(service, Actions) { Owner = Window.GetWindow(this) };
            manual.Closed += (_, _) => manual = null;
            manual.Archived += (_, _) => DataContext = service.LoadPage(Model, string.Empty, null, true, null);
            manual.Show();
        }

        manual.Shown();
    }

    #endregion

    #region 對照

    /// <summary>點的地方在不在一顆按鈕上（點兩下「執行」「停止」不算點兩下那一列）</summary>
    /// <param name="hit">點到的那一個元素</param>
    private static bool FindButton(DependencyObject? hit) =>
        hit is not null && (hit is ButtonBase || (hit is Visual && FindButton(VisualTreeHelper.GetParent(hit))));

    #endregion
}
