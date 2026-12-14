using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Service;

namespace HelixStudio.Views;

/// <summary>移除工具前的確認框（控制器）：打對名稱才按得下移除；使用者的一個動作一支，交給 CatalogService，拿回來的 Model 整份綁上</summary>
public partial class RemovePanel : UserControl
{
    private readonly CatalogService service = new();

    /// <summary>現在綁著的那一份；還沒蓋上過是空的一份</summary>
    private CatalogLogic.RemoveView Model => DataContext as CatalogLogic.RemoveView ?? new CatalogLogic.RemoveView();

    /// <summary>移除了</summary>
    public event EventHandler? Removed;

    /// <summary>保留這支工具，收掉確認框</summary>
    public event EventHandler? Closed;

    /// <summary>備好這一層</summary>
    public RemovePanel()
    {
        InitializeComponent();
    }

    #region 移除

    /// <summary>蓋上確認框：名稱、空的確認框，游標在框裡</summary>
    /// <param name="toolNo">要移除的那一支</param>
    public void Open(string toolNo)
    {
        DataContext = service.LoadConfirm(toolNo, string.Empty);

        Dispatcher.BeginInvoke(() => ConfirmText.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>在確認框裡打字：打對名稱才按得下移除</summary>
    private void TypeName(object sender, TextChangedEventArgs e)
    {
        DataContext = service.LoadConfirm(Model.tool_no, ((TextBox)sender).Text);
    }

    /// <summary>保留這支工具：收掉確認框</summary>
    private void Keep(object sender, RoutedEventArgs e) =>
        Closed?.Invoke(this, EventArgs.Empty);

    /// <summary>名稱打對了：記一次移除、刪掉檔案，交給主視窗收掉確認框</summary>
    private void Confirm(object sender, RoutedEventArgs e)
    {
        // 第一步：這一次移除記進日誌，掛在這一支工具底下（輸入是工具名稱）
        var act = new Journal { ToolNo = Model.tool_no }.Start("移除工具", "CatalogLogic.Remove", ("工具", Model.name));

        try
        {
            // 第二步：記一次移除（記成這個動作做的，日誌併成一筆）、刪掉檔案；移不掉的原因記進日誌
            var answer = service.LoadRemoved(Model.tool_no, Model.typed, Journal.StartOf(act));

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

            // 第三步：交給主視窗收掉確認框，側欄、狀態列、工具目錄重讀
            Removed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>按 Esc：保留這支工具</summary>
    private void Escape(object sender, KeyEventArgs e) =>
        new[] { e.Key }.Where(one => one == Key.Escape).ToList().ForEach(_ =>
        {
            e.Handled = true;
            Closed?.Invoke(this, EventArgs.Empty);
        });

    #endregion
}
