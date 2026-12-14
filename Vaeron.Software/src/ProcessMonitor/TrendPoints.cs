using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ProcessMonitor;

/// <summary>近 10 分鐘的值畫成折線的點：線頂端代表的值頂到上緣（CPU 固定 100，其他是最高的那一點），寬照放它的那一格</summary>
/// <remarks>畫面用的換算：值與寬交進來，回 WPF 的點；Logic 只給數字。</remarks>
public class TrendPoints : IMultiValueConverter
{
    /// <summary>值（IReadOnlyList&lt;double&gt;）、寬、高、線頂端代表的值（0 是照最高的）→ 點；高的上下各留 1</summary>
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var list = values.ElementAtOrDefault(0) as IReadOnlyList<double> ?? [];
        var width = values.ElementAtOrDefault(1) is double w && w > 0 ? w : 1;
        var height = values.ElementAtOrDefault(2) is double h && h > 0 ? h : 24;
        var max = values.ElementAtOrDefault(3) is double top && top > 0 ? top : Math.Max(list.DefaultIfEmpty(0).Max(), 1e-9);
        var step = list.Count > 1 ? width / (list.Count - 1) : 0;
        var points = new PointCollection(list.Select((v, i) => new Point(i * step, height - 1 - (Math.Min(v, max) / max * (height - 2)))));
        points.Freeze();
        return points;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
