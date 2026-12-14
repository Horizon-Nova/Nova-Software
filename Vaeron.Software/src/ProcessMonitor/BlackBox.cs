using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;

namespace ProcessMonitor;

/// <summary>黑盒子的黑色視窗：照 Windows 原文一筆一行，換行時第二行起往內縮；用滑鼠拖過幾行（或 Shift、Ctrl 點）選起來，Ctrl+C 複製；在最下面時跟著新的往下，往上捲在看時不動</summary>
/// <remarks>軟體監控畫面上的控制項：只照綁進來的 <see cref="Lines"/> 攤開，不決定寫什麼。
/// 只建看得到的那幾行（捲到哪裡建到哪裡）：整份兩千行一起排版的話，一秒進來好幾筆時每一筆都要重排整份，CPU 吃到兩三成（2026-11-16 VM 量過）。
/// 後面多了幾行（前面可能少了最舊的幾行）只補上差的那幾行。</remarks>
public class BlackBox : ListBox
{
    /// <summary>要攤的字：一筆一行</summary>
    public static readonly DependencyProperty LinesProperty =
        DependencyProperty.Register(nameof(Lines), typeof(string), typeof(BlackBox), new PropertyMetadata(string.Empty, (d, e) => ((BlackBox)d).Shown($"{e.NewValue}")));

    public string Lines
    {
        get => (string)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    /// <summary>現在攤著的每一行（一行一個，同樣的字也分得出是哪一行）</summary>
    private readonly ObservableCollection<Row> rows = [];

    /// <summary>現在攤著的每一行的字：跟新的比，算出前面少了幾行、後面多了幾行</summary>
    private List<string> held = [];

    /// <summary>捲在最下面：新的字進來時跟著往下</summary>
    private bool bottom = true;

    /// <summary>唯讀、黑底；只建看得到的行；一行換行時第二行起往內縮 24；Ctrl+C 複製選起來的行；記下使用者是不是捲在最下面（字變多造成的捲動不算）</summary>
    public BlackBox()
    {
        ItemsSource = rows;
        SelectionMode = SelectionMode.Extended;
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);

        // 一行：左邊留 24，第一行往左拉回 24（第二行起就是往內縮）
        var line = new FrameworkElementFactory(typeof(TextBlock));
        line.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Text)));
        line.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        line.SetValue(TextBlock.PaddingProperty, new Thickness(24, 0, 0, 0));
        line.SetValue(Paragraph.TextIndentProperty, -24.0);
        ItemTemplate = new DataTemplate { VisualTree = line };

        // Ctrl+C：選起來的行照原本的順序，一行一筆
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            (_, _) => Clipboard.SetText(string.Join(Environment.NewLine, rows.Where(SelectedItems.Cast<Row>().ToHashSet().Contains).Select(one => one.Text))),
            (_, e) => e.CanExecute = SelectedItems.Count > 0));

        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            {
                bottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1;
            }
        }));
    }

    /// <summary>換上新的字：前面少了幾行、後面多了幾行的只補差的；不是同一份（換了搜尋、換了軟體）整份換掉並回到最下面</summary>
    private void Shown(string text)
    {
        var lines = text.Length == 0 ? [] : text.Split(Environment.NewLine).ToList();
        var dropped = Enumerable.Range(0, held.Count + 1)
            .Where(skip => held.Count - skip <= lines.Count && (held.Count == skip || (held[skip] == lines[0] && held[^1] == lines[held.Count - skip - 1])))
            .DefaultIfEmpty(-1)
            .First();

        // 不是同一份：整份換掉
        if (dropped < 0 || held.Count == 0 || dropped == held.Count)
        {
            rows.Clear();
            bottom = true;
            dropped = 0;
            held = [];
        }

        // 前面少了的拿掉，後面多了的補上
        for (var i = 0; i < dropped; i++)
        {
            rows.RemoveAt(0);
        }

        foreach (var one in lines.Skip(held.Count - dropped))
        {
            rows.Add(new Row { Text = one });
        }

        held = lines;

        if (bottom && GetTemplateChild("Scroller") is ScrollViewer scroller)
        {
            scroller.ScrollToEnd();
        }
    }

    #region 模型

    /// <summary>黑色視窗裡的一行</summary>
    public sealed class Row
    {
        /// <summary>這一行的字</summary>
        public string Text { get; init; } = string.Empty;
    }

    #endregion
}
