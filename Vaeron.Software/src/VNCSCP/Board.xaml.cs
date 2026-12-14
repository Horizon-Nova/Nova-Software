using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using HelixStudio.Contract;
using VNCSCP.Logic;
using VNCSCP.Service;

namespace VNCSCP;

/// <summary>VNCSCP 這一頁（控制器）：上面是機台（搜尋、機台表、新增機台），下面是分頁：檔案（左邊本機、中間上傳與下載、右邊點選的那一台）、終端機、紀錄</summary>
/// <remarks>畫面上會變的每一格都綁著 <see cref="VncscpLogic.Board"/>，機台的搜尋字、新增機台那一列打的字也綁在它上面；紀錄的搜尋字、日期框由共用表格的工具列交出來，寫回它。
/// DataContext 只在三種時候整份換：這一頁顯示出來、每一個動作做完、系統送來本機資料夾變動或一台傳完的通知；換的方式都是交給 VncscpService 再要一次主畫面。
/// 使用者的每一個動作（新增、改一格、移除機台、點一台機台、走進資料夾、新增資料夾、換本機的資料夾、改勾上次的、上傳、下載、取消、下指令、中斷指令）記進平台的日誌；VNC 密碼不寫進輸入。
/// 只在使用者做事時才連機台，做完就關。不用定時：進度跟著 Rfb 每傳一塊的回報寫在那一台的 Live 上（畫面綁著），本機資料夾的變動跟著系統送來的通知走。</remarks>
public partial class Board : UserControl, ITool, IData, IActions, IArchive
{
    /// <summary>平台載入後塞進來的保險箱：每台的 VNC 密碼鎖在這裡（machine:{id}）</summary>
    public ISecrets Secrets { get; set; } = null!;

    /// <summary>平台載入後塞進來的資料庫連線</summary>
    public string Connection { get; set; } = string.Empty;

    /// <summary>平台載入後塞進來的日誌：使用者的每一個動作記在這支工具底下</summary>
    public IActionLog Actions { get; set; } = null!;

    /// <summary>平台載入後塞進來的封存：紀錄的日期範圍涵蓋到封存過的月份時讀它</summary>
    public IArchiveReader Archive { get; set; } = null!;

    /// <summary>這一頁的傳遞；平台塞好連線、保險箱與封存，第一次顯示出來時才建</summary>
    private VncscpService? service;

    /// <summary>正在整份換掉新增機台那一列的字（加入、收起）：那幾格跟著換的字不算使用者打的</summary>
    private bool quiet;

    /// <summary>右鍵選單外圍留給陰影的那一圈（跟 Board.xaml 的 Menu 樣式同一組數字）：左右、上、下；選單的框至少離這一頁的邊多少</summary>
    private const double ShadeSide = 24;
    private const double ShadeAbove = 16;
    private const double ShadeBelow = 32;
    private const double Edge = 8;

    /// <summary>現在綁著的那一份</summary>
    private VncscpLogic.Board Model => (VncscpLogic.Board)DataContext;

    /// <summary>備好這一頁：第一次的主畫面讀回來之前先綁一份空的（每一塊照空的樣子畫，不會整頁閃一下）</summary>
    public Board()
    {
        InitializeComponent();
        DataContext = new VncscpLogic.Board();
    }

    #region 畫面

    /// <summary>這一頁顯示出來：照上次的本機資料夾再讀一次、開始看它的變動，要一次主畫面；藏起來：不再看本機的資料夾，傳到一半的照樣傳完、照樣記下來</summary>
    /// <param name="sender">這一頁</param>
    /// <param name="e">顯示或藏起來</param>
    /// <remarks>第一次顯示要建資料庫連線、讀本機的資料夾，放在背景做，畫面不卡，做完之前這一頁先不能按。顯示出來不會去連任何一台機台</remarks>
    private async void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 藏起來：不再看本機的資料夾
        if (!IsVisible)
        {
            service?.LoadLeft();
            return;
        }

        // 之後再顯示出來：照畫面上那一份再要一次
        if (service is not null)
        {
            service.LoadScanned(LocalChanged);
            DataContext = service.LoadBoard(DataContext as VncscpLogic.Board);
            return;
        }

        // 第一次顯示：在背景建連線、讀本機的資料夾，再要一次主畫面
        IsEnabled = false;
        var opened = await Task.Run(() => new VncscpService(Connection, Secrets, Archive));
        DataContext = await Task.Run(() =>
        {
            opened.LoadScanned(LocalChanged);
            return opened.LoadBoard(null);
        });
        service = opened;
        IsEnabled = true;
    }

    /// <summary>換了一份主畫面：有一台在傳或上一次連不上時，機台表的狀態右邊多一欄「動作」，都沒有就拿掉；終端機有新的輸出就捲到最下面</summary>
    /// <param name="sender">這一頁</param>
    /// <param name="e">新的那一份</param>
    private void Bound(object sender, DependencyPropertyChangedEventArgs e)
    {
        FitAct();

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, TermView.ScrollToEnd);
    }

    /// <summary>游標離開機台表的一格：剛才等著的「動作」那一欄現在換</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">游標移到哪裡</param>
    private void CellLeft(object sender, KeyboardFocusChangedEventArgs e) =>
        FitAct();

    /// <summary>機台表的「動作」那一欄照主畫面多出來或拿掉；游標正在表裡的一格（正在打字、或正要移到另一格）先不換，離開那一格再換</summary>
    /// <remarks>欄一換，表格會把每一列重畫，正在打的字會不見：例：點進連不上的那一台的 IP 要改，連線的結果這時候才回來。</remarks>
    private void FitAct()
    {
        // 第一步：游標在表裡的一格就先不換
        if (Keyboard.FocusedElement is TextBox or PasswordBox && Machines.IsAncestorOf((DependencyObject)Keyboard.FocusedElement))
        {
            return;
        }

        // 第二步：有一台在傳或上一次連不上才有這一欄
        var act = (TableColumn)FindResource("ActColumn");
        var on = DataContext is VncscpLogic.Board { act_on: true };

        if (on && !Machines.Columns.Contains(act)) Machines.Columns.Add(act);
        if (!on && Machines.Columns.Contains(act)) Machines.Columns.Remove(act);
    }

    /// <summary>本機的資料夾有變動（系統送來的通知，在系統的執行緒上）：閒下來時再讀一次，再要一次主畫面</summary>
    private void LocalChanged() =>
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            service!.LoadScanned(LocalChanged);
            DataContext = service.LoadBoard(Model);
        });

    /// <summary>傳送開始、每一台結束、開始連線、開始讀取：再要一次主畫面</summary>
    private void Moved() =>
        DataContext = service!.LoadBoard(Model);

    /// <summary>這一頁的大小變了：機台表最多佔上面四成（下面那一塊才有地方）；狀態那一欄寬的時候 304、窄的時候 232</summary>
    /// <param name="sender">這一頁的格子</param>
    /// <param name="e">大小變了</param>
    private void Fit(object sender, SizeChangedEventArgs e)
    {
        // 機台表最多多高：扣掉搜尋那一列、分頁列與新增機台那一列之後的四成，至少 96
        Machines.MaxHeight = Math.Max(96, Math.Round((Left.ActualHeight - 128) * 0.4));

        // 狀態那一欄預設多寬：寬了、窄了才換（換掉重新放一次，表格照新的寬重畫）
        var state = Machines.Columns.First(one => one.Key == "state");
        var wide = Left.ActualWidth >= 1200 ? 304 : 232;

        if (state.Width != wide)
        {
            var at = Machines.Columns.IndexOf(state);
            state.Width = wide;
            Machines.Columns.RemoveAt(at);
            Machines.Columns.Insert(at, state);
        }
    }

    /// <summary>右邊那一塊的大小變了、上面多了或少了一塊（原因、新增資料夾那一列）：清單佔剩下的高，至少 64（放不下時整塊才出現捲軸）</summary>
    /// <param name="sender">右邊那一塊</param>
    /// <param name="e">大小變了</param>
    private void FitRemote(object sender, SizeChangedEventArgs e)
    {
        var above = RemoteBody.Children.OfType<FrameworkElement>().Where(one => one != Remotes).Sum(one => one.ActualHeight);

        Remotes.Height = Math.Max(64, Remote.ActualHeight - above);
    }

    #endregion

    #region 搜尋

    /// <summary>搜尋機台：打的字寫回 Model，再要一次主畫面</summary>
    /// <param name="sender">機台的搜尋框</param>
    /// <param name="e">字變了</param>
    private void Search(object sender, TextChangedEventArgs e)
    {
        // 第一步：還沒顯示過就沒有主畫面可以要
        if (service is null)
        {
            return;
        }

        // 第二步：打的字寫回 Model，再要一次主畫面
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        DataContext = service.LoadBoard(Model);
    }

    /// <summary>機台搜尋框按 Esc：清掉搜尋字，再要一次主畫面</summary>
    /// <param name="sender">搜尋框</param>
    /// <param name="e">按鍵</param>
    private void QueryKey(object sender, KeyEventArgs e)
    {
        // 第一步：只管 Esc
        if (e.Key != Key.Escape)
        {
            return;
        }

        // 第二步：清掉搜尋字，再要一次主畫面
        e.Handled = true;
        Model.query = string.Empty;
        DataContext = service!.LoadBoard(Model);
    }

    /// <summary>清除機台搜尋，再要一次主畫面，游標放回搜尋框</summary>
    /// <param name="sender">清除鈕</param>
    /// <param name="e">點一下</param>
    private void ClearQuery(object sender, RoutedEventArgs e)
    {
        Model.query = string.Empty;
        DataContext = service!.LoadBoard(Model);

        Query.Focus();
    }

    /// <summary>紀錄的工具列改了搜尋字或日期、按了重試（表格交出的字）：寫回 Model，再要一次主畫面（日期看不懂的那一邊先不篩，原因由表格寫）</summary>
    /// <param name="sender">紀錄</param>
    /// <param name="e">搜尋字與兩個日期框裡的字</param>
    private void Filter(object? sender, Table.Act e)
    {
        // 第一步：還沒顯示過就沒有主畫面可以要
        if (service is null)
        {
            return;
        }

        // 第二步：表格交出的字寫回 Model，再要一次主畫面
        Model.log_query = e.Text;
        Model.from_text = e.From;
        Model.to_text = e.To;
        DataContext = service.LoadBoard(Model);
    }

    #endregion

    #region 機台

    /// <summary>勾或取消一台、按全選：看得到的那幾台的勾（表格已經寫回）交給 Service，再要一次主畫面</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">勾了哪一列（全選是 null）</param>
    private void Check(object? sender, Table.Act e)
    {
        service!.LoadChecked(Model.machines);

        DataContext = service.LoadBoard(Model);
    }

    /// <summary>改勾上次的：清掉搜尋，只勾上次傳的那幾台，再要一次主畫面</summary>
    /// <param name="sender">改勾上次的</param>
    /// <param name="e">點一下</param>
    private void PickLast(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("改勾上次的", "VncscpLogic.CheckLast", ("機台", Model.last_title));

        try
        {
            Model.query = string.Empty;
            var answer = service!.LoadCheckedLast();

            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>點一台機台（點那一列，或點進它的一格）：下面的檔案、終端機換成它，連過去列出它遠端路徑裡的東西</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台</param>
    private void MachinePicked(object? sender, Table.Act e) =>
        new[] { e.Item }.OfType<VncscpLogic.MachineRow>().ToList().ForEach(one => View(one.id, one.title, "點一台機台"));

    /// <summary>機台表的連結：傳送中的那一台是「取消」（只停那一台），上一次連不上的那一台是「再試一次」（再連一次，下面換成看它）</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台、連結上的字</param>
    private void MachineLinked(object? sender, Table.Act e)
    {
        new[] { e.Item }.OfType<VncscpLogic.MachineRow>().Where(one => one.running).ToList().ForEach(CancelRow);
        new[] { e.Item }.OfType<VncscpLogic.MachineRow>().Where(one => !one.running).ToList().ForEach(one => View(one.id, one.title, "再試一次"));
    }

    /// <summary>連到一台機台、列出它遠端路徑裡的東西：連線、讀取時都再要一次主畫面；連上了、連不上都記進日誌</summary>
    /// <param name="id">那一台</param>
    /// <param name="title">那一台怎麼認（記進日誌用）</param>
    /// <param name="name">這個動作叫什麼：點一台機台、再試一次</param>
    private async void View(int id, string title, string name)
    {
        var act = Actions.Start(name, "VncscpLogic.Browse", ("機台", title));

        try
        {
            Model.browse_adding = false;
            var answer = await service!.LoadViewed(id, Moved);

            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>機台那一列的一格打完字（Enter 或離開）：存那一格，再要一次主畫面；擋下了格子留著打的字、框線轉紅，表格正上方寫原因；
    /// 存了而且改的是正在看的那一台的 IP、Port、VNC 密碼、遠端路徑，右邊照新的再連一次</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台、哪一欄、打的字</param>
    private void CellEdited(object? sender, Table.Act e)
    {
        var row = e.Item as VncscpLogic.MachineRow;
        var secret = e.Key == "secret";
        var act = Actions.Start(secret ? "改 VNC 密碼" : "改機台", "VncscpLogic.EditCell", ("機台", row?.title ?? string.Empty), ("欄位", e.Key), ("值", secret ? "（不記）" : e.Text));

        try
        {
            var answer = service!.LoadCellEdited(row?.id ?? 0, e.Key, $"{e.Text}");

            // 擋下了：記下是哪一格與打的字；存了就不記
            Model.cell_id = answer.cell_id;
            Model.cell_field = answer.cell_field;
            Model.cell_typed = answer.cell_typed;
            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.message));

            // 正在看的就是這一台、改的不是名稱：照新的再連一次
            new[] { answer }.Where(one => one.kind == "success" && e.Key != "name" && Model.view_row?.id == row?.id).ToList().ForEach(one => View(row?.id ?? 0, one.title, "點一台機台"));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>機台那一列的一格按 Esc：擋下的值不留，換回存著的那一個，再要一次主畫面</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台</param>
    private void CellReverted(object? sender, Table.Act e)
    {
        Model.cell_id = 0;
        Model.cell_field = string.Empty;
        Model.cell_typed = string.Empty;
        DataContext = service!.LoadBoard(Model);
    }

    /// <summary>在機台上按右鍵：選單開在按的那一點，超出這一頁就往內收，離邊 8（照畫布 VncMain）</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">要開選單（按在表頭、空白處的，機台表已經擋掉，不會到這裡）</param>
    /// <remarks>放選單時拿到的大小是螢幕像素，按的那一點與離邊 8 照這一頁的寬換算成同一個單位；
    /// 選單外圍留給陰影的那一圈（左右 24、上 16、下 32）算在選單大小裡，放的時候扣回來：選單的框在按的那一點，右邊、下面收到框離這一頁的邊 8</remarks>
    private void MenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 第一步：按在這一頁的哪一點
        var at = Mouse.GetPosition(this);

        // 第二步：選單以這一頁為準來放
        ContextMenuService.SetPlacementTarget(Machines, this);
        ContextMenuService.SetPlacement(Machines, PlacementMode.Custom);

        // 第三步：放在按的那一點；右邊、下面超出就往內收，左邊、上面至少離邊 8
        Machines.ContextMenu.CustomPopupPlacementCallback = (menu, page, offset) =>
        {
            var k = ActualWidth > 0 ? page.Width / ActualWidth : 1;
            var left = Math.Max(Edge * k, Math.Min(at.X * k, page.Width - menu.Width + (ShadeSide * 2 - Edge) * k)) - ShadeSide * k;
            var top = Math.Max(Edge * k, Math.Min(at.Y * k, page.Height - menu.Height + (ShadeAbove + ShadeBelow - Edge) * k)) - ShadeAbove * k;
            return new[] { new CustomPopupPlacement(new Point(left, top), PopupPrimaryAxis.None) };
        };
    }

    /// <summary>右鍵選單的「移除」：先問，工具列寫「移除 X？這台的 VNC 密碼一起刪掉，紀錄留著」</summary>
    /// <param name="sender">移除</param>
    /// <param name="e">點一下</param>
    private void MenuRemove(object sender, RoutedEventArgs e)
    {
        var id = (Machines.ContextMenu.Tag as VncscpLogic.MachineRow)?.id ?? 0;
        var answer = service!.LoadRemoving(id);

        new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => Model.remove_id = id);
        DataContext = service.LoadBoard(Model);
    }

    /// <summary>右鍵選單的「取消」：只停那一台，其他照傳</summary>
    /// <param name="sender">取消</param>
    /// <param name="e">點一下</param>
    private void MenuCancel(object sender, RoutedEventArgs e) =>
        new[] { Machines.ContextMenu.Tag }.OfType<VncscpLogic.MachineRow>().ToList().ForEach(CancelRow);

    /// <summary>確定移除：記下移除（VNC 密碼一起刪掉，紀錄留著），再要一次主畫面</summary>
    /// <param name="sender">移除</param>
    /// <param name="e">點一下</param>
    private void RemoveYes(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("移除機台", "VncscpLogic.Remove", ("機台", Model.remove_text));

        try
        {
            var answer = service!.LoadRemoved(Model.remove_id);

            Model.remove_id = 0;
            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>不移除了：工具列換回原本的樣子</summary>
    /// <param name="sender">取消</param>
    /// <param name="e">點一下</param>
    private void RemoveNo(object sender, RoutedEventArgs e)
    {
        Model.remove_id = 0;
        DataContext = service!.LoadBoard(Model);
    }

    #endregion

    #region 新增機台

    /// <summary>打開新增機台那一列，再要一次主畫面，游標放在名稱</summary>
    /// <param name="sender">新增機台</param>
    /// <param name="e">點一下</param>
    private void OpenAdd(object sender, RoutedEventArgs e)
    {
        Model.add_open = true;
        DataContext = service!.LoadBoard(Model);

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => name.Focus());
    }

    /// <summary>收起新增機台那一列：打到一半的、底下的結果都清掉，再要一次主畫面</summary>
    /// <param name="sender">取消</param>
    /// <param name="e">點一下或 Esc</param>
    private void CloseAdd(object sender, RoutedEventArgs e)
    {
        quiet = true;
        Model.add_open = false;
        Model.add = new VncscpLogic.MachineInput();
        Model.add_answer = null;

        DataContext = service!.LoadBoard(Model);
        quiet = false;
    }

    /// <summary>新增機台那一列：Enter 加入、Esc 收起</summary>
    /// <param name="sender">新增機台那一列</param>
    /// <param name="e">按鍵</param>
    private void AddKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddMachine(sender, e);
        if (e.Key == Key.Escape) CloseAdd(sender, e);
        e.Handled = e.Key is Key.Enter or Key.Escape;
    }

    /// <summary>加入一台：那一列打的字交給 Service；加入了那一列清空、底下綠字寫加入了哪一台，游標回名稱；填錯底下紅字、游標放到那一格</summary>
    /// <param name="sender">加入</param>
    /// <param name="e">點一下或 Enter</param>
    private void AddMachine(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("新增機台", "VncscpLogic.Add", ("名稱", $"{Model.add.name}"), ("IP", $"{Model.add.ip}"), ("Port", $"{Model.add.port}"));

        try
        {
            var answer = service!.LoadAdded(Model.add);

            // 那一列接著要擺的字與底下的結果
            quiet = true;
            Model.add = answer.draft;
            Model.add_answer = answer;
            DataContext = service.LoadBoard(Model);
            quiet = false;

            new[] { answer.field }.Where(one => one.Length > 0).Select(one => FindName(one)).OfType<UIElement>().ToList().ForEach(one => one.Focus());

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>新增機台那一列的名稱、IP、Port 打字：打的字寫回 Model；打的是填錯的那一格，那一格的錯拿掉，剛加入的那一句換回說明，再要一次主畫面</summary>
    /// <param name="sender">那一格（Tag 是 name、ip、port）</param>
    /// <param name="e">字變了</param>
    private void FieldTyped(object sender, TextChangedEventArgs e)
    {
        // 第一步：還沒顯示過、或是整份換掉時跟著換的字，都不算打字
        if (service is null || quiet)
        {
            return;
        }

        // 第二步：打的字寫回 Model，那一格的錯拿掉，再要一次主畫面
        var box = (TextBox)sender;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Model.add_answer = service.LoadTyped(Model.add_answer, $"{box.Tag}");
        DataContext = service.LoadBoard(Model);
    }

    /// <summary>密碼框打字：剛加入的那一句換回說明，再要一次主畫面（密碼由 Secret 寫回 Model）</summary>
    /// <param name="sender">密碼框</param>
    /// <param name="e">字變了</param>
    private void SecretTyped(object sender, RoutedEventArgs e)
    {
        // 第一步：還沒顯示過、或是整份換掉時跟著換的字，都不算打字
        if (service is null || quiet)
        {
            return;
        }

        // 第二步：剛加入的那一句換回說明，再要一次主畫面
        Model.add_answer = service.LoadTyped(Model.add_answer, "password");
        DataContext = service.LoadBoard(Model);
    }

    #endregion

    #region 分頁

    /// <summary>換下面那一塊的分頁；換到終端機時游標放在提示字元後面</summary>
    /// <param name="sender">分頁（Tag 是 files、term、log）</param>
    /// <param name="e">點一下</param>
    private void TabPicked(object sender, RoutedEventArgs e)
    {
        Model.lower = $"{((FrameworkElement)sender).Tag}";
        DataContext = service!.LoadBoard(Model);

        new[] { Model }.Where(one => one.lower == "term").ToList().ForEach(_ => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => TermInput.Focus()));
    }

    #endregion

    #region 檔案：本機的資料夾

    /// <summary>瀏覽…：換一個本機的資料夾；按了取消就不換；再要一次主畫面</summary>
    /// <param name="sender">瀏覽…</param>
    /// <param name="e">點一下</param>
    private void PickFolder(object sender, RoutedEventArgs e)
    {
        // 第一步：選；按了取消就什麼都不做
        var pick = new OpenFolderDialog { Title = $"{FindResource("PickFolderTitle")}" };

        if (pick.ShowDialog() != true)
        {
            return;
        }

        // 第二步：讀它，再要一次主畫面
        var act = Actions.Start("換本機的資料夾", "VncscpLogic.Scan", ("資料夾", pick.FolderName));

        try
        {
            var answer = service!.LoadFolderPicked(pick.FolderName, LocalChanged);

            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>勾或取消本機的一項、按全選：清單上的勾（表格已經寫回）交給 Service，再要一次主畫面</summary>
    /// <param name="sender">本機的清單</param>
    /// <param name="e">勾了哪一列（全選是 null）</param>
    private void LocalChecked(object? sender, Table.Act e)
    {
        service!.LoadLocalChecked(Model.local);

        DataContext = service.LoadBoard(Model);
    }

    #endregion

    #region 檔案：機台上的資料夾

    /// <summary>勾或取消機台上的一項、按全選：清單上的勾（表格已經寫回）交給 Service，再要一次主畫面</summary>
    /// <param name="sender">機台上的資料夾的清單</param>
    /// <param name="e">勾了哪一列（全選是 null）</param>
    private void RemoteChecked(object? sender, Table.Act e)
    {
        service!.LoadRemoteChecked(Model.browse.entries);

        DataContext = service.LoadBoard(Model);
    }

    /// <summary>位置的一段：走到那一層</summary>
    /// <param name="sender">那一段（Tag 是到哪裡）</param>
    /// <param name="e">點一下</param>
    private void CrumbGo(object sender, RoutedEventArgs e) =>
        Walk($"{((FrameworkElement)sender).Tag}");

    /// <summary>清單上的資料夾、磁碟（點名稱；磁碟清單點整列）：走進去</summary>
    /// <param name="sender">清單</param>
    /// <param name="e">哪一項</param>
    private void EntryGo(object? sender, Table.Act e) =>
        new[] { e.Item }.OfType<VncscpLogic.EntryRow>().Where(one => one.go is not null && Model.free).ToList().ForEach(one => Walk($"{one.go}"));

    /// <summary>走進機台上的一個資料夾：連過去列出來，列得出的話那一台的遠端路徑跟著換；記進日誌</summary>
    /// <param name="dir">那一個資料夾；空字串是磁碟清單</param>
    private async void Walk(string dir)
    {
        var act = Actions.Start("走進機台上的資料夾", "VncscpLogic.Browse", ("機台", Model.browse.title), ("資料夾", dir.Length > 0 ? dir : "（磁碟清單）"));

        try
        {
            Model.browse_adding = false;
            var answer = await service!.LoadWalked(dir, Moved);

            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>可能的原因後面的「看機台上的這個資料夾」：下面換到檔案，連到那一台、打開那一個資料夾（遠端路徑不動）</summary>
    /// <param name="sender">那個連結（DataContext 是那一條原因）</param>
    /// <param name="e">點一下</param>
    private async void LookFolder(object sender, RoutedEventArgs e)
    {
        var cause = (VncscpLogic.CauseRow)((FrameworkElement)sender).DataContext;
        var act = Actions.Start("看機台上的這個資料夾", "VncscpLogic.Browse", ("機台", cause.look_title), ("資料夾", cause.look_path));

        try
        {
            Model.lower = "files";
            Model.browse_adding = false;
            var answer = await service!.LoadLooked(cause.look_machine, cause.look_path, Moved);

            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>在右邊機台上的資料夾清單按右鍵（列上、空白處都算）：這個資料夾能新增資料夾時，在按的那一點打開選單</summary>
    /// <param name="sender">右邊的清單</param>
    /// <param name="e">放開右鍵</param>
    private void PaneMenu(object sender, MouseButtonEventArgs e)
    {
        // 第一步：還沒讀到、磁碟清單、正在傳送：沒有選單
        if (!Model.browse.can_new)
        {
            return;
        }

        // 第二步：選單開在按的那一點
        var menu = (ContextMenu)FindResource("PaneChoices");
        e.Handled = true;
        menu.PlacementTarget = Remotes;
        menu.Placement = PlacementMode.MousePoint;
        menu.HorizontalOffset = -ShadeSide;
        menu.VerticalOffset = -ShadeAbove;
        menu.IsOpen = true;
    }

    /// <summary>新增資料夾：清單上面多一列，游標放在名稱</summary>
    /// <param name="sender">新增資料夾</param>
    /// <param name="e">點一下</param>
    private void BrowseNewOpen(object sender, RoutedEventArgs e)
    {
        Model.browse_adding = true;
        Model.browse_name = string.Empty;
        Model.browse_tried = false;
        DataContext = service!.LoadBoard(Model);

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DirName.Focus());
    }

    /// <summary>收起新增資料夾那一列</summary>
    /// <param name="sender">×</param>
    /// <param name="e">點一下或 Esc</param>
    private void BrowseNewClose(object sender, RoutedEventArgs e)
    {
        Model.browse_adding = false;
        Model.browse_name = string.Empty;
        Model.browse_tried = false;
        DataContext = service!.LoadBoard(Model);
    }

    /// <summary>新增資料夾那一格打字：打的字寫回 Model，紅字換回說明</summary>
    /// <param name="sender">名稱那一格</param>
    /// <param name="e">字變了</param>
    private void BrowseNameTyped(object sender, TextChangedEventArgs e)
    {
        // 第一步：打的字寫回 Model；還沒顯示過、或沒有紅字要換就到這裡
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        if (service is null || !Model.browse_tried)
        {
            return;
        }

        // 第二步：紅字換回說明，再要一次主畫面
        Model.browse_tried = false;
        DataContext = service.LoadBoard(Model);
    }

    /// <summary>新增資料夾那一列：Enter 建立、Esc 收起</summary>
    /// <param name="sender">那一列</param>
    /// <param name="e">按鍵</param>
    private void BrowseNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BrowseMake(sender, e);
        if (e.Key == Key.Escape) BrowseNewClose(sender, e);
        e.Handled = e.Key is Key.Enter or Key.Escape;
    }

    /// <summary>建立：名稱能建才連過去請機台建，建好留在原來的資料夾、清單裡看得到它；名稱不能建底下紅字；機台建不出照實寫在紅色那一塊</summary>
    /// <param name="sender">建立</param>
    /// <param name="e">點一下或 Enter</param>
    private async void BrowseMake(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("新增資料夾", "VncscpLogic.MakeDir", ("機台", Model.browse.title), ("資料夾", Model.browse.here + Model.browse_name));

        try
        {
            var answer = await service!.LoadMadeDir(Model.browse_name, Moved);
            var made = answer.kind == "success";

            Model.browse_tried = !made;
            Model.browse_adding = !made;
            Model.browse_name = made ? string.Empty : Model.browse_name;
            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion

    #region 檔案：上傳與下載

    /// <summary>上傳：左邊勾的項目傳到勾選的每台機台各自的遠端路徑、同時傳；傳完再要一次主畫面</summary>
    /// <param name="sender">上傳</param>
    /// <param name="e">點一下</param>
    private async void Upload(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("上傳", "VncscpLogic.Upload", ("本機的資料夾", Model.folder_text), ("內容", Model.mid_note));

        try
        {
            Model.remove_id = 0;
            Model.pick_id = 0;
            var answer = await service!.LoadUploaded(Moved);

            DataContext = service.LoadBoard(Model);

            // 沒全部成功：記下每一台沒成功的事實（哪一台、IP:Port、哪一步、哪個檔、機台回了什麼）
            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>下載：右邊勾的項目從勾選的每台機台下載到本機的資料夾；本機已有同名的檔就先列出來</summary>
    /// <param name="sender">下載</param>
    /// <param name="e">點一下</param>
    private void Download(object sender, RoutedEventArgs e) =>
        Fetch(string.Empty);

    /// <summary>本機已有同名的檔，選了蓋掉：照樣下載，同名的蓋掉</summary>
    /// <param name="sender">蓋掉</param>
    /// <param name="e">點一下</param>
    private void ClashOver(object sender, RoutedEventArgs e) =>
        Fetch("over");

    /// <summary>本機已有同名的檔，選了略過：同名的那幾個不下載，其他照下載</summary>
    /// <param name="sender">略過</param>
    /// <param name="e">點一下</param>
    private void ClashSkip(object sender, RoutedEventArgs e) =>
        Fetch("skip");

    /// <summary>從勾選的機台下載；下載完再要一次主畫面；記進日誌</summary>
    /// <param name="mode">本機已有同名的檔時怎麼辦：over、skip；還沒選是空字串</param>
    private async void Fetch(string mode)
    {
        var act = Actions.Start("下載", "VncscpLogic.Download", ("機台上的資料夾", Model.browse.here), ("本機的資料夾", Model.folder_text), ("內容", Model.mid_note), ("同名的檔", mode.Length == 0 ? "還沒選" : mode == "over" ? "蓋掉" : "略過"));

        try
        {
            Model.remove_id = 0;
            Model.pick_id = 0;
            var answer = await service!.LoadDownloaded(mode, Moved);

            DataContext = service.LoadBoard(Model);

            // 本機已有同名的檔（等使用者選）不算失敗；沒全部成功：記下每一台沒成功的事實
            new[] { answer }.Where(one => one.kind is "success" or "warning").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind is not ("success" or "warning")).ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>取消（中間那一顆）：停下這一批還在跑的每一台；每一台停下來時由 Moved 再要一次主畫面</summary>
    /// <param name="sender">取消</param>
    /// <param name="e">點一下</param>
    private void CancelAll(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("全部取消", "VncscpLogic.Cancel", ("動作", Model.uploading ? "上傳" : "下載"));

        try
        {
            var answer = service!.LoadCancelledAll();

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>取消一台：只停那一台，其他照傳；它停下來時由 Moved 再要一次主畫面</summary>
    /// <param name="row">那一台</param>
    private void CancelRow(VncscpLogic.MachineRow row)
    {
        var act = Actions.Start("取消", "VncscpLogic.Cancel", ("機台", row.title));

        try
        {
            var answer = service!.LoadCancelled(row.id);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion

    #region 終端機

    /// <summary>終端機的按鍵：Enter 把那一行交給點選的那一台執行；Ctrl＋C（沒有選著字時）中斷正在跑的那一行</summary>
    /// <param name="sender">終端機</param>
    /// <param name="e">按鍵</param>
    private void TermKey(object sender, KeyEventArgs e)
    {
        // Enter：有提示字元（沒有在等）才收
        if (e.Key == Key.Enter && Model.term is { waiting: false } ready)
        {
            e.Handled = true;
            Command(ready.machine, TermInput.Text);
            return;
        }

        // Ctrl＋C：正在等、沒有選著字（選著字是複製）才是中斷
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && TermText.SelectionLength == 0 && Model.term is { waiting: true } busy)
        {
            e.Handled = true;
            Break(busy.machine);
        }
    }

    /// <summary>點終端機（沒有在選字）：游標放到提示字元後面；正在等機台時游標留在終端機上（才收得到 Ctrl＋C）</summary>
    /// <param name="sender">終端機</param>
    /// <param name="e">點一下</param>
    private void TermClicked(object sender, MouseButtonEventArgs e)
    {
        // 第一步：正在選輸出的字就不搶游標
        if (TermText.SelectionLength > 0)
        {
            return;
        }

        // 第二步：有提示字元放到輸入框，沒有就放在終端機本身
        new UIElement[] { Model.term is { waiting: false } ? TermInput : Terminal }.ToList().ForEach(one => one.Focus());
    }

    /// <summary>終端機有新的輸出：捲到最下面，提示字元看得到</summary>
    /// <param name="sender">輸出</param>
    /// <param name="e">字變了</param>
    private void TermGrew(object sender, TextChangedEventArgs e) =>
        TermView.ScrollToEnd();

    /// <summary>下一行指令：那一行接在畫面上、交給那一台執行，輸出回來接在下面；記進日誌</summary>
    /// <param name="id">哪一台</param>
    /// <param name="line">打的那一行</param>
    private async void Command(int id, string line)
    {
        var act = Actions.Start("下指令", "VncscpLogic.Command", ("機台", Model.browse.title), ("指令", line));

        try
        {
            // 那一行收走，游標留在終端機上（等的時候收得到 Ctrl＋C）
            TermInput.Clear();
            Terminal.Focus();
            var answer = await service!.LoadCommanded(id, line, Moved);

            DataContext = service.LoadBoard(Model);

            // 提示字元回來：還在看這一台的終端機就把游標放回去
            new[] { Model }.Where(one => one.lower_term && one.term?.machine == id && Terminal.IsKeyboardFocusWithin).ToList().ForEach(_ => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => TermInput.Focus()));

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>中斷正在跑的那一行（Ctrl＋C）；記進日誌</summary>
    /// <param name="id">哪一台</param>
    private void Break(int id)
    {
        var act = Actions.Start("中斷指令", "VncscpLogic.Break", ("機台", Model.browse.title));

        try
        {
            var answer = service!.LoadBroken(id);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion

    #region 紀錄

    /// <summary>點紀錄的一筆：右邊換成那一筆</summary>
    /// <param name="sender">紀錄</param>
    /// <param name="e">哪一筆</param>
    private void LogPicked(object? sender, Table.Act e)
    {
        Model.pick_id = (e.Item as VncscpLogic.LogRow)?.id ?? 0;
        Model.copied = false;
        DataContext = service!.LoadBoard(Model);
    }

    /// <summary>複製右邊那一筆的全部資訊（vw_vncscp 寫好的那一段），按鈕換成已複製；剪貼簿被別的程式佔著放不進去，按鈕不換、記進日誌</summary>
    /// <param name="sender">複製</param>
    /// <param name="e">點一下</param>
    private void CopyPick(object sender, RoutedEventArgs e)
    {
        var copied = true;

        try
        {
            Clipboard.SetText(Model.pick.copy_text);
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            copied = false;
            Actions.Start("複製紀錄的一筆", "Clipboard.SetText", ("機台", Model.pick.machine_text), ("時間", Model.pick.at_text)).Fail(error);
        }

        Model.pick_id = Model.pick.id;
        Model.copied = copied;
        DataContext = service!.LoadBoard(Model);
    }

    #endregion
}
