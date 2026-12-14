using System.Windows;
using ProcessMonitor.Logic;

namespace ProcessMonitor;

/// <summary>HelixStudio 不在最前面時，桌面右下角的提醒：沒有回應的那一個，可以打開監控台、專注它、取消專注、按住 1 秒結束</summary>
/// <remarks>不搶焦點（ShowActivated=False）、一直在最上面；要不要跳是 Logic 算的（不是使用者正在看的、不是請勿打擾、沒按過叉叉），監控台每次攤完交進來。
/// 已經跳著就只換數字，不再叫一次；在這裡結束之後留著「已結束」，按叉叉或打開監控台才收。</remarks>
public partial class Alert : Window
{
    /// <summary>在這裡結束了：留著「已結束」那一張</summary>
    public static readonly DependencyProperty EndedProperty =
        DependencyProperty.Register(nameof(Ended), typeof(bool), typeof(Alert), new PropertyMetadata(false));

    public bool Ended
    {
        get => (bool)GetValue(EndedProperty);
        set => SetValue(EndedProperty, value);
    }

    private readonly Action open;

    private readonly Func<string, Task<MonitorLogic.Answer>> end;

    private readonly Func<string, Task> focus;

    private readonly Func<string, Task> unfocus;

    private readonly Action<string> dismiss;

    /// <summary>備好按鈕要做的事；貼在工作區右下角（離工作列 12）</summary>
    /// <param name="open">打開監控台</param>
    /// <param name="end">按住 1 秒結束那一個</param>
    /// <param name="focus">專注那一個</param>
    /// <param name="unfocus">取消專注</param>
    /// <param name="dismiss">按叉叉：它這一次沒有回應期間不再跳</param>
    internal Alert(Action open, Func<string, Task<MonitorLogic.Answer>> end, Func<string, Task> focus, Func<string, Task> unfocus, Action<string> dismiss)
    {
        InitializeComponent();
        this.open = open;
        this.end = end;
        this.focus = focus;
        this.unfocus = unfocus;
        this.dismiss = dismiss;

        // 外面留了 24 給陰影
        SizeChanged += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Right - ActualWidth + 24 - 12;
            Top = SystemParameters.WorkArea.Bottom - ActualHeight + 24 - 12;
        };
    }

    /// <summary>換上這一次要跳的那一個；沒有就收起來（在這裡結束了的留著「已結束」）</summary>
    /// <param name="hang">要跳的那一個；不跳是 null</param>
    internal void Update(MonitorLogic.HangView? hang)
    {
        if (Ended)
        {
            return;
        }

        if (hang is null)
        {
            Hide();
            return;
        }

        DataContext = hang;
        if (!IsVisible)
        {
            Show();
        }
    }

    /// <summary>打開監控台：收起來、主視窗叫到前面開軟體監控</summary>
    private void Opened(object sender, RoutedEventArgs e)
    {
        Ended = false;
        Hide();
        open();
    }

    /// <summary>專注它</summary>
    private async void Focused(object sender, RoutedEventArgs e) =>
        await focus(((MonitorLogic.HangView)DataContext).key);

    /// <summary>取消它的專注，別的專注照舊</summary>
    private async void Unfocused(object sender, RoutedEventArgs e) =>
        await unfocus(((MonitorLogic.HangView)DataContext).key);

    /// <summary>按住 1 秒結束：結束了就留著「已結束」那一張；做不到的原因在監控台上方</summary>
    private async void EndHeld(object sender, RoutedEventArgs e)
    {
        var answer = await end(((MonitorLogic.HangView)DataContext).key);
        Ended = answer.kind == "success";
    }

    /// <summary>叉叉：它這一次沒有回應期間不再跳</summary>
    private void Dismissed(object sender, RoutedEventArgs e)
    {
        dismiss(((MonitorLogic.HangView)DataContext).key);
        Ended = false;
        Hide();
    }
}
