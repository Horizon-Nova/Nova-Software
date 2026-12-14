using System.Globalization;
using System.Windows.Data;

namespace ProcessMonitor;

/// <summary>反過來：按不了（off）→ IsEnabled false；搜不到（none）→ 複製按不了</summary>
public class Not : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}
