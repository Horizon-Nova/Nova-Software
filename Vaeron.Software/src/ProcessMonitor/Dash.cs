using System.Globalization;
using System.Windows.Data;

namespace ProcessMonitor;

/// <summary>沒有值的格子寫「—」</summary>
public class Dash : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } text ? text : "—";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
