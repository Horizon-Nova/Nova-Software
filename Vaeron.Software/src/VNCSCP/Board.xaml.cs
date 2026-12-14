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

/// <summary>VNCSCP 這一頁（控制器）：照使用的順序由上而下，送什麼與送出、送到哪（機台）、送完看（最近送出與測試、要送的檔、機台上的資料夾）</summary>
/// <remarks>畫面上會變的每一格都綁著 <see cref="VncscpLogic.Board"/>，機台的搜尋字、新增機台那一列打的字也綁在它上面；最近送出與測試的搜尋字、日期框由共用表格的工具列交出來，寫回它。
/// DataContext 只在三種時候整份換：這一頁顯示出來、每一個動作做完、系統送來來源資料夾變動或一台送完的通知；換的方式都是交給 VncscpService 再要一次主畫面。
/// 使用者的每一個動作（選來源、新增、編輯、移除機台、改遠端路徑、改勾上次送的、送出、測試連線、取消、全部取消、瀏覽機台上的資料夾、新增資料夾、設成遠端路徑）記進平台的日誌；VNC 密碼不寫進輸入。
/// 不用定時：進度跟著 Rfb 每送一塊的回報寫在那一台的 Live 上（畫面綁著），來源資料夾的變動跟著系統送來的通知走。</remarks>
public partial class Board : UserControl, ITool, IData, IActions, IArchive
{
    /// <summary>平台載入後塞進來的保險箱：每台的 VNC 密碼鎖在這裡（machine:{id}）</summary>
    public ISecrets Secrets { get; set; } = null!;

    /// <summary>平台載入後塞進來的資料庫連線</summary>
    public string Connection { get; set; } = string.Empty;

    /// <summary>平台載入後塞進來的日誌：使用者的每一個動作記在這支工具底下</summary>
    public IActionLog Actions { get; set; } = null!;

    /// <summary>平台載入後塞進來的封存：最近送出與測試的日期範圍涵蓋到封存過的月份時讀它</summary>
    public IArchiveReader Archive { get; set; } = null!;

    /// <summary>這一頁的傳遞；平台塞好連線、保險箱與封存，第一次顯示出來時才建</summary>
    private VncscpService? service;

    /// <summary>正在整份換掉新增機台那一列的字（加入、編輯、收起）：那幾格跟著換的字不算使用者打的</summary>
    private bool quiet;

    /// <summary>現在綁著的那一份</summary>
    private VncscpLogic.Board Model => (VncscpLogic.Board)DataContext;

    /// <summary>備好這一頁</summary>
    public Board()
    {
        InitializeComponent();
    }

    #region 畫面

    /// <summary>這一頁顯示出來：照上次的來源再讀一次、開始看來源資料夾的變動，要一次主畫面；藏起來：不再看來源資料夾，送到一半的照樣送完、照樣記下來</summary>
    /// <param name="sender">這一頁</param>
    /// <param name="e">顯示或藏起來</param>
    /// <remarks>第一次顯示要建資料庫連線、讀來源，放在背景做，畫面不卡，做完之前這一頁先不能按</remarks>
    private async void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 藏起來：不再看來源資料夾
        if (!IsVisible)
        {
            service?.LoadLeft();
            return;
        }

        // 之後再顯示出來：照畫面上那一份再要一次
        if (service is not null)
        {
            service.LoadScanned(SourceChanged);
            DataContext = service.LoadBoard(DataContext as VncscpLogic.Board);
            return;
        }

        // 第一次顯示：在背景建連線、讀來源，再要一次主畫面
        IsEnabled = false;
        var opened = await Task.Run(() => new VncscpService(Connection, Secrets, Archive));
        DataContext = await Task.Run(() =>
        {
            opened.LoadScanned(SourceChanged);
            return opened.LoadBoard(null);
        });
        service = opened;
        IsEnabled = true;
    }

    /// <summary>換了一份主畫面：有一台在送或測時，機台表的狀態右邊多一欄「取消」，都結束了就拿掉</summary>
    /// <param name="sender">這一頁</param>
    /// <param name="e">新的那一份</param>
    private void Bound(object sender, DependencyPropertyChangedEventArgs e)
    {
        var stop = (TableColumn)FindResource("StopColumn");
        var on = DataContext is VncscpLogic.Board { any_running: true };

        if (on && !Machines.Columns.Contains(stop)) Machines.Columns.Add(stop);
        if (!on && Machines.Columns.Contains(stop)) Machines.Columns.Remove(stop);
    }

    /// <summary>來源資料夾有變動（系統送來的通知，在系統的執行緒上）：閒下來時再讀一次來源，再要一次主畫面</summary>
    private void SourceChanged() =>
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            service!.LoadScanned(SourceChanged);
            DataContext = service.LoadBoard(Model);
        });

    /// <summary>送或測開始、每一台結束：再要一次主畫面</summary>
    private void Moved() =>
        DataContext = service!.LoadBoard(Model);

    /// <summary>這一頁的高度變了：機台表最多長到下面那一塊還留它的最小高度</summary>
    /// <param name="sender">這一頁的格子</param>
    /// <param name="e">高度變了</param>
    private void Fit(object sender, SizeChangedEventArgs e) =>
        Machines.MaxHeight = Math.Max(0, Left.ActualHeight
            - Left.RowDefinitions[0].ActualHeight
            - Left.RowDefinitions[1].ActualHeight
            - Left.RowDefinitions[3].ActualHeight
            - Left.RowDefinitions[4].ActualHeight
            - Left.RowDefinitions[5].MinHeight);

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

    /// <summary>最近送出與測試的工具列改了搜尋字或日期、按了重試（表格交出的字）：寫回 Model，再要一次主畫面（日期看不懂的那一邊先不篩，原因由表格寫）</summary>
    /// <param name="sender">最近送出與測試</param>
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

    #region 選機台

    /// <summary>勾或取消一台、按全選：看得到的那幾台的勾（表格已經寫回）交給 Service，再要一次主畫面</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">勾了哪一列（全選是 null）</param>
    private void Check(object? sender, Table.Act e)
    {
        service!.LoadChecked(Model.machines);

        DataContext = service.LoadBoard(Model);
    }

    /// <summary>改勾上次送的：清掉搜尋，只勾上次送的那幾台，再要一次主畫面</summary>
    /// <param name="sender">改勾上次送的</param>
    /// <param name="e">點一下</param>
    private void PickLast(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("改勾上次送的", "VncscpLogic.CheckLast", ("機台", Model.last_title));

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

    /// <summary>遠端路徑那一格打完字（Enter 或離開）：記下新的遠端路徑，再要一次主畫面</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台、打的字</param>
    private void PathEdited(object? sender, Table.Act e)
    {
        var act = Actions.Start("改遠端路徑", "VncscpLogic.ChangePath", ("機台", (e.Item as VncscpLogic.MachineRow)?.title ?? string.Empty), ("遠端路徑", e.Text));

        try
        {
            var answer = service!.LoadPathChanged((e.Item as VncscpLogic.MachineRow)?.id ?? 0, $"{e.Text}");

            // 擋下了：格子留著打的字、框線轉紅，表格正上方寫原因；存了就換回存著的
            Model.path_edit_id = answer.path_id;
            Model.path_typed = answer.path;
            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>遠端路徑那一格按 Esc：擋下的值不留，換回存著的那一個，再要一次主畫面</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台</param>
    private void PathReverted(object? sender, Table.Act e)
    {
        Model.path_edit_id = 0;
        Model.path_typed = string.Empty;
        DataContext = service!.LoadBoard(Model);
    }

    /// <summary>機台表的連結：「瀏覽…」打開下面的機台上的資料夾看那一台；「取消」只停那一台</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">哪一台、哪一欄</param>
    private void MachineLinked(object? sender, Table.Act e)
    {
        new[] { e }.Where(one => one.Key == "browse").ToList().ForEach(one => Browse((one.Item as VncscpLogic.MachineRow)?.id ?? 0, (one.Item as VncscpLogic.MachineRow)?.title ?? Model.browse.title, null));
        new[] { e }.Where(one => one.Key == "stop").ToList().ForEach(one => CancelRow(one.Item));
    }

    /// <summary>只勾了一台時的「編輯…」：用新增機台那一列帶出那一台</summary>
    /// <param name="sender">編輯…</param>
    /// <param name="e">點一下</param>
    private void EditOne(object sender, RoutedEventArgs e) =>
        OpenEdit(Model.one_id);

    /// <summary>在機台上按右鍵：選單開在按的那一點，超出這一頁就往內收，離邊 8（照畫布 VncMain）</summary>
    /// <param name="sender">機台表</param>
    /// <param name="e">要開選單（按在表頭、空白處的，機台表已經擋掉，不會到這裡）</param>
    /// <remarks>放選單時拿到的大小是螢幕像素，按的那一點與離邊 8 照這一頁的寬換算成同一個單位；
    /// 選單外圍留給陰影的 8 算在選單大小裡，所以右邊、下面收到選單的框離這一頁的邊 8</remarks>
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
            var left = Math.Max(8 * k, Math.Min(at.X * k, page.Width - menu.Width));
            var top = Math.Max(8 * k, Math.Min(at.Y * k, page.Height - menu.Height));
            return new[] { new CustomPopupPlacement(new Point(left, top), PopupPrimaryAxis.None) };
        };
    }

    /// <summary>右鍵選單的「編輯…」：用新增機台那一列帶出那一台</summary>
    /// <param name="sender">編輯…</param>
    /// <param name="e">點一下</param>
    private void MenuEdit(object sender, RoutedEventArgs e) =>
        OpenEdit((Machines.ContextMenu.Tag as VncscpLogic.MachineRow)?.id ?? 0);

    /// <summary>只勾了一台時的「移除」：先問</summary>
    /// <param name="sender">移除</param>
    /// <param name="e">點一下</param>
    private void RemoveOne(object sender, RoutedEventArgs e) =>
        AskRemove(Model.one_id);

    /// <summary>右鍵選單的「移除」：先問</summary>
    /// <param name="sender">移除</param>
    /// <param name="e">點一下</param>
    private void MenuRemove(object sender, RoutedEventArgs e) =>
        AskRemove((Machines.ContextMenu.Tag as VncscpLogic.MachineRow)?.id ?? 0);

    /// <summary>右鍵選單的「取消」：只停那一台，其他照送</summary>
    /// <param name="sender">取消</param>
    /// <param name="e">點一下</param>
    private void MenuCancel(object sender, RoutedEventArgs e) =>
        CancelRow(Machines.ContextMenu.Tag);

    /// <summary>編輯一台：新增機台那一列打開、帶出那一台的名稱、IP、Port、VNC 密碼，按鈕寫儲存；游標放在名稱</summary>
    /// <param name="id">那一台的編號</param>
    private void OpenEdit(int id)
    {
        var answer = service!.LoadEditing(id);

        quiet = true;
        new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(one =>
        {
            Model.add_open = true;
            Model.edit_id = id;
            Model.edit_title = one.title;
            Model.add = one.draft;
            Model.add_answer = null;
            Model.show_password = false;
            Model.remove_id = 0;
        });
        DataContext = service.LoadBoard(Model);
        quiet = false;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => name.Focus());
    }

    /// <summary>要移除一台：工具列寫「移除 X？紀錄留著」，再要一次主畫面</summary>
    /// <param name="id">那一台的編號</param>
    private void AskRemove(int id)
    {
        var answer = service!.LoadRemoving(id);

        new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(one =>
        {
            Model.remove_id = id;
            Model.remove_title = one.title;
        });
        DataContext = service.LoadBoard(Model);
    }

    /// <summary>確定移除：記下移除（紀錄留著）；正在編輯的就是它，新增機台那一列收起來；再要一次主畫面</summary>
    /// <param name="sender">移除</param>
    /// <param name="e">點一下</param>
    private void RemoveYes(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("移除機台", "VncscpLogic.Remove", ("機台", Model.remove_title));

        try
        {
            var id = Model.remove_id;
            var answer = service!.LoadRemoved(id);

            quiet = true;
            Model.remove_id = 0;
            new[] { Model }.Where(one => one.edit_id == id).ToList().ForEach(one =>
            {
                one.add_open = false;
                one.edit_id = 0;
                one.add = new VncscpLogic.MachineInput();
                one.add_answer = null;
                one.show_password = false;
            });
            DataContext = service.LoadBoard(Model);
            quiet = false;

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

    /// <summary>收起新增機台那一列：打到一半的、底下的結果、顯示密碼、編輯的是哪一台都清掉，再要一次主畫面</summary>
    /// <param name="sender">取消</param>
    /// <param name="e">點一下或 Esc</param>
    private void CloseAdd(object sender, RoutedEventArgs e)
    {
        quiet = true;
        Model.add_open = false;
        Model.edit_id = 0;
        Model.edit_title = string.Empty;
        Model.add = new VncscpLogic.MachineInput();
        Model.add_answer = null;
        Model.show_password = false;

        DataContext = service!.LoadBoard(Model);
        quiet = false;
    }

    /// <summary>新增機台那一列：Enter 加入或儲存、Esc 收起</summary>
    /// <param name="sender">新增機台那一列</param>
    /// <param name="e">按鍵</param>
    private void AddKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddMachine(sender, e);
        if (e.Key == Key.Escape) CloseAdd(sender, e);
        e.Handled = e.Key is Key.Enter or Key.Escape;
    }

    /// <summary>加入一台或存編輯的那一台：那一列打的字交給 Service；加入了那一列清空、底下綠字寫加入了哪一台，游標回名稱；存好了收起那一列；填錯底下紅字、游標放到那一格</summary>
    /// <param name="sender">加入或儲存</param>
    /// <param name="e">點一下或 Enter</param>
    private void AddMachine(object sender, RoutedEventArgs e)
    {
        var editing = Model.edit_id > 0;
        var act = editing
            ? Actions.Start("編輯機台", "VncscpLogic.Save", ("機台", Model.edit_title), ("名稱", $"{Model.add.name}"), ("IP", $"{Model.add.ip}"), ("Port", $"{Model.add.port}"))
            : Actions.Start("新增機台", "VncscpLogic.Add", ("名稱", $"{Model.add.name}"), ("IP", $"{Model.add.ip}"), ("Port", $"{Model.add.port}"));

        try
        {
            var answer = editing ? service!.LoadSaved(Model.edit_id, Model.add) : service!.LoadAdded(Model.add);
            var saved = editing && answer.kind == "success";

            // 那一列接著要擺的字與底下的結果；存好了收起那一列
            quiet = true;
            Model.add = answer.draft;
            Model.add_answer = saved ? null : answer;
            Model.show_password = answer.kind != "success" && Model.show_password;
            Model.add_open = !saved;
            Model.edit_id = saved ? 0 : Model.edit_id;
            Model.edit_title = saved ? string.Empty : Model.edit_title;
            DataContext = service.LoadBoard(Model);
            quiet = false;

            new[] { answer.field }.Where(one => !saved && one.Length > 0).Select(one => FindName(one)).OfType<UIElement>().ToList().ForEach(one => one.Focus());

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>新增機台那一列的名稱、IP、Port、顯示著的密碼打字：打的字寫回 Model；打的是填錯的那一格，那一格的錯拿掉，剛加入的那一句換回說明，再要一次主畫面</summary>
    /// <param name="sender">那一格（Tag 是 name、ip、port、password）</param>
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

    #region 來源

    /// <summary>選資料夾：整個資料夾（含子資料夾）都送；下次打開還是它；按了取消就不換；下面換到要送的檔，再要一次主畫面</summary>
    /// <param name="sender">選擇資料夾</param>
    /// <param name="e">點一下</param>
    private void PickFolder(object sender, RoutedEventArgs e)
    {
        // 第一步：選；按了取消就什麼都不做
        var pick = new OpenFolderDialog { Title = $"{FindResource("PickFolderTitle")}" };

        if (pick.ShowDialog() != true)
        {
            return;
        }

        // 第二步：讀它，下面換到要送的檔，再要一次主畫面
        var act = Actions.Start("選擇資料夾", "VncscpLogic.Scan", ("資料夾", pick.FolderName));

        try
        {
            var answer = service!.LoadFolderPicked(pick.FolderNames, SourceChanged);

            Model.lower = "files";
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

    /// <summary>選檔案：只送挑的那幾個；按了取消就不換；下面換到要送的檔，再要一次主畫面</summary>
    /// <param name="sender">選擇檔案</param>
    /// <param name="e">點一下</param>
    private void PickFiles(object sender, RoutedEventArgs e)
    {
        // 第一步：挑；按了取消就什麼都不做
        var pick = new OpenFileDialog { Title = $"{FindResource("PickFilesTitle")}", Multiselect = true };

        if (pick.ShowDialog() != true)
        {
            return;
        }

        // 第二步：讀那幾個，下面換到要送的檔，再要一次主畫面
        var act = Actions.Start("選擇檔案", "VncscpLogic.Scan", ("檔案", string.Join("、", pick.FileNames)));

        try
        {
            var answer = service!.LoadFilesPicked(pick.FileNames, SourceChanged);

            Model.lower = "files";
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

    #endregion

    #region 最近送出與測試、機台上的資料夾

    /// <summary>換下面那一塊的分頁；機台上的資料夾還沒看過任何一台就看第一台勾選的（沒勾就第一台）</summary>
    /// <param name="sender">分頁（Tag 是 log、files、browse）</param>
    /// <param name="e">點一下</param>
    private void TabPicked(object sender, RoutedEventArgs e)
    {
        Model.lower = $"{((FrameworkElement)sender).Tag}";
        DataContext = service!.LoadBoard(Model);

        new[] { Model }.Where(one => one.lower == "browse" && !one.browse.on).ToList().ForEach(_ => Browse(0, Model.browse.title, null));
    }

    /// <summary>點最近送出與測試的一筆：右邊換成那一筆</summary>
    /// <param name="sender">最近送出與測試</param>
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
            Actions.Start("複製最近送出與測試的一筆", "Clipboard.SetText", ("機台", Model.pick.machine_text), ("時間", Model.pick.at_text)).Fail(error);
        }

        Model.pick_id = Model.pick.id;
        Model.copied = copied;
        DataContext = service!.LoadBoard(Model);
    }

    /// <summary>可能的原因後面的「看機台上的這個資料夾」：下面換到機台上的資料夾，打開那一台的那一個資料夾</summary>
    /// <param name="sender">那個連結（DataContext 是那一條原因）</param>
    /// <param name="e">點一下</param>
    private void LookFolder(object sender, RoutedEventArgs e) =>
        new[] { ((FrameworkElement)sender).DataContext }.OfType<VncscpLogic.CauseRow>().ToList().ForEach(one => Browse(one.look_machine, one.look_title, one.look_path));

    /// <summary>位置的一段：到那一層</summary>
    /// <param name="sender">那一段（Tag 是到哪裡）</param>
    /// <param name="e">點一下</param>
    private void CrumbGo(object sender, RoutedEventArgs e) =>
        Browse(0, Model.browse.title, $"{((FrameworkElement)sender).Tag}");

    /// <summary>清單上的資料夾、磁碟：進去</summary>
    /// <param name="sender">清單</param>
    /// <param name="e">哪一項</param>
    private void EntryGo(object? sender, Table.Act e) =>
        new[] { e.Item }.OfType<VncscpLogic.EntryRow>().Where(one => one.go is not null).ToList().ForEach(one => Browse(0, Model.browse.title, one.go));

    /// <summary>重新整理、重試：同一個資料夾再讀一次（連不上的重新連）</summary>
    /// <param name="sender">重新整理或重試</param>
    /// <param name="e">點一下</param>
    private void BrowseReload(object sender, RoutedEventArgs e) =>
        Browse(0, Model.browse.title, Model.browse.here);

    /// <summary>看一台機台上的一個資料夾：下面換到機台上的資料夾，連線、讀取時都再要一次主畫面；讀到了、讀不到都記進日誌</summary>
    /// <param name="id">那一台；0 是正在看的那一台</param>
    /// <param name="title">那一台怎麼認（記進日誌用）</param>
    /// <param name="dir">那一個資料夾；null 是從那一台現在的遠端路徑開始</param>
    private async void Browse(int id, string title, string? dir)
    {
        var act = Actions.Start("瀏覽機台上的資料夾", "VncscpLogic.Browse", ("機台", title), ("資料夾", dir ?? "（那一台的遠端路徑）"));

        try
        {
            Model.lower = "browse";
            var answer = await service!.LoadBrowsed(id, dir, Moved);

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

    /// <summary>新增資料夾…：清單上面多一列，游標放在名稱</summary>
    /// <param name="sender">新增資料夾…</param>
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
        // 還沒顯示過、或是整份換掉時跟著換的字，都不算打字
        if (service is null || !Model.browse_tried)
        {
            ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            return;
        }

        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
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

    /// <summary>建立：名稱能建才請機台建，建好直接進到那個資料夾；名稱不能建底下紅字；機台建不出照實寫在橫幅</summary>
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

    /// <summary>設成遠端路徑：把正在看的資料夾填進那一台的遠端路徑（跟在格子裡改一樣檢查）</summary>
    /// <param name="sender">設成遠端路徑</param>
    /// <param name="e">點一下</param>
    private void BrowseUse(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("設成遠端路徑", "VncscpLogic.ChangePath", ("機台", Model.browse.title), ("遠端路徑", Model.browse.here));

        try
        {
            var answer = service!.LoadUsedHere();

            DataContext = service.LoadBoard(Model);

            new[] { answer }.Where(one => one.kind != "error").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind == "error").ToList().ForEach(one => act.Fail(one.message));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    #endregion

    #region 送出與測試

    /// <summary>送到勾選的機台：先再讀一次來源，送的就是現在的檔；每台送到自己的遠端路徑、同時送；送完再要一次主畫面</summary>
    /// <param name="sender">送到勾選的</param>
    /// <param name="e">點一下</param>
    private async void Send(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("送出", "VncscpLogic.Send", ("機台", $"{Model.checked_count} 台"), ("來源", $"{Model.folder_text} · {Model.source_text}"));

        try
        {
            Model.remove_id = 0;
            Model.pick_id = 0;
            service!.LoadScanned(SourceChanged);
            var answer = await service.LoadSent(Moved);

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

    /// <summary>測試連線：勾選的每台連一次、登入一次，記下花了多久；測完再要一次主畫面</summary>
    /// <param name="sender">測試連線</param>
    /// <param name="e">點一下</param>
    private async void Test(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("測試連線", "VncscpLogic.Test", ("機台", $"{Model.checked_count} 台"));

        try
        {
            Model.remove_id = 0;
            Model.pick_id = 0;
            var answer = await service!.LoadTested(Moved);

            DataContext = service.LoadBoard(Model);

            // 沒全部成功：記下每一台沒成功的事實（哪一台、IP:Port、哪一步、機台回了什麼）
            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.reason));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>全部取消：停下這一批還在跑的每一台；每一台停下來時由 Moved 再要一次主畫面</summary>
    /// <param name="sender">全部取消</param>
    /// <param name="e">點一下</param>
    private void CancelAll(object sender, RoutedEventArgs e)
    {
        var act = Actions.Start("全部取消", "VncscpLogic.Cancel", ("動作", Model.sending ? "送出" : "測試連線"));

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

    /// <summary>取消一台：只停那一台，其他照送；它停下來時由 Moved 再要一次主畫面</summary>
    /// <param name="row">那一台</param>
    private void CancelRow(object? row)
    {
        var act = Actions.Start("取消", "VncscpLogic.Cancel", ("機台", (row as VncscpLogic.MachineRow)?.title ?? string.Empty));

        try
        {
            var answer = service!.LoadCancelled((row as VncscpLogic.MachineRow)?.id ?? -1);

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
}
