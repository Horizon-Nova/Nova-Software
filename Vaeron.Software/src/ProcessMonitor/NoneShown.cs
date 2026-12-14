using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ProcessMonitor;

/// <summary>一個也沒有時才顯示（例：沒有開機自動執行時那一列寫「—」）</summary>
public class NoneShown : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is 0 or null ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
