using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ProcessMonitor;

/// <summary>true 時收起來、false 時顯示（例：沒勾 CPU、磁碟時才寫「不調整」；專注中時「專注它」換成「取消專注」）</summary>
public class Hidden : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
