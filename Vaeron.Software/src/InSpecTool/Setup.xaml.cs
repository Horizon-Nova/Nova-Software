using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HelixStudio.Contract;
using InSpecTool.Logic;
using InSpecTool.Service;

namespace InSpecTool;

/// <summary>InSpecTool 的設定：掛在平台設定的「工具 › InSpecTool」那一節；鎖著或解開由平台的工具金鑰管（鎖著時平台把這一節停用，這裡照它換成只看的那一頁）</summary>
/// <remarks>畫面上的控制器：使用者的一個動作一支，交給 InspecService，拿回來的 Model 整份綁上（DataContext 只在這一節顯示出來時與每一個動作的最後設）。
/// 每改一項就記進平台的日誌，並通知量測頁照新的設定重新擺（改設定要立即生效）。平台設定的搜尋字交進來就只留搜到的那幾項（<see cref="ISearch"/>）。畫面上每一格都在 XAML 綁著 Model，這裡不改任何一格；標籤與說明寫在 XAML。</remarks>
public partial class Setup : UserControl, ITool, IData, IActions, IArchive, ISearch
{
    /// <summary>設定改了：開著的量測頁照新的設定重新擺</summary>
    public static event EventHandler? Changed;

    /// <summary>平台載入後塞進來的保險箱；這支工具用不到，只為符合合約</summary>
    public ISecrets Secrets { get; set; } = null!;

    /// <summary>平台載入後塞進來的資料庫連線</summary>
    public string Connection { get; set; } = string.Empty;

    /// <summary>平台載入後塞進來的日誌</summary>
    public IActionLog Actions { get; set; } = null!;

    /// <summary>平台載入後塞進來的封存；設定不讀紀錄，只交給串接</summary>
    public IArchiveReader Archive { get; set; } = null!;

    /// <summary>平台設定這一次的搜尋字：平台建立這一節之後、每一次重擺設定頁時交進來；換了字就照它篩這一節（還沒顯示出來也先照 vw_inspec 擺好再篩），同一個字不重篩</summary>
    public string Search
    {
        get => search;
        set
        {
            if (value == search && DataContext is InspecLogic.SetupModel) return;

            // 記下這一次的字；還沒擺過就先照 vw_inspec 擺一次
            search = value;
            service ??= new InspecService(Connection, Archive);

            // 只留搜到的那幾項，記下搜到幾項
            DataContext = service.LoadFound(DataContext as InspecLogic.SetupModel ?? service.LoadSetup(null, null, false), search, Words());
        }
    }

    /// <summary>照 Search 搜到幾項：沒打字是一共幾項，一項都沒搜到是 0</summary>
    public int Found => (DataContext as InspecLogic.SetupModel)?.found ?? 0;

    /// <summary>平台交進來的那一個搜尋字；還沒交過是空字串</summary>
    private string search = string.Empty;

    /// <summary>這支工具的串接；第一次顯示出來時照平台塞進來的連線建立</summary>
    private InspecService? service;

    /// <summary>打過字、還沒離開的那幾格（路徑是哪一項設定，欄位是哪一列）：離開時只有打過字的才存</summary>
    private readonly HashSet<object> typed = [];

    /// <summary>現在綁著的那一份</summary>
    private InspecLogic.SetupModel Model => (InspecLogic.SetupModel)DataContext;

    /// <summary>備好這一節</summary>
    public Setup()
    {
        InitializeComponent();
    }

    /// <summary>在路徑、欄位名稱或提示打了字：記下這一格打過字，離開時才存</summary>
    /// <param name="sender">那一格（路徑的 Tag 是哪一項設定，欄位的 DataContext 是那一列）</param>
    /// <param name="e">打的字寫進 Model</param>
    private void Typing(object sender, System.Windows.Data.DataTransferEventArgs e)
    {
        typed.Add(((FrameworkElement)sender).Tag as string ?? ((FrameworkElement)sender).DataContext);
    }

    /// <summary>這一節顯示出來：照 vw_inspec 擺一次設定與欄位結構，照平台設定現在的搜尋字篩；這次打開還沒存過，旁邊不寫已儲存</summary>
    /// <param name="sender">這一節</param>
    /// <param name="e">顯示或藏起來</param>
    private void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) return;

        service ??= new InspecService(Connection, Archive);
        DataContext = service.LoadFound(service.LoadSetup(null, null, false), search, Words());
    }

    /// <summary>鎖定了（時間到自動鎖定、按了鎖定）：還在打、還沒存的路徑與欄位照離開那一格時一樣存起來</summary>
    /// <param name="sender">這一節</param>
    /// <param name="e">停用或啟用</param>
    private void Locked(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 沒有打過字、還沒存的那幾格就沒有要存的（剛點進這一節、鎖著擺上來時也會停用一次，不記進日誌）
        if (IsEnabled || service is null || DataContext is not InspecLogic.SetupModel || typed.Count == 0) return;

        var act = Actions.Start("鎖定前存下工具設定", "InspecLogic.Flush");

        try
        {
            DataContext = service.LoadSetup(Model, service.LoadFlush(Model), false);
            typed.Clear();
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>選擇資料夾：Windows 的選資料夾視窗，選了就存那一項</summary>
    /// <param name="sender">選擇資料夾…（Tag 是哪一項設定）</param>
    /// <param name="e">這一次點擊</param>
    private void Browse(object sender, RoutedEventArgs e)
    {
        var key = $"{((FrameworkElement)sender).Tag}";
        var owner = new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)).Handle;
        var picked = HelixStudio.Contract.Folder.Pick(owner, Model.settings.GetValueOrDefault(key)?.path ?? string.Empty, (string)FindResource("FolderTitle"));

        if (picked.Length == 0) return;

        var act = Actions.Start("改工具設定", "InspecLogic.Change", ("設定", key), ("值", picked));

        try
        {
            DataContext = service!.LoadSetup(Model, service.LoadChange(Model, key, picked), true);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>路徑框離開時：打過字、而且跟存著的不一樣就存起來</summary>
    /// <param name="sender">路徑框（Tag 是哪一項設定）</param>
    /// <param name="e">離開這一格</param>
    private void PathChanged(object sender, RoutedEventArgs e)
    {
        var key = $"{((FrameworkElement)sender).Tag}";
        if (!typed.Remove(key)) return;

        var act = Actions.Start("改工具設定", "InspecLogic.Change", ("設定", key), ("值", Model.settings.GetValueOrDefault(key)?.path ?? string.Empty));

        try
        {
            DataContext = service!.LoadSetup(Model, service.LoadChange(Model, key), true);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>換了條碼解析間隔就存；擺上去時放進去的那一次不算</summary>
    /// <param name="sender">條碼解析間隔</param>
    /// <param name="e">這一次選取</param>
    private void IntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.RemovedItems.Count == 0 || e.AddedItems.Count == 0 || service is null) return;

        var act = Actions.Start("改工具設定", "InspecLogic.Change", ("設定", "interval"), ("值", $"{Model.settings.GetValueOrDefault("interval")?.number}"));

        try
        {
            DataContext = service.LoadSetup(Model, service.LoadChange(Model, "interval"), true);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>跑完要不要顯示結果</summary>
    /// <param name="sender">勾選框（Tag 是哪一項設定）</param>
    /// <param name="e">這一次點擊</param>
    private void ShowResultChanged(object sender, RoutedEventArgs e)
    {
        var key = $"{((FrameworkElement)sender).Tag}";
        var act = Actions.Start("改工具設定", "InspecLogic.Change", ("設定", key), ("值", $"{Model.settings.GetValueOrDefault(key)?.enabled}"));

        try
        {
            DataContext = service!.LoadSetup(Model, service.LoadChange(Model, key), true);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>新增一個欄位：最下面多一列，游標放在它的名稱；填了名稱離開就存</summary>
    /// <param name="sender">新增欄位</param>
    /// <param name="e">這一次點擊</param>
    private void Add(object sender, RoutedEventArgs e)
    {
        DataContext = service!.LoadAdded(Model);

        FieldRows.UpdateLayout();
        if (FieldRows.ItemContainerGenerator.ContainerFromIndex(Model.rows.Count - 1) is DependencyObject last) First<TextBox>(last)?.Focus();
    }

    /// <summary>點更多動作：在那顆按鈕下面打開上移、下移、移除</summary>
    /// <param name="sender">更多動作</param>
    /// <param name="e">這一次點擊</param>
    private void More(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;

        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    /// <summary>上移或下移一個欄位：條碼分段的順序跟著換，當場存</summary>
    /// <param name="sender">上移或下移（Tag 是 up 或 down）</param>
    /// <param name="e">這一次點擊</param>
    private void Move(object sender, RoutedEventArgs e)
    {
        var row = (InspecLogic.RowItem)((FrameworkElement)sender).DataContext;
        var up = $"{((FrameworkElement)sender).Tag}" == "up";
        var act = Actions.Start(up ? "上移欄位" : "下移欄位", "InspecLogic.Move", ("欄位", row.name));

        try
        {
            DataContext = service!.LoadSetup(Model, service.LoadMove(row.id, up), false);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>移除一個欄位，當場存</summary>
    /// <param name="sender">移除</param>
    /// <param name="e">這一次點擊</param>
    private void Remove(object sender, RoutedEventArgs e)
    {
        var row = (InspecLogic.RowItem)((FrameworkElement)sender).DataContext;
        var act = Actions.Start("移除欄位", "InspecLogic.Drop", ("欄位", row.name));

        try
        {
            DataContext = service!.LoadSetup(Model, service.LoadDrop(row.id), false);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>填法改了就存；擺上去時放進去的那一次不算</summary>
    /// <param name="sender">填法</param>
    /// <param name="e">這一次選取</param>
    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.RemovedItems.Count == 0) return;

        Saved(sender, e);
    }

    /// <summary>改了一個欄位（名稱、提示打過字離開那一格，切了量測頁可改，換了填法）：整個欄位寫下來</summary>
    /// <param name="sender">改了的那一格</param>
    /// <param name="e">這一次改動</param>
    private void Saved(object sender, RoutedEventArgs e)
    {
        var row = (InspecLogic.RowItem)((FrameworkElement)sender).DataContext;
        if (sender is TextBox && !typed.Remove(row)) return;

        var act = Actions.Start("改欄位", "InspecLogic.Save", ("欄位", row.name), ("InSpec 提示", row.prompt), ("填法", row.mode), ("量測頁可改", row.editable ? "可改" : "不可改"));

        try
        {
            DataContext = service!.LoadSetup(Model, service.LoadSave(row), true);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    #region 對照

    /// <summary>鎖著那一頁每一項與每一群寫死的字，照它的 Tag（設定代碼或群組代碼）：InspecLogic.Find 拿它加上現在的值比對</summary>
    private Dictionary<string, string> Words() =>
        Shut.Children.OfType<FrameworkElement>()
            .Where(one => one.Tag is string)
            .GroupBy(one => (string)one.Tag)
            .ToDictionary(group => group.Key, group => string.Join(" ", group.SelectMany(one => Texts(one))));

    /// <summary>一塊畫面裡寫死的字（標籤、說明、群組標題、欄名）：綁著值的、照值換字的不算，值由 InspecLogic 照 Model 比</summary>
    /// <param name="root">那一塊</param>
    private static IEnumerable<string> Texts(object root) =>
        new[] { root }.OfType<TextBlock>()
            .Where(one => !BindingOperations.IsDataBound(one, TextBlock.TextProperty) && DependencyPropertyHelper.GetValueSource(one, TextBlock.TextProperty).BaseValueSource == BaseValueSource.Local)
            .Select(one => one.Text)
            .Concat(new[] { root }.OfType<DependencyObject>().SelectMany(one => LogicalTreeHelper.GetChildren(one).Cast<object>()).SelectMany(Texts));

    /// <summary>在一列裡找第一個某種控制項</summary>
    /// <param name="root">那一列</param>
    private static T? First<T>(DependencyObject root) where T : DependencyObject =>
        Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(root))
            .Select(at => System.Windows.Media.VisualTreeHelper.GetChild(root, at))
            .Select(one => one as T ?? First<T>(one))
            .FirstOrDefault(one => one is not null);

    #endregion
}
