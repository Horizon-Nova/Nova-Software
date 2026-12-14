using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HelixStudio.Logic;
using HelixStudio.Service;

namespace HelixStudio.Views;

/// <summary>工具目錄這一頁（控制器）：左邊清單，右邊選中那一支的資訊；使用者的一個動作一支，交給 CatalogService，拿回來的 Model 整份綁上</summary>
public partial class CatalogPanel : UserControl
{
    private readonly CatalogService service = new();

    /// <summary>現在綁著的那一份；還沒顯示過是空的一份</summary>
    private CatalogLogic.CatalogView Model => DataContext as CatalogLogic.CatalogView ?? new CatalogLogic.CatalogView();

    /// <summary>有人要開某一支工具</summary>
    public event EventHandler<string>? Launched;

    /// <summary>有人要匯入工具套件</summary>
    public event EventHandler? Importing;

    /// <summary>有人按了移除工具：主視窗蓋上確認框，帶的是工具代碼</summary>
    public event EventHandler<string>? Removing;

    /// <summary>切成自動啟動：主視窗在背景啟動它，帶的是工具代碼</summary>
    public event EventHandler<string>? Started;

    /// <summary>備好這一頁</summary>
    public CatalogPanel()
    {
        InitializeComponent();
    }

    #region 工具目錄

    /// <summary>工具目錄顯示出來（打開平台、回工具目錄）：照現在的搜尋字與選中那一支，從 vw_catalog 重讀一次</summary>
    private async void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        var (keyword, picked) = (Model.query, Model.picked);

        // 在另一條執行緒讀（另開一份 CatalogService，不跟畫面執行緒共用同一個資料庫連線）
        DataContext = await Task.Run(() => new CatalogService().LoadCatalog(keyword, picked, string.Empty));
    }

    /// <summary>匯入、移除、重試之後：清掉搜尋字，選中最後匯入的那一支（空的就留著原本選的），右邊回到總覽</summary>
    /// <param name="toolNo">最後匯入的那一支；沒有是空字串</param>
    public void Show(string toolNo)
    {
        Tabs.SelectedIndex = 0;

        DataContext = service.LoadCatalog(string.Empty, toolNo.Length > 0 ? toolNo : Model.picked, string.Empty);
    }

    /// <summary>打字搜尋</summary>
    private void Search(object sender, TextChangedEventArgs e)
    {
        DataContext = service.LoadCatalog(((TextBox)sender).Text, Model.picked, string.Empty);
    }

    /// <summary>清除搜尋字、看全部</summary>
    private void Clear(object sender, RoutedEventArgs e)
    {
        DataContext = service.LoadCatalog(string.Empty, Model.picked, string.Empty);
    }

    /// <summary>點清單的一列：選它，右邊換成那一支，從頂端看起；焦點留在清單上，接著可以用上下鍵與 Enter</summary>
    private void Pick(object sender, MouseButtonEventArgs e)
    {
        // 第一步：點的是哪一列（點在列裡的圖示或字上，帶的都是那一列）
        var row = (ItemsControl.ContainerFromElement(ToolList, (DependencyObject)e.OriginalSource) as ListBoxItem)?.DataContext as CatalogLogic.RowItem;

        // 第二步：焦點放到清單上
        ToolList.Focus();

        // 第三步：換成那一支
        new[] { row }.OfType<CatalogLogic.RowItem>().Where(one => one.tool_no != Model.picked).ToList().ForEach(one =>
        {
            DataContext = service.LoadCatalog(Model.query, one.tool_no, string.Empty);
            InfoScroll.ScrollToTop();
        });
    }

    /// <summary>在清單上按上下鍵：選上一列或下一列（到頭就停在那裡），右邊從頂端看起；按 Enter：開選中的那一支</summary>
    private void ListKey(object sender, KeyEventArgs e)
    {
        // 第一步：上下鍵要停到哪一列
        var step = e.Key == Key.Down ? 1 : e.Key == Key.Up ? -1 : 0;
        var to = Math.Max(0, Math.Min(Model.rows.Count - 1, Model.chosen + step));

        // 第二步：Enter 開選中的那一支
        new[] { e.Key }.Where(one => one == Key.Enter && Model.picked.Length > 0).ToList().ForEach(_ =>
        {
            e.Handled = true;
            Launched?.Invoke(this, Model.picked);
        });

        // 第三步：上下鍵換一列
        new[] { step }.Where(one => one != 0).ToList().ForEach(_ => e.Handled = true);
        Model.rows.Skip(to).Take(1).Where(_ => step != 0 && to != Model.chosen).ToList().ForEach(one =>
        {
            DataContext = service.LoadCatalog(Model.query, one.tool_no, string.Empty);
            ToolList.ScrollIntoView(ToolList.Items[to]);
            InfoScroll.ScrollToTop();
        });
    }

    /// <summary>在清單上點兩下一列：開那一支（和右邊「開啟」鈕同一個去處）</summary>
    private void OpenRow(object sender, MouseButtonEventArgs e) =>
        new[] { (ItemsControl.ContainerFromElement(ToolList, (DependencyObject)e.OriginalSource) as ListBoxItem)?.DataContext as CatalogLogic.RowItem }.OfType<CatalogLogic.RowItem>().ToList()
            .ForEach(one => Launched?.Invoke(this, one.tool_no));

    /// <summary>按開啟：開那一支</summary>
    private void Launch(object sender, RoutedEventArgs e) =>
        Launched?.Invoke(this, $"{((FrameworkElement)sender).Tag}");

    /// <summary>按匯入工具套件</summary>
    private void Import(object sender, RoutedEventArgs e) =>
        Importing?.Invoke(this, EventArgs.Empty);

    /// <summary>按移除工具：確認框蓋住整個視窗，交給主視窗</summary>
    private void AskRemove(object sender, RoutedEventArgs e) =>
        Removing?.Invoke(this, $"{((FrameworkElement)sender).Tag}");

    /// <summary>切自動啟動：記一次切換；切成開就在背景啟動它</summary>
    private void FlipAutostart(object sender, RoutedEventArgs e)
    {
        // 第一步：記一次切換
        var view = service.LoadAutostart(Model.picked, ((CheckBox)sender).IsChecked == true);

        // 第二步：切成開的在背景啟動
        view.starts.ForEach(one => Started?.Invoke(this, one));

        // 第三步：照 vw_catalog 重讀
        DataContext = service.LoadCatalog(Model.query, Model.picked, string.Empty);
    }

    /// <summary>換一個分頁：從頂端看起</summary>
    private void PickTab(object sender, SelectionChangedEventArgs e) =>
        InfoScroll?.ScrollToTop();

    /// <summary>點一張截圖：蓋在整個工具目錄上放大</summary>
    private void ZoomIn(object sender, RoutedEventArgs e)
    {
        DataContext = service.LoadCatalog(Model.query, Model.picked, $"{((FrameworkElement)sender).Tag}");
        Zoom.Focus();
    }

    /// <summary>點放大的截圖或外面：收起來</summary>
    private void ZoomOut(object sender, MouseButtonEventArgs e)
    {
        DataContext = service.LoadCatalog(Model.query, Model.picked, string.Empty);
    }

    /// <summary>按 Esc：收起放大的截圖</summary>
    private void ZoomKey(object sender, KeyEventArgs e) =>
        new[] { e.Key }.Where(one => one == Key.Escape).ToList().ForEach(_ =>
        {
            e.Handled = true;
            DataContext = service.LoadCatalog(Model.query, Model.picked, string.Empty);
        });

    #endregion
}
