using System.Globalization;
using System.Windows.Data;

namespace VNCSCP.Core;

/// <summary>XAML 用：true 換成 false、false 換成 true（例：off 綁到 IsEnabled）</summary>
public class Not : IValueConverter
{
    /// <summary>反過來</summary>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not true;

    /// <summary>反過來</summary>
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not true;
}
