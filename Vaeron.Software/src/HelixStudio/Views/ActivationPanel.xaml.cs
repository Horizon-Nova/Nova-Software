using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Service;

namespace HelixStudio.Views;

/// <summary>啟用工具那一層（控制器）：申請碼、貼工具金鑰、啟用；使用者的一個動作一支，交給 CatalogService，拿回來的 Model 整份綁上</summary>
public partial class ActivationPanel : UserControl
{
    private readonly CatalogService service = new();

    /// <summary>現在綁著的那一份；還沒蓋上過是空的一份</summary>
    private CatalogLogic.ActivationView Model => DataContext as CatalogLogic.ActivationView ?? new CatalogLogic.ActivationView();

    /// <summary>啟用了：主視窗接著開這一支，帶的是工具代碼</summary>
    public event EventHandler<string>? Activated;

    /// <summary>按了回工具目錄</summary>
    public event EventHandler? Canceled;

    /// <summary>備好這一層</summary>
    public ActivationPanel()
    {
        InitializeComponent();
    }

    #region 啟用

    /// <summary>蓋上這一層：申請碼、空的金鑰框，游標在金鑰框裡</summary>
    /// <param name="toolNo">要啟用的那一支</param>
    public void Open(string toolNo)
    {
        DataContext = service.LoadActivation(toolNo, string.Empty, false, false, null);

        Dispatcher.BeginInvoke(() => KeyText.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>改了金鑰：上一次配不上的原因清掉，框下面回到說明</summary>
    private void TypeKey(object sender, TextChangedEventArgs e)
    {
        DataContext = service.LoadActivation(Model.tool_no, ((TextBox)sender).Text, Model.copied, Model.stuck, null);
    }

    /// <summary>複製申請碼：真的寫進剪貼簿才換成打勾的已複製；寫不進去（別的程式佔著剪貼簿）就把申請碼選取起來，框下面請操作員按 Ctrl+C</summary>
    private void CopyAsk(object sender, RoutedEventArgs e)
    {
        // 第一步：寫進剪貼簿（寫完會確認一次，寫不進去 Windows 回報錯誤）
        var copied = true;

        try
        {
            Clipboard.SetText(Model.ask);
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            // 別的程式佔著剪貼簿：改成選取申請碼，原文記進日誌
            copied = false;
            Journal.Kept(() => new LogService().LoadFailed(error, null));
        }

        // 第二步：按鈕與框下面照結果顯示
        DataContext = service.LoadActivation(Model.tool_no, Model.code, copied, !copied, Model.answer);

        // 第三步：寫不進去就選取申請碼，讓操作員自己複製
        new[] { copied }.Where(one => !one).ToList().ForEach(_ =>
        {
            AskText.Focus();
            AskText.SelectAll();
        });
    }

    /// <summary>啟用：配得上就交給主視窗開這一支；配不上原因寫在框下面，金鑰留著</summary>
    private void Activate(object sender, RoutedEventArgs e)
    {
        // 第一步：這一次啟用記進日誌，掛在這一支工具底下（輸入是工具名稱，不寫金鑰本身）
        var act = new Journal { ToolNo = Model.tool_no }.Start("啟用工具", "CatalogLogic.Activate", ("工具", Model.name));

        try
        {
            // 第二步：驗這一把，配得上就記下來（記成這個動作做的，日誌併成一筆）；配不上的原因記進日誌
            var done = service.LoadActivated(Model.tool_no, Model.code, Journal.StartOf(act));

            new[] { done.answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { done.answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

            // 第三步：結果寫在框下面
            DataContext = service.LoadActivation(Model.tool_no, Model.code, Model.copied, Model.stuck, done.answer);

            // 第四步：配得上就開它
            done.opens.ForEach(one => Activated?.Invoke(this, one));
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>回工具目錄</summary>
    private void Cancel(object sender, RoutedEventArgs e) =>
        Canceled?.Invoke(this, EventArgs.Empty);

    #endregion
}
