using System.Windows;
using HelixStudio.Contract;
using InSpecTool.Logic;

namespace InSpecTool.Core;

/// <summary>最近執行那張共用表格裡「每一個欄位」那幾欄，從 Model 綁進來：XAML 寫 core:FieldColumns.Source="{Binding columns}"</summary>
/// <remarks>共用表格的欄（Columns）不能直接綁，這一格把 Model 交來的欄位那幾欄換進表格：代碼 field 開頭的換成新的，接在量測程式（第 2 欄）後面；其他欄寫在 XAML 不動。</remarks>
public static class FieldColumns
{
    /// <summary>Model 的 columns：每一個欄位那一欄，照欄位順序</summary>
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.RegisterAttached("Source", typeof(List<InspecLogic.ColumnItem>), typeof(FieldColumns), new PropertyMetadata(null, (d, e) =>
        {
            var table = (Table)d;
            var columns = (List<InspecLogic.ColumnItem>?)e.NewValue ?? [];

            // 欄位那幾欄換成這一份：同樣的就不動，表格不重排
            var now = table.Columns.Where(one => one.Key.StartsWith("field", StringComparison.Ordinal)).ToList();
            if (now.Select(one => (one.Key, one.Header, one.Path)).SequenceEqual(columns.Select(one => (one.key, one.header, one.path)))) return;

            now.ForEach(one => table.Columns.Remove(one));
            columns.Select((one, at) => (one, at)).ToList().ForEach(each => table.Columns.Insert(2 + each.at, new TableColumn
            {
                Key = each.one.key,
                Header = each.one.header,
                Path = each.one.path,
                Width = (double)table.FindResource("FieldWidth"),
            }));
        }));

    public static List<InspecLogic.ColumnItem>? GetSource(DependencyObject target) =>
        (List<InspecLogic.ColumnItem>?)target.GetValue(SourceProperty);

    public static void SetSource(DependencyObject target, List<InspecLogic.ColumnItem>? value) =>
        target.SetValue(SourceProperty, value);
}
