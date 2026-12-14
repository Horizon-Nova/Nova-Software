using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ProcessMonitor;

/// <summary>框裡沒有字：才顯示提示字</summary>
public class BlankShown : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
