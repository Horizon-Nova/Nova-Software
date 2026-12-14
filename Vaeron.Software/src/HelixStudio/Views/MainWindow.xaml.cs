using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Service;
using Microsoft.Win32;

namespace HelixStudio.Views;

/// <summary>平台的視窗（控制器）：標題列、側欄、內容區、狀態列與蓋在上面的那幾層；使用者的一個動作一支，交給 CatalogService，拿回來的 Model 整份綁上</summary>
/// <remarks>
/// 內容區是哪一頁、蓋著哪一層、側欄落在哪一格、頂端的錯誤與匯入結果，都在 Model（CatalogLogic.ShellView），畫面照它顯示；
/// 每一頁、每一層顯示出來時自己照 vw_ 重讀。這裡只在打開視窗與每一個動作的最後設一次 DataContext。
/// </remarks>
public partial class MainWindow : Window
{
    private readonly CatalogService service = new();

    /// <summary>現在綁著的那一份</summary>
    private CatalogLogic.ShellView Model => (CatalogLogic.ShellView)DataContext;

    /// <summary>開啟平台：讀出側欄與狀態列，停在工具目錄，在背景啟動設成自動啟動的工具</summary>
    public MainWindow()
    {
        InitializeComponent();

        // 內容要裁成圓角，不然裡面的白底會用直角蓋掉外框那個圓角
        Body.SizeChanged += (_, _) =>
        {
            var edge = (Border)Body.Parent;

            Body.Clip = new RectangleGeometry(new Rect(0, 0, Body.ActualWidth, Body.ActualHeight),
                edge.CornerRadius.TopLeft - edge.BorderThickness.Left, edge.CornerRadius.TopLeft - edge.BorderThickness.Top);
        };

        // 工具目錄：開一支、匯入、移除、切成自動啟動
        Catalog.Launched += (_, toolNo) => Run(toolNo, string.Empty);
        Catalog.Importing += (_, _) => Bring();
        Catalog.Removing += (_, toolNo) => AskRemove(toolNo);
        Catalog.Started += (_, toolNo) => Host.Start(toolNo);

        // 移除了、保留了
        Remove.Removed += (_, _) => Removed();
        Remove.Closed += (_, _) => Shut();

        // 啟用工具：配得上就開它；回工具目錄就收起來
        Activation.Activated += (_, toolNo) => Run(toolNo, string.Empty);
        Activation.Canceled += (_, _) => Look();

        // 指令面板：選了工具就開它、選了動作就做那件事、收起來
        Palette.Opened += (_, item) => Run(item.tool_no, item.label);
        Palette.Cataloged += (_, _) => Look();
        Palette.Setting += (_, _) => OpenSettings();
        Palette.Closed += (_, _) => Shut();

        // 設定：關掉時工具區再顯示出來，工具自己照新的設定重讀；改了設定就照新的值重新套用
        Settings.Closed += (_, _) => Shut();
        Settings.Changed += (_, _) => ((App)Application.Current).Apply();

        // 工具載不起來：重新匯入它的套件（結果寫在工具目錄），或回工具目錄
        Host.Importing += (_, _) => Bring();
        Host.Backed += (_, _) => Look();

        // 在背景跑的工具要把自己叫到前面：主視窗還原、叫到前面、開它
        Host.Show = toolNo =>
        {
            WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            Activate();
            Run(toolNo, string.Empty);
        };

        // 工具要打開日誌（例：工具頂端出錯那一條按看日誌）
        Host.OpenLog = ToolLog;

        // 停在工具目錄
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk());

        // 設成自動啟動的工具：現在就把畫面建好在背景跑（不掛上），之後點進去掛的是同一份
        service.LoadAutostarts().ForEach(one => Host.Start(one));

        // 開多大由設計稿與這台螢幕的工作區一起決定；位置擺在工作區正中間
        var work = SystemParameters.WorkArea;

        // 最小尺寸 1024 × 640：每一頁的工具列都還放得下（設計稿的窄視窗）；螢幕本身比它小就以螢幕為準
        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);
        Width = Math.Min(Width, work.Width);
        Height = Math.Min(Height, work.Height);
        Left = work.Left + ((work.Width - Width) / 2);
        Top = work.Top + ((work.Height - Height) / 2);

        StateChanged += (_, _) => ShowState();
        SizeChanged += (_, _) => ShowState();
    }

    #region 換頁

    /// <summary>在側欄的工具那一段按下滑鼠：清單自己不換選到的那一格（落在哪一格只照 Model；不然點過的那一格會一直亮著，換到別一支工具後側欄落點對不上）；換頁照放開時的 PickRail</summary>
    private void HoldRail(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    /// <summary>點側欄的一格：工具目錄、一支工具、日誌、設定；側欄落在哪一格只照 Model 顯示，不拿來換頁</summary>
    private void PickRail(object sender, MouseButtonEventArgs e)
    {
        // 第一步：點的是哪一格（點在格子裡的圖示或字上，往上找到那一格）
        var hit = e.OriginalSource as DependencyObject;

        while (hit is not null and not ListBoxItem)
        {
            hit = VisualTreeHelper.GetParent(hit);
        }

        var key = hit is ListBoxItem { DataContext: CatalogLogic.RailItem tool } ? tool.tool_no : $"{(hit as ListBoxItem)?.Tag}";

        // 第二步：換到那一頁
        new[] { key }.Where(one => one == "catalog").ToList().ForEach(_ => Look());
        new[] { key }.Where(one => one == "log").ToList().ForEach(_ => ShowLog());
        new[] { key }.Where(one => one == "settings").ToList().ForEach(_ => OpenSettings());
        new[] { key }.Where(one => one.Length > 0 && one is not ("catalog" or "log" or "settings")).ToList().ForEach(one => Run(one, string.Empty));
    }

    /// <summary>回工具目錄：內容區換成工具目錄，蓋著的層收起來</summary>
    private void Look()
    {
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = "catalog", faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    /// <summary>換到日誌：日誌顯示出來時自己照現在的紀錄重讀</summary>
    private void ShowLog()
    {
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = "log", faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    /// <summary>開一支工具（側欄、清單、開啟鈕、指令面板、啟用之後）：開得了就把它的畫面掛在內容區，開不了就蓋上啟用工具那一層</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="term">從指令面板開時記下的字</param>
    private void Run(string toolNo, string term)
    {
        // 第一步：開不開得了；開得了記一筆開啟
        var view = service.LoadOpened(toolNo, term);

        // 第二步：開不了，蓋上啟用工具那一層，底下是工具目錄
        view.activations.ForEach(one =>
        {
            Catalog.Show(one.tool_no);
            Activation.Open(one.tool_no);
            DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = "catalog", layer = "activation", faults = Model.faults, notes = Model.notes, errors = Model.errors });
        });

        // 第三步：開得了，把它的畫面掛上工具區，內容區換成它
        view.opens.ForEach(one =>
        {
            Host.Open(one);
            DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = one, faults = Model.faults, notes = Model.notes, errors = Model.errors });
        });
    }

    /// <summary>開設定：蓋在內容區上面；工具區藏起來，關掉設定時再顯示，工具就照新的設定重讀</summary>
    private void OpenSettings()
    {
        Settings.Open();
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = Model.page, layer = "settings", faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    /// <summary>開指令面板：Ctrl K、點標題列的搜尋</summary>
    private void OpenPalette()
    {
        Palette.Open();
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = Model.page, layer = "palette", faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    /// <summary>收起蓋著的那一層（設定、指令面板、移除的確認框）：回到內容區現在那一頁</summary>
    private void Shut()
    {
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = Model.page, faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>匯入工具套件（工具目錄、工具載不起來那一頁）：選檔案、驗章、解開、登錄成工具目錄裡的一支；挑的幾個檔併成一條結果掛在內容區頂端，內容區回到工具目錄、選中最後匯入的那一支</summary>
    private void Bring()
    {
        // 第一步：選檔案；一個都沒挑就什麼都不做
        var box = new OpenFileDialog
        {
            Title = "匯入工具套件",
            Filter = $"工具套件（*{Core.Package.Extension}）|*{Core.Package.Extension}",
            Multiselect = true,
            InitialDirectory = App.Setup.source,
        };

        var chosen = new[] { box.ShowDialog(this) == true }.Where(one => one).SelectMany(_ => box.FileNames).ToList();

        if (chosen.Count == 0)
        {
            return;
        }

        // 第二步：這一次匯入記進日誌（方法寫真的做匯入的那一支），一個一個驗過、解開、登錄；登錄的每一支記成這個動作做的，日誌併成一筆、工具欄寫匯入的那幾支
        var act = App.Actions.Start("匯入工具套件", "CatalogLogic.Import", ("檔案", string.Join("、", chosen)));

        try
        {
            var view = service.LoadImported(chosen, Journal.StartOf(act));

            // 第三步：全部匯入了才算完成；有一個沒匯入，原因就是頂端那一條
            view.answers.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            view.answers.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
            view.answers.Take(1).Where(_ => App.Setup.sound).ToList().ForEach(_ => System.Media.SystemSounds.Asterisk.Play());

            // 第四步：工具目錄選中最後匯入的那一支（先換好，它顯示出來時照這一份重讀）；結果換掉頂端上一次的那一條，側欄與狀態列重讀，內容區回到工具目錄
            Catalog.Show(view.picked);
            DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = "catalog", faults = Model.faults, notes = view.answers, errors = Model.errors });
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>按移除工具：蓋上確認框</summary>
    /// <param name="toolNo">要移除的那一支</param>
    private void AskRemove(string toolNo)
    {
        Remove.Open(toolNo);
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = Model.page, layer = "remove", faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    /// <summary>移除了：收掉確認框，側欄、狀態列、工具目錄重讀</summary>
    private void Removed()
    {
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = Model.page, faults = Model.faults, notes = Model.notes, errors = Model.errors });
        Catalog.Show(string.Empty);
    }

    #endregion

    #region 錯誤與匯入結果

    /// <summary>某一步讀不到資料：原文掛在內容區頂端，停到讀到資料為止（之後任何一道查詢讀到、或按重試讀到）；同一句只掛一條</summary>
    /// <param name="detail">系統回報的原文</param>
    public void Fail(string detail)
    {
        DataContext = service.LoadMarked(Model, new CatalogLogic.ShellAsk { faults = [.. Model.faults.Where(one => one != detail), detail], notes = Model.notes, errors = Model.errors });

        // 掛著的時候才聽：之後平台或任何一支工具有一道查詢讀到資料，這一條就收掉
        Database.Read -= Recover;
        Database.Read += Recover;
    }

    /// <summary>資料庫又讀得到了（掛著「連不上資料庫」時，平台或任何一支工具有一道查詢讀到資料）：收掉那一條，不再聽；出錯了的那幾條與匯入結果留著</summary>
    /// <remarks>通知來自做那一道查詢的執行緒，所以排回畫面執行緒才換畫面；只換頂端那一條，不重讀資料庫。</remarks>
    private void Recover()
    {
        Dispatcher.BeginInvoke(() =>
        {
            Database.Read -= Recover;
            DataContext = service.LoadMarked(Model, new CatalogLogic.ShellAsk { notes = Model.notes, errors = Model.errors });
        });
    }

    /// <summary>出錯了（不是連不上資料庫）：哪一個動作沒做完與系統原文掛在內容區頂端，停到使用者關掉或按「看日誌」；同一筆日誌只掛一條</summary>
    /// <param name="action">出錯時正在做的動作；不在任何動作裡是空字串</param>
    /// <param name="detail">系統回報的原文</param>
    /// <param name="rowKey">日誌裡記下的那一筆（event_log:流水號）；記不進日誌是空字串</param>
    public void Broke(string action, string detail, string rowKey)
    {
        var item = new CatalogLogic.ErrorItem { action = action, detail = detail, row_key = rowKey };
        var kept = Model.errors.Where(one => rowKey.Length == 0 || one.row_key != rowKey).ToList();

        DataContext = service.LoadMarked(Model, new CatalogLogic.ShellAsk { faults = Model.faults, notes = Model.notes, errors = [.. kept, item] });
    }

    /// <summary>關掉一條出錯</summary>
    private void DropError(object sender, RoutedEventArgs e)
    {
        var error = (CatalogLogic.ErrorItem)((Button)sender).DataContext;

        DataContext = service.LoadMarked(Model, new CatalogLogic.ShellAsk { faults = Model.faults, notes = Model.notes, errors = [.. Model.errors.Where(one => one != error)] });
    }

    /// <summary>看日誌：這一條收掉，內容區換到日誌、選到記下的那一筆（搜尋與日期清空，才一定列得到它）</summary>
    private void SeeLog(object sender, RoutedEventArgs e)
    {
        var error = (CatalogLogic.ErrorItem)((Button)sender).DataContext;

        Log.Pick(error.row_key);
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = "log", faults = Model.faults, notes = Model.notes, errors = [.. Model.errors.Where(one => one != error)] });
    }

    /// <summary>工具要看日誌：換到日誌，只看那支工具的就把搜尋框帶上那支工具的名稱（側欄那一格的名字），看全部就清掉搜尋與日期</summary>
    /// <param name="toolNo">哪一支工具</param>
    /// <param name="mine">只看那支工具的</param>
    private void ToolLog(string toolNo, bool mine)
    {
        // 第一步：日誌照那支工具的名稱篩
        Log.Find(Model.rail.Where(one => mine && one.tool_no == toolNo).Select(one => one.name).DefaultIfEmpty(string.Empty).First());

        // 第二步：換到日誌
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = "log", faults = Model.faults, notes = Model.notes, errors = Model.errors });
    }

    /// <summary>重試：清掉掛著的錯誤，把資料重讀一次；讀不到時那一條又會掛回來</summary>
    private void Retry(object sender, RoutedEventArgs e)
    {
        DataContext = service.LoadShell(new CatalogLogic.ShellAsk { page = Model.page, layer = Model.layer, notes = Model.notes, errors = Model.errors });
        Catalog.Show(string.Empty);
    }

    /// <summary>把一則匯入結果關掉</summary>
    private void DropNote(object sender, RoutedEventArgs e)
    {
        var note = (CatalogLogic.Answer)((Button)sender).DataContext;

        DataContext = service.LoadMarked(Model, new CatalogLogic.ShellAsk { faults = Model.faults, notes = [.. Model.notes.Where(one => one != note)], errors = Model.errors });
    }

    #endregion

    #region 視窗

    /// <summary>快捷鍵：Ctrl K 開指令面板</summary>
    private void Shortcut(object sender, KeyEventArgs e) =>
        new[] { e.Key }
            .Where(one => one == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            .ToList()
            .ForEach(_ =>
            {
                e.Handled = true;

                OpenPalette();
            });

    /// <summary>點標題列的搜尋：開指令面板</summary>
    private void OpenPalette(object sender, RoutedEventArgs e) =>
        OpenPalette();

    /// <summary>把視窗縮到工作列</summary>
    private void Minimize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    /// <summary>在最大化與還原之間切換</summary>
    private void ToggleMax(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>關閉視窗</summary>
    private void CloseWindow(object sender, RoutedEventArgs e) =>
        Close();

    /// <summary>最大化時視窗的框比工作區大一圈，超出去的那一圈畫不到螢幕上：量出超出多少，內容就往內退多少</summary>
    private void ShowState()
    {
        var source = PresentationSource.FromVisual(this);
        var handle = new WindowInteropHelper(this).Handle;

        Root.Margin = new[] { WindowState }
            .Where(one => one == WindowState.Maximized && source is not null && handle != IntPtr.Zero)
            .Select(_ =>
            {
                var over = Core.Screen.Overflow(handle);
                var scale = source!.CompositionTarget.TransformFromDevice;

                return new Thickness(over.Left * scale.M11, over.Top * scale.M22, over.Right * scale.M11, over.Bottom * scale.M22);
            })
            .DefaultIfEmpty(new Thickness(0))
            .First();
    }

    #endregion
}
