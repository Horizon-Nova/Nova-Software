using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HelixStudio.Logic;
using HelixStudio.Service;

namespace HelixStudio.Views;

/// <summary>指令面板（控制器）：打字、上下鍵、Enter、Esc；使用者的一個動作一支，交給 CatalogService，拿回來的 Model 整份綁上</summary>
public partial class PalettePanel : UserControl
{
    private readonly CatalogService service = new();

    /// <summary>現在綁著的那一份；還沒打開過是空的一份</summary>
    private CatalogLogic.PaletteView Model => DataContext as CatalogLogic.PaletteView ?? new CatalogLogic.PaletteView();

    /// <summary>選了一支工具：主視窗開它（帶著那一列，名稱記成搜尋過的字）</summary>
    public event EventHandler<CatalogLogic.PaletteItem>? Opened;

    /// <summary>選了「工具目錄」</summary>
    public event EventHandler? Cataloged;

    /// <summary>選了「開啟設定」</summary>
    public event EventHandler? Setting;

    /// <summary>收起面板（Esc、點外面）</summary>
    public event EventHandler? Closed;

    /// <summary>備好這一層</summary>
    public PalettePanel()
    {
        InitializeComponent();
    }

    #region 指令面板

    /// <summary>打開指令面板：每次都從空的字開始，游標在搜尋框裡</summary>
    public void Open()
    {
        DataContext = service.LoadPalette(string.Empty, -1, 0);

        Dispatcher.BeginInvoke(() => Query.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>打字搜尋：上下鍵的位置從頭算</summary>
    private void Find(object sender, TextChangedEventArgs e)
    {
        DataContext = service.LoadPalette(((TextBox)sender).Text, -1, 0);
    }

    /// <summary>上下鍵移、Enter 開停著的那一列（沒移過就開第一列）、Esc 關掉</summary>
    private void Keys(object sender, KeyEventArgs e)
    {
        new[] { e.Key }.Where(one => one is Key.Down or Key.Up).ToList().ForEach(one =>
        {
            e.Handled = true;
            DataContext = service.LoadPalette(Model.word, Model.at, one == Key.Down ? 1 : -1);
        });

        new[] { e.Key }.Where(one => one == Key.Enter).ToList().ForEach(_ =>
        {
            e.Handled = true;
            Model.rows.Where(one => one.lit).Concat(Model.rows).Take(1).ToList().ForEach(Take);
        });

        new[] { e.Key }.Where(one => one == Key.Escape).ToList().ForEach(_ =>
        {
            e.Handled = true;
            Closed?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>點一列</summary>
    private void Pick(object sender, RoutedEventArgs e) =>
        Take((CatalogLogic.PaletteItem)((Button)sender).DataContext);

    /// <summary>點面板以外的地方：關掉</summary>
    private void Dismiss(object sender, MouseButtonEventArgs e) =>
        new[] { e.OriginalSource }.Where(one => one == sender).ToList().ForEach(_ => Closed?.Invoke(this, EventArgs.Empty));

    /// <summary>做那一列：工具交給主視窗開，動作交給主視窗做（主視窗收起面板）</summary>
    /// <param name="item">選中的那一列</param>
    private void Take(CatalogLogic.PaletteItem item)
    {
        new[] { item }.Where(one => one.tool_no.Length > 0).ToList().ForEach(one => Opened?.Invoke(this, one));
        new[] { item }.Where(one => one.action == "catalog").ToList().ForEach(_ => Cataloged?.Invoke(this, EventArgs.Empty));
        new[] { item }.Where(one => one.action == "settings").ToList().ForEach(_ => Setting?.Invoke(this, EventArgs.Empty));
    }

    #endregion
}
