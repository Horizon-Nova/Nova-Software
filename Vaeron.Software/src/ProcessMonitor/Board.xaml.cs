using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using HelixStudio.Contract;
using ProcessMonitor.Logic;
using ProcessMonitor.Service;

namespace ProcessMonitor;

/// <summary>軟體監控的監控台（控制器）：使用者的一個動作一支，記進日誌、交給 MonitorService，拿回來的監控台整份綁上（DataContext）</summary>
/// <remarks>
/// 畫面上會變的每一格都綁著 MonitorLogic.BoardView，這裡不改任何一格；DataContext 只在三種時候換：畫面顯示出來、做完一個動作、Windows 通知有事發生（程序開始或結束、事件檢視器寫進一筆）。
/// 不定時量：CPU、記憶體、網路用量與沒有回應的偵測只在上面三種時候更新。量、查、寫都在背景執行緒，畫面執行緒不等它們。
/// 量不到、做到一半出錯（例如資料庫連不上）由平台接住、記進日誌。
/// </remarks>
public partial class Board : UserControl, IData, IShow, IActions, ILogs
{
    private MonitorService? service;

    /// <summary>每要一次監控台加一；回來的不是最後要的那一次就不換上</summary>
    private int version;

    /// <summary>Windows 通知來時正在量：量完再量一次（通知很密時只排一次）</summary>
    private bool measuring;

    private bool again;

    /// <summary>畫面送給 Logic 的：點的、看的、搜尋的、專注對話框上填的（Logic 原樣帶回監控台，畫面照它顯示）</summary>
    private string picked = string.Empty;

    private bool machine;

    private string programQuery = string.Empty;

    private string machineQuery = string.Empty;

    private string tab = "box";

    private string boxQuery = string.Empty;

    private MonitorLogic.FocusDraft? draft;

    /// <summary>現在綁著的那一份</summary>
    private MonitorLogic.BoardView view = new();

    private Alert? alert;

    public Board()
    {
        InitializeComponent();
    }

    /// <summary>平台資料庫的連線字串：交進來就開始監控</summary>
    public string Connection
    {
        get => connection;
        set
        {
            connection = value;
            Start();
        }
    }

    private string connection = string.Empty;

    /// <summary>平台的動作：把主視窗叫回前面並開這支工具</summary>
    public Action Show { get; set; } = () => { };

    /// <summary>平台的動作：換到日誌（true 只看軟體監控的）</summary>
    public Action<bool> OpenLog { get; set; } = _ => { };

    /// <summary>平台的日誌：使用者的每一個動作記兩筆（開始、做完）</summary>
    public IActionLog Actions { get; set; } = null!;

    /// <summary>開始監控：在背景開 Service（讀資料庫、開 ETW、等 Windows 的通知），不卡住平台；HelixStudio 關掉時停掉；已經顯示著就量一次</summary>
    private async void Start()
    {
        service = await Task.Run(() => new MonitorService(connection, () => Dispatcher.BeginInvoke(Measured)));
        Application.Current.Exit += (_, _) => service.LoadStopped();
        alert = new Alert(() => Show(), AlertEnded, AlertFocused, AlertUnfocused, key => service.LoadDismissed(key));

        Measured();
    }

    /// <summary>做一件事再要一次監控台：在背景交給 Service，拿回來的整份綁上</summary>
    /// <param name="act">要做的事；只是重要一次是空的</param>
    private async Task Draw(Action act)
    {
        if (service is null)
        {
            return;
        }

        // 這一次要的：畫面現在點的、看的、搜尋的、對話框上填的
        var stamp = ++version;
        var window = Window.GetWindow(this);
        var ask = new MonitorLogic.BoardAsk
        {
            Picked = picked,
            Machine = machine,
            ProgramQuery = programQuery,
            MachineQuery = machineQuery,
            Tab = tab,
            BoxQuery = boxQuery,
            Draft = draft,
            Active = window?.IsActive == true,
            Shown = IsVisible,
            Window = window is null ? IntPtr.Zero : new WindowInteropHelper(window).Handle,
        };
        var next = await Task.Run(() =>
        {
            act();
            return service.LoadBoard(ask);
        });

        // Windows 不讓做的、ETW 拆不開的：一件記一筆日誌（Windows 的原文，或例外的原文與呼叫堆疊）
        foreach (var fault in next.faults)
        {
            var failed = Actions.Start(fault.action, fault.method, ("軟體", fault.software), ("做什麼", fault.what));
            if (fault.error is null)
            {
                failed.Fail(fault.reason);
            }
            else
            {
                failed.Fail(fault.error);
            }
        }

        // 後面又要過一次：等那一次回來再換；正按住結束時不換（按鈕換掉就斷了）
        if (stamp != version || Mouse.Captured is HoldButton { Progress: > 0 })
        {
            return;
        }

        view = next;
        picked = next.picked;
        DataContext = next;
        alert?.Update(next.alert);
    }

    #region 顯示與 Windows 的通知

    /// <summary>畫面顯示出來（打開軟體監控、從別的工具或設定回來）：量一次、要一次監控台</summary>
    private void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            Measured();
        }
    }

    /// <summary>量一次再要一次監控台（顯示出來、Windows 通知程序開始或結束、事件檢視器寫進一筆）：正在量時只記著，量完再量一次</summary>
    private async void Measured()
    {
        if (measuring)
        {
            again = true;
            return;
        }

        measuring = true;

        // 量到一半出錯（例：資料庫停了）照樣丟給平台掛通知，但一定收掉「正在量」：下一個 Windows 通知來時接著量，不停在那一刻
        try
        {
            do
            {
                again = false;
                await Draw(() => service?.LoadMeasured());
            }
            while (again);
        }
        finally
        {
            measuring = false;
        }
    }

    #endregion

    #region 左邊

    /// <summary>點左邊的分頁：軟體、黑盒子（整台的）</summary>
    private async void SidePicked(object sender, RoutedEventArgs e)
    {
        machine = $"{((FrameworkElement)sender).Tag}" == "machine";
        await Draw(() => { });
    }

    /// <summary>在軟體清單工具列的搜尋框打字、清除（共用表格交出來的字）</summary>
    private async void ProgramFiltered(object? sender, Table.Act e)
    {
        programQuery = e.Text;
        await Draw(() => { });
    }

    /// <summary>整台黑盒子的搜尋框打字：搜到的換了，複製鈕回到「複製」</summary>
    private async void MachineSearched(object sender, TextChangedEventArgs e)
    {
        machineQuery = ((TextBox)sender).Text;
        await Draw(() => service!.LoadUncopied());
    }

    /// <summary>清除整台黑盒子的搜尋：複製鈕回到「複製」</summary>
    private async void MachineCleared(object sender, RoutedEventArgs e)
    {
        machineQuery = string.Empty;
        await Draw(() => service!.LoadUncopied());
    }

    /// <summary>複製整台黑盒子搜到的全部：記進日誌、放進剪貼簿</summary>
    private async void MachineCopied(object sender, RoutedEventArgs e)
    {
        // 第一步：記開始（輸入是搜尋字）
        var act = Actions.Start("複製黑盒子", "MonitorLogic.Copy", ("黑盒子", "整台"), ("搜尋", machineQuery.Trim()));

        try
        {
            // 第二步：照搜到的連時間一起放進剪貼簿
            Clipboard.SetText(await Task.Run(() => service!.LoadCopied(string.Empty)));
            act.Done();

            // 第三步：按鈕換成「已複製」
            await Draw(() => { });
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>點清單的一列：右邊換成它</summary>
    private async void ProgramPicked(object? sender, Table.Act e)
    {
        picked = (e.Item as MonitorLogic.ProgramRow)?.key ?? picked;
        await Draw(() => { });
    }

    /// <summary>調了軟體清單的欄：記進日誌、存起來</summary>
    private async void ProgramLaidOut(object? sender, Table.Act e) =>
        await LaidOut("program", "軟體", e.Text);

    /// <summary>右鍵：HelixStudio 自己沒有選單（工具不能讓自己卡住或關掉）</summary>
    private void MenuOpening(object sender, ContextMenuEventArgs e) =>
        e.Handled = Programs.ContextMenu?.Tag is MonitorLogic.ProgramRow { self: true };

    /// <summary>右鍵選單「專注…」：打開對話框；專注中的是「取消專注」</summary>
    private async void MenuFocused(object sender, RoutedEventArgs e)
    {
        var row = (MonitorLogic.ProgramRow)((ContextMenu)((MenuItem)sender).Parent).Tag;
        await (row.top ? Unfocus(row.key, row.name) : OpenFocus(row.key));
    }

    /// <summary>右鍵選單按住 1 秒「結束」</summary>
    private async void MenuEnded(object sender, RoutedEventArgs e)
    {
        Programs.ContextMenu.IsOpen = false;
        await End($"{((FrameworkElement)sender).Tag}");
    }

    #endregion

    #region 右邊

    /// <summary>專注開關：開著的按下去是取消專注，關著的按下去打開對話框；開關跟著重要回來的監控台</summary>
    private async void FocusSwitched(object sender, RoutedEventArgs e) =>
        await (view.detail is { focused: true } detail ? Unfocus(detail.key, detail.name) : OpenFocus(view.detail?.key ?? string.Empty));

    /// <summary>點右邊的分頁</summary>
    private async void TabPicked(object sender, RoutedEventArgs e)
    {
        tab = $"{((FrameworkElement)sender).Tag}";
        await Draw(() => { });
    }

    /// <summary>這一個的黑盒子的搜尋框打字：搜到的換了，複製鈕回到「複製」</summary>
    private async void BoxSearched(object sender, TextChangedEventArgs e)
    {
        boxQuery = ((TextBox)sender).Text;
        await Draw(() => service!.LoadUncopied());
    }

    /// <summary>清除這一個的黑盒子的搜尋：複製鈕回到「複製」</summary>
    private async void BoxCleared(object sender, RoutedEventArgs e)
    {
        boxQuery = string.Empty;
        await Draw(() => service!.LoadUncopied());
    }

    /// <summary>複製這一個的黑盒子搜到的全部：記進日誌、放進剪貼簿</summary>
    private async void BoxCopied(object sender, RoutedEventArgs e)
    {
        // 第一步：記開始（輸入是軟體與搜尋字）
        var key = $"{((FrameworkElement)sender).Tag}";
        var act = Actions.Start("複製黑盒子", "MonitorLogic.Copy", ("黑盒子", view.detail?.path ?? key), ("搜尋", boxQuery.Trim()));

        try
        {
            // 第二步：照搜到的連時間一起放進剪貼簿
            Clipboard.SetText(await Task.Run(() => service!.LoadCopied(key)));
            act.Done();

            // 第三步：按鈕換成「已複製」
            await Draw(() => { });
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>點網路的位址：到黑盒子用它搜尋，複製鈕回到「複製」</summary>
    private async void Found(object? sender, Table.Act e)
    {
        tab = "box";
        boxQuery = e.Text;
        await Draw(() => service!.LoadUncopied());
    }

    /// <summary>點元件：到黑盒子用它搜尋（例：崩潰寫 ucrtbase.dll，看從載入到出事的經過），複製鈕回到「複製」</summary>
    private async void ModuleFound(object sender, RoutedEventArgs e)
    {
        tab = "box";
        boxQuery = $"{((FrameworkElement)sender).Tag}";
        await Draw(() => service!.LoadUncopied());
    }

    /// <summary>調了網路的欄：記進日誌、存起來</summary>
    private async void NetLaidOut(object? sender, Table.Act e) =>
        await LaidOut("net", "網路", e.Text);

    /// <summary>點路徑：在檔案總管開啟所在資料夾</summary>
    private async void Revealed(object sender, RoutedEventArgs e)
    {
        // 第一步：記開始（輸入是路徑）
        var path = $"{((FrameworkElement)sender).Tag}";
        var act = Actions.Start("開啟所在資料夾", "MonitorLogic.Reveal", ("路徑", path));

        try
        {
            // 第二步：叫檔案總管開；開不了的原因記進日誌、掛在上方
            MonitorLogic.Answer? answer = null;
            await Draw(() => answer = service!.LoadRevealed(path));
            new[] { answer }.Where(one => one?.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one?.kind != "success").ToList().ForEach(one => act.Fail(one?.message ?? string.Empty));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>開機自動執行按「停用」或「啟用」</summary>
    private async void StartupToggled(object sender, RoutedEventArgs e)
    {
        // 第一步：記開始（輸入是軟體與哪一個開機自動執行）
        var row = (MonitorLogic.StartupRow)((FrameworkElement)sender).Tag;
        var act = Actions.Start(row.enable ? "啟用開機自動執行" : "停用開機自動執行", "MonitorLogic.Startup", ("軟體", view.detail?.path ?? string.Empty), ("位置", row.location));

        try
        {
            // 第二步：照工作管理員的做法停用或啟用，再重掃；做不到的原因記進日誌、掛在上方
            MonitorLogic.Answer? answer = null;
            await Draw(() => answer = service!.LoadStartup(row.location, row.enable));
            new[] { answer }.Where(one => one?.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one?.kind != "success").ToList().ForEach(one => act.Fail(one?.message ?? string.Empty));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion

    #region 專注對話框

    /// <summary>勾或取消一個讓出的（CPU、磁碟／記憶體／網路）</summary>
    private async void GiveChecked(object sender, RoutedEventArgs e)
    {
        var on = ((CheckBox)sender).IsChecked == true;
        _ = $"{((FrameworkElement)sender).Tag}" switch
        {
            "cpu" => draft!.Cpu = on,
            "mem" => draft!.Mem = on,
            _ => draft!.Net = on,
        };
        draft.Fault = string.Empty;
        await Draw(() => { });
    }

    /// <summary>展開或收起「詳細」</summary>
    private async void DetailToggled(object sender, RoutedEventArgs e)
    {
        draft!.Open = !draft.Open;
        await Draw(() => { });
    }

    /// <summary>挑了專注的那一支、其他軟體的優先順序，或其他軟體的網路（封鎖連線、上傳頻寬上限）；換上監控台時的選取不算</summary>
    private async void LevelPicked(object sender, SelectionChangedEventArgs e)
    {
        var box = (ComboBox)sender;
        var chosen = box.SelectedValue as string ?? string.Empty;
        var field = $"{box.Tag}";
        var held = field switch { "up" => draft?.Up, "down" => draft?.Down, _ => draft?.NetMode };
        if (draft is null || chosen.Length == 0 || chosen == held || !(box.IsKeyboardFocusWithin || box.IsDropDownOpen))
        {
            return;
        }

        _ = field switch
        {
            "up" => draft.Up = chosen,
            "down" => draft.Down = chosen,
            _ => draft.NetMode = chosen,
        };
        draft.Fault = string.Empty;
        await Draw(() => { });
    }

    /// <summary>在 CPU 使用率上限（只收數字，最多 3 位）、上傳頻寬上限（數字與一個小數點，最多 7 位）、排除項目的搜尋框打字</summary>
    private async void DraftTyped(object sender, TextChangedEventArgs e)
    {
        var box = (TextBox)sender;
        var field = $"{box.Tag}";
        var dot = false;
        var typed = field switch
        {
            "cap" => new string([.. box.Text.Where(char.IsAsciiDigit).Take(3)]),
            "limit" => new string([.. box.Text.Where(one => char.IsAsciiDigit(one) || (one == '.' && !dot && (dot = true))).Take(7)]),
            _ => box.Text,
        };

        // 收不下的字拿掉，游標放到最後
        if (typed != box.Text)
        {
            box.Text = typed;
            box.CaretIndex = typed.Length;
            return;
        }

        var held = field switch { "cap" => draft?.Cap, "limit" => draft?.NetLimit, _ => draft?.Query };
        if (draft is null || typed == held)
        {
            return;
        }

        _ = field switch
        {
            "cap" => draft.Cap = typed,
            "limit" => draft.NetLimit = typed,
            _ => draft.Query = typed,
        };
        draft.Fault = string.Empty;
        await Draw(() => { });
    }

    /// <summary>按排除項目的下拉：打開時那一刻排好清單的順序（勾的在前，其他照 CPU 多到少）；再按一次收起來</summary>
    private async void FreeToggled(object sender, RoutedEventArgs e)
    {
        var open = !draft!.Adding;
        var order = open ? await Task.Run(() => service!.LoadOrder(draft)) : new List<string>();
        draft.Adding = open;
        draft.Query = string.Empty;
        draft.Order = order;
        await Draw(() => { });
    }

    /// <summary>點清單的一列：勾或取消排除，清單不關、不重排</summary>
    private async void FreePicked(object sender, RoutedEventArgs e)
    {
        var key = $"{((FrameworkElement)sender).Tag}";
        draft!.Free = draft.Free.Contains(key) ? [.. draft.Free.Where(one => one != key)] : [.. draft.Free, key];
        await Draw(() => { });
    }

    /// <summary>排除項目的清單打開：視窗矮時把整個清單捲進看得到的地方</summary>
    private void FreeShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() => ((FrameworkElement)sender).BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>對話框按「專注」：填的值不合理就留著對話框、原因寫在按鈕上面；做到了關掉對話框、量一次</summary>
    private async void FocusApplied(object sender, RoutedEventArgs e)
    {
        // 第一步：記開始（輸入是軟體與對話框上調的）
        var asked = draft!;
        var act = Actions.Start("專注", "MonitorLogic.Focus", ("軟體", view.dialog?.name ?? asked.Key), ("路徑", asked.Key), ("詳細", view.dialog?.summary ?? string.Empty));

        try
        {
            // 第二步：專注；做不到的原因寫在按鈕上面、展開詳細，對話框留著
            var answer = await Task.Run(() => service!.LoadFocused(asked));
            asked.Fault = answer.kind == "success" ? string.Empty : answer.message;
            asked.Open = asked.Open || answer.kind != "success";
            draft = answer.kind == "success" ? null : asked;
            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

            // 第三步：做到了關掉對話框、量一次（量的時候調高它、其他讓出）
            await Draw(() => new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => service!.LoadMeasured()));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>對話框按取消、叉叉或旁邊：關掉對話框</summary>
    private async void FocusCancelled(object sender, RoutedEventArgs e)
    {
        draft = null;
        await Draw(() => { });
    }

    /// <summary>點在對話框裡面不算點旁邊</summary>
    private void Kept(object sender, MouseButtonEventArgs e) =>
        e.Handled = true;

    #endregion

    #region 專注與結束

    /// <summary>橫幅「專注它」：照這一支上次調過的套（沒調過用預設），不開對話框</summary>
    private async void HangFocused(object sender, RoutedEventArgs e) =>
        await AlertFocused($"{((FrameworkElement)sender).Tag}");

    /// <summary>取消一個軟體的專注（橫幅），別的專注照舊</summary>
    private async void Unfocused(object sender, RoutedEventArgs e) =>
        await AlertUnfocused($"{((FrameworkElement)sender).Tag}");

    /// <summary>按住 1 秒結束（右邊的控制、橫幅）</summary>
    private async void Ended(object sender, RoutedEventArgs e) =>
        await End($"{((FrameworkElement)sender).Tag}");

    /// <summary>打開專注對話框：照這一支上次調過的帶出來</summary>
    /// <param name="key">要專注的那一個軟體</param>
    private async Task OpenFocus(string key)
    {
        draft = await Task.Run(() => service!.LoadDraft(key));
        await Draw(() => { });
    }

    /// <summary>「專注它」（橫幅、右下角的提醒）：照上次調過的（沒調過用預設）一按就套</summary>
    /// <param name="key">沒有回應的那一個</param>
    private async Task AlertFocused(string key)
    {
        // 第一步：記開始（輸入是軟體）
        var act = Actions.Start("專注", "MonitorLogic.Focus", ("軟體", view.hang?.name ?? key), ("路徑", key), ("詳細", "照上次調過的"));

        try
        {
            // 第二步：照上次調過的專注它，量一次
            MonitorLogic.Answer? answer = null;
            await Draw(() =>
            {
                answer = service!.LoadFocused(service.LoadDraft(key));
                service.LoadMeasured();
            });
            new[] { answer }.Where(one => one?.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one?.kind != "success").ToList().ForEach(one => act.Fail(one?.message ?? string.Empty));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>取消專注（橫幅、右下角的提醒）</summary>
    /// <param name="key">那一個軟體</param>
    private Task AlertUnfocused(string key) =>
        Unfocus(key, view.hang?.key == key ? view.hang.name : key);

    /// <summary>取消一個軟體的專注，別的專注照舊；改回去之後量一次</summary>
    /// <param name="key">那一個軟體</param>
    /// <param name="name">它的名字（記進日誌）</param>
    private async Task Unfocus(string key, string name)
    {
        // 第一步：記開始（輸入是軟體）
        var act = Actions.Start("取消專注", "MonitorLogic.Unfocus", ("軟體", name), ("路徑", key));

        try
        {
            // 第二步：記下這一次專注結束，量一次（量的時候改回去）
            MonitorLogic.Answer? answer = null;
            await Draw(() =>
            {
                answer = service!.LoadUnfocused(key);
                service.LoadMeasured();
            });
            new[] { answer }.Where(one => one?.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one?.kind != "success").ToList().ForEach(one => act.Fail(one?.message ?? string.Empty));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>右下角的提醒按住 1 秒結束</summary>
    /// <param name="key">那一個軟體</param>
    private async Task<MonitorLogic.Answer> AlertEnded(string key) =>
        await End(key);

    /// <summary>按住 1 秒結束一個軟體；結束之後量一次</summary>
    /// <param name="key">那一個軟體</param>
    private async Task<MonitorLogic.Answer> End(string key)
    {
        // 第一步：記開始（輸入是軟體）
        var act = Actions.Start("結束", "MonitorLogic.End", ("路徑", key));

        try
        {
            // 第二步：結束它的每一個程序，量一次；做不到的原因記進日誌、掛在上方
            var answer = new MonitorLogic.Answer();
            await Draw(() =>
            {
                answer = service!.LoadEnded(key);
                service.LoadMeasured();
            });
            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
            return answer;
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion

    #region 上方

    /// <summary>以系統管理員重新開啟：新的那一份等這一份關掉才接手，叫起來了這一份就關掉</summary>
    private async void Elevated(object sender, RoutedEventArgs e)
    {
        // 第一步：記開始
        var act = Actions.Start("以系統管理員重新開啟", "MonitorLogic.Elevate");

        try
        {
            // 第二步：叫起來了就關掉這一份；沒同意的原因記進日誌、掛在上方
            var answer = await Task.Run(() => service!.LoadElevated());
            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
            if (answer.kind == "success")
            {
                Application.Current.Shutdown();
                return;
            }

            await Draw(() => { });
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>做不到的那一條按「看日誌」：平台換到日誌，只看軟體監控的</summary>
    private void SeeLog(object sender, RoutedEventArgs e) =>
        OpenLog(true);

    /// <summary>按掉做不到的那一條</summary>
    private async void NoticeDropped(object sender, RoutedEventArgs e) =>
        await Draw(() => service!.LoadDropped());

    /// <summary>調了一張表的欄：記進日誌、存起來</summary>
    /// <param name="table">program、net</param>
    /// <param name="name">表的名字（記進日誌）</param>
    /// <param name="layout">共用表格交回來的版面</param>
    private async Task LaidOut(string table, string name, string layout)
    {
        // 第一步：記開始（輸入是哪一張表）
        var act = Actions.Start("改欄位", "MonitorLogic.Layout", ("表", name));

        try
        {
            // 第二步：和現在的不一樣就記一列
            MonitorLogic.Answer? answer = null;
            await Draw(() => answer = service!.LoadLayout(table, layout));
            new[] { answer }.Where(one => one?.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one?.kind != "success").ToList().ForEach(one => act.Fail(one?.message ?? string.Empty));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion
}
