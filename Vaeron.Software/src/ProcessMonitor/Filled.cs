using System.Globalization;
using System.Windows.Data;

namespace ProcessMonitor;

/// <summary>框裡有字：清除搜尋才按得了</summary>
public class Filled : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
