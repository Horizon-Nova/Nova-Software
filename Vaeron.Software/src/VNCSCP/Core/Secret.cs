using System.Windows;
using System.Windows.Controls;

namespace VNCSCP.Core;

/// <summary>讓密碼框也能用 Binding 綁到 Model：WPF 為了安全不讓 PasswordBox.Password 綁定，這裡多一個綁得到的值，兩邊互相跟著</summary>
/// <remarks>XAML 寫 <c>core:Secret.Value="{Binding add.password, Mode=TwoWay}"</c>：Model 換了值，密碼框跟著換；在密碼框打字，Model 跟著換。</remarks>
public static class Secret
{
    /// <summary>密碼框綁的值</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached(
        "Value", typeof(string), typeof(Secret),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, Changed));

    /// <summary>讀密碼框綁的值</summary>
    /// <param name="box">密碼框</param>
    public static string GetValue(DependencyObject box) =>
        (string)box.GetValue(ValueProperty);

    /// <summary>寫密碼框綁的值</summary>
    /// <param name="box">密碼框</param>
    /// <param name="value">新的值</param>
    public static void SetValue(DependencyObject box, string value) =>
        box.SetValue(ValueProperty, value);

    /// <summary>Model 那一邊換了值：密碼框換成它；第一次綁上時開始聽密碼框的打字</summary>
    /// <param name="sender">密碼框</param>
    /// <param name="e">新的值</param>
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var box = (PasswordBox)sender;
        var value = $"{e.NewValue}";

        box.PasswordChanged -= Typed;
        if (box.Password != value)
        {
            box.Password = value;
        }

        box.PasswordChanged += Typed;
    }

    /// <summary>在密碼框打字：綁的值跟著換，Model 由 Binding 寫回</summary>
    /// <param name="sender">密碼框</param>
    /// <param name="e">打了字</param>
    private static void Typed(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;

        SetValue(box, box.Password);
    }
}
