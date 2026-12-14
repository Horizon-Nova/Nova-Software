using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace ProcessMonitor;

/// <summary>按住 1 秒才算數的按鈕（結束）：按著時紅色由左往右填，放開沒滿就退回；滿了發出 Held</summary>
/// <remarks>軟體監控畫面上的控制項。滑鼠左鍵、空白鍵或 Enter 按住都算；移出按鈕等於放開。填色是 WPF 的動畫，不用計時器。</remarks>
public class HoldButton : Button
{
    /// <summary>填到哪裡：0 到 1</summary>
    public static readonly DependencyProperty ProgressProperty =
        DependencyProperty.Register(nameof(Progress), typeof(double), typeof(HoldButton), new PropertyMetadata(0.0));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>按滿 1 秒</summary>
    public event RoutedEventHandler? Held;

    /// <summary>正按著</summary>
    private bool holding;

    /// <summary>按下去開始填：1 秒填滿</summary>
    private void Begin()
    {
        holding = true;
        var fill = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1));
        fill.Completed += (_, _) =>
        {
            // 按滿了：放開按鈕（不用等手放開），交出去
            if (!holding)
            {
                return;
            }

            holding = false;
            BeginAnimation(ProgressProperty, null);
            Progress = 0;
            ReleaseMouseCapture();
            Held?.Invoke(this, new RoutedEventArgs());
        };
        BeginAnimation(ProgressProperty, fill);
    }

    /// <summary>放開：沒滿就在 150ms 退回</summary>
    private void End()
    {
        if (!holding)
        {
            return;
        }

        holding = false;
        BeginAnimation(ProgressProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        Begin();
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        End();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        End();
    }

    /// <summary>空白鍵、Enter 按住也算（重複觸發的不重算）</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter))
        {
            base.OnKeyDown(e);
            return;
        }

        e.Handled = true;
        if (!e.IsRepeat)
        {
            Begin();
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter))
        {
            base.OnKeyUp(e);
            return;
        }

        e.Handled = true;
        End();
    }
}
