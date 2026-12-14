using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Glyph = System.Windows.Shapes.Path;
using TextElement = System.Windows.Documents.TextElement;
using Typography = System.Windows.Documents.Typography;

namespace HelixStudio.Contract;

/// <summary>共用表格：平台與每一支工具的每一張表都用這一個</summary>
/// <remarks>
/// 像 Excel：按表頭排序（再按一次反過來）、拖表頭換順序、拖表頭右邊的分隔線調寬、點兩下分隔線依內容調寬。
/// 右上角的欄位鈕打開欄位面板：每一欄都能隱藏、拖換順序、凍結（凍結的排到最前面，左右捲時留在左邊）；凍結標題列可以關掉；全部欄寬可以自動調整或平均分配。
/// 欄太多就左右捲，不擠。畫面只交欄（<see cref="Columns"/>）與列（<see cref="ItemsSource"/>，Logic 給的模型）。
/// 使用者調過的版面整份寫成 <see cref="Layout"/>（一段 JSON），每調一次發出 <see cref="LayoutChanged"/>，由工具自己存進資料庫、下次交回來；表格自己不碰資料庫也不碰檔案。
/// 一列固定高，只建看得到的那幾列，幾萬列也捲得動。
/// </remarks>
public partial class Table : UserControl
{
    /// <summary>左邊留白</summary>
    private const double Pad = 12;

    /// <summary>欄與欄之間</summary>
    private const double Gap = 8;

    /// <summary>右邊留給欄位鈕</summary>
    private const double Tail = 40;

    #region 畫面交進來的

    /// <summary>每一欄；畫面在 XAML 裡一欄寫一個 <see cref="TableColumn"/></summary>
    public ObservableCollection<TableColumn> Columns { get; } = [];

    /// <summary>每一列：Logic 給的模型；換了整份、或清單自己增減（ObservableCollection）、或某一列的值變了（INotifyPropertyChanged）都重畫</summary>
    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(Table), new PropertyMetadata(null, (d, e) => ((Table)d).Hooked(e.OldValue, e.NewValue)));

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>選到的那一列；點一列、上下鍵會換</summary>
    public static readonly DependencyProperty SelectedItemProperty =
        DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(Table),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((Table)d).Queue()));

    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    /// <summary>使用者調過的版面（欄的順序、寬度、隱藏、凍結、凍結標題列、照哪一欄排）；工具把上次存的交回來，使用者一調就換成新的</summary>
    public static readonly DependencyProperty LayoutProperty =
        DependencyProperty.Register(nameof(Layout), typeof(string), typeof(Table),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((Table)d).Restore()));

    public string Layout
    {
        get => (string)GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    /// <summary>預設照哪一欄排（欄的代碼）；使用者按過表頭就照按的，那一欄藏起來了回到這裡；沒寫就照交進來的順序</summary>
    public static readonly DependencyProperty SortProperty =
        DependencyProperty.Register(nameof(Sort), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Queue()));

    public string Sort
    {
        get => (string)GetValue(SortProperty);
        set => SetValue(SortProperty, value);
    }

    /// <summary>預設的排序是大到小</summary>
    public static readonly DependencyProperty DescendingProperty =
        DependencyProperty.Register(nameof(Descending), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Queue()));

    public bool Descending
    {
        get => (bool)GetValue(DescendingProperty);
        set => SetValue(DescendingProperty, value);
    }

    /// <summary>表格自己照表頭排列；false 時只換表頭的箭頭、發出 <see cref="Sorted"/>，列的先後照交進來的（工具自己排好再交）</summary>
    public static readonly DependencyProperty SortRowsProperty =
        DependencyProperty.Register(nameof(SortRows), typeof(bool), typeof(Table), new PropertyMetadata(true, (d, _) => ((Table)d).Queue()));

    public bool SortRows
    {
        get => (bool)GetValue(SortRowsProperty);
        set => SetValue(SortRowsProperty, value);
    }

    /// <summary>沒有列時那一行寫什麼；空的就不寫</summary>
    public static readonly DependencyProperty EmptyProperty =
        DependencyProperty.Register(nameof(Empty), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Queue()));

    public string Empty
    {
        get => (string)GetValue(EmptyProperty);
        set => SetValue(EmptyProperty, value);
    }

    /// <summary>點一列會選它；false 的表（例：紀錄）點了不選、不上色</summary>
    public static readonly DependencyProperty SelectableProperty =
        DependencyProperty.Register(nameof(Selectable), typeof(bool), typeof(Table), new PropertyMetadata(true, (d, _) => ((Table)d).Queue()));

    public bool Selectable
    {
        get => (bool)GetValue(SelectableProperty);
        set => SetValue(SelectableProperty, value);
    }

    /// <summary>認得出是哪一列的屬性（例：Id）：工具整份換上新的列時，照它把選到的那一列對回來</summary>
    public static readonly DependencyProperty KeyPathProperty =
        DependencyProperty.Register(nameof(KeyPath), typeof(string), typeof(Table), new PropertyMetadata(string.Empty));

    public string KeyPath
    {
        get => (string)GetValue(KeyPathProperty);
        set => SetValue(KeyPathProperty, value);
    }

    /// <summary>最前面放勾選框：勾了沒有是資料列的哪一個 bool 屬性；表頭的框全選或全不選；有勾選框的表點一列等於勾它，勾了的列上色</summary>
    public static readonly DependencyProperty CheckPathProperty =
        DependencyProperty.Register(nameof(CheckPath), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Queue()));

    public string CheckPath
    {
        get => (string)GetValue(CheckPathProperty);
        set => SetValue(CheckPathProperty, value);
    }

    /// <summary>勾選框暫時不能按（例：傳送中）</summary>
    public static readonly DependencyProperty CheckOffProperty =
        DependencyProperty.Register(nameof(CheckOff), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Queue()));

    public bool CheckOff
    {
        get => (bool)GetValue(CheckOffProperty);
        set => SetValue(CheckOffProperty, value);
    }

    /// <summary>釘選：資料列的哪一個 bool 屬性；true 的列不論怎麼排都在最上面</summary>
    public static readonly DependencyProperty PinPathProperty =
        DependencyProperty.Register(nameof(PinPath), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Queue()));

    public string PinPath
    {
        get => (string)GetValue(PinPathProperty);
        set => SetValue(PinPathProperty, value);
    }

    /// <summary>可以打字的格子的值被擋下（<see cref="TableColumn.BadPath"/>）：格子框線轉紅</summary>
    public static readonly DependencyProperty BadProperty =
        DependencyProperty.RegisterAttached("Bad", typeof(bool), typeof(Table), new PropertyMetadata(false));

    /// <summary>那一格的值被擋下了沒</summary>
    public static bool GetBad(DependencyObject cell) => (bool)cell.GetValue(BadProperty);

    /// <summary>標那一格的值被擋下了沒</summary>
    public static void SetBad(DependencyObject cell, bool value) => cell.SetValue(BadProperty, value);

    /// <summary>有勾選框的表點一列是選它（發出 <see cref="Picked"/>、那一列標出來），勾選只靠勾選框；點進那一列可以打字的格子也是選它。沒寫是點一列等於勾它</summary>
    public static readonly DependencyProperty RowPicksProperty =
        DependencyProperty.Register(nameof(RowPicks), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Queue()));

    public bool RowPicks
    {
        get => (bool)GetValue(RowPicksProperty);
        set => SetValue(RowPicksProperty, value);
    }

    /// <summary>點得到的東西有回饋（<see cref="Feedback"/>）：列、表頭、勾選框、連結滑鼠移上去疊一層，按下再深一點；列只疊色，其他的按下同時縮一點。沒寫是原本的樣子</summary>
    public static readonly DependencyProperty RespondsProperty =
        DependencyProperty.Register(nameof(Responds), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Queue()));

    public bool Responds
    {
        get => (bool)GetValue(RespondsProperty);
        set => SetValue(RespondsProperty, value);
    }

    /// <summary>正在哪一欄的格子裡打字（那一欄的代碼）；沒在打是空字串。畫面照它在表格外面寫那一欄要填什麼</summary>
    public static readonly DependencyProperty EditingKeyProperty =
        DependencyProperty.Register(nameof(EditingKey), typeof(string), typeof(Table), new PropertyMetadata(string.Empty));

    public string EditingKey
    {
        get => (string)GetValue(EditingKeyProperty);
        private set => SetValue(EditingKeyProperty, value);
    }

    /// <summary>秘密的格子裡還沒有字：寫範例</summary>
    public static readonly DependencyProperty BlankProperty =
        DependencyProperty.RegisterAttached("Blank", typeof(bool), typeof(Table), new PropertyMetadata(false));

    public static bool GetBlank(DependencyObject cell) => (bool)cell.GetValue(BlankProperty);

    public static void SetBlank(DependencyObject cell, bool value) => cell.SetValue(BlankProperty, value);

    /// <summary>游標在某一格可以打字的格子裡（畫面照它寫那一欄要填什麼）</summary>
    public static readonly DependencyProperty EditingProperty =
        DependencyProperty.Register(nameof(Editing), typeof(bool), typeof(Table), new PropertyMetadata(false));

    public bool Editing
    {
        get => (bool)GetValue(EditingProperty);
        private set => SetValue(EditingProperty, value);
    }

    #endregion

    #region 畫面交進來的：工具列

    /// <summary>表格上面的工具列：一排固定是搜尋、日期、筆數與「工具 ▾」；每張表只交開或關（<see cref="Searchable"/>、<see cref="Dated"/>、<see cref="Counted"/>、<see cref="Exportable"/>、<see cref="Actions"/>）。沒有工具列的表欄位鈕在表頭最右邊</summary>
    public static readonly DependencyProperty ToolbarProperty =
        DependencyProperty.Register(nameof(Toolbar), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Barred()));

    public bool Toolbar
    {
        get => (bool)GetValue(ToolbarProperty);
        set => SetValue(ToolbarProperty, value);
    }

    /// <summary>工具列有搜尋框：佔滿剩下的寬（最窄 120）；打字發出 <see cref="Filtered"/></summary>
    public static readonly DependencyProperty SearchableProperty =
        DependencyProperty.Register(nameof(Searchable), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Barred()));

    public bool Searchable
    {
        get => (bool)GetValue(SearchableProperty);
        set => SetValue(SearchableProperty, value);
    }

    /// <summary>搜尋框現在的字：畫面照 Model 交進來，使用者打的字由 <see cref="Filtered"/> 交出去</summary>
    public static readonly DependencyProperty QueryProperty =
        DependencyProperty.Register(nameof(Query), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Barred()));

    public string Query
    {
        get => (string)GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    /// <summary>搜尋框空著時寫的字（例：搜尋訊息、事件、工具、方法、帳號）</summary>
    public static readonly DependencyProperty QueryHintProperty =
        DependencyProperty.Register(nameof(QueryHint), typeof(string), typeof(Table), new PropertyMetadata("搜尋", (d, _) => ((Table)d).Barred()));

    public string QueryHint
    {
        get => (string)GetValue(QueryHintProperty);
        set => SetValue(QueryHintProperty, value);
    }

    /// <summary>搜尋框給螢幕報讀的名字（例：搜尋日誌）；沒寫就用 <see cref="QueryHint"/></summary>
    public static readonly DependencyProperty QueryLabelProperty =
        DependencyProperty.Register(nameof(QueryLabel), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Barred()));

    public string QueryLabel
    {
        get => (string)GetValue(QueryLabelProperty);
        set => SetValue(QueryLabelProperty, value);
    }

    /// <summary>工具列有日期範圍（開始、結束兩格）；改了發出 <see cref="Filtered"/>。有日期的表工具列底下一直留一行寫日期看不懂、範圍裡封存檔不在的月份</summary>
    public static readonly DependencyProperty DatedProperty =
        DependencyProperty.Register(nameof(Dated), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Barred()));

    public bool Dated
    {
        get => (bool)GetValue(DatedProperty);
        set => SetValue(DatedProperty, value);
    }

    /// <summary>開始日期框現在的字（原樣，看不懂的也照樣帶回來）</summary>
    public static readonly DependencyProperty FromProperty =
        DependencyProperty.Register(nameof(From), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Barred()));

    public string From
    {
        get => (string)GetValue(FromProperty);
        set => SetValue(FromProperty, value);
    }

    /// <summary>結束日期框現在的字</summary>
    public static readonly DependencyProperty ToProperty =
        DependencyProperty.Register(nameof(To), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Barred()));

    public string To
    {
        get => (string)GetValue(ToProperty);
        set => SetValue(ToProperty, value);
    }

    /// <summary>日期範圍涵蓋到的封存：範圍裡讀不到檔的月份寫在工具列底下（灰字）；資料夾讀不到時表格最上面畫一條、有「重試」與「關閉」；選日期裡封存檔不在的月份不能點</summary>
    public static readonly DependencyProperty ArchiveProperty =
        DependencyProperty.Register(nameof(Archive), typeof(ArchiveRead), typeof(Table), new PropertyMetadata(null, (d, e) => ((Table)d).Archived(e.OldValue as ArchiveRead, e.NewValue as ArchiveRead)));

    public ArchiveRead? Archive
    {
        get => (ArchiveRead?)GetValue(ArchiveProperty);
        set => SetValue(ArchiveProperty, value);
    }

    /// <summary>工具列有「N 筆」：表格上現在列著幾筆</summary>
    public static readonly DependencyProperty CountedProperty =
        DependencyProperty.Register(nameof(Counted), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Barred()));

    public bool Counted
    {
        get => (bool)GetValue(CountedProperty);
        set => SetValue(CountedProperty, value);
    }

    /// <summary>「N 筆」的 N 由資料庫數好交進來（例：vw_event_log 篩過幾筆）；沒交（-1）就數表格上現在列著幾筆</summary>
    public static readonly DependencyProperty TotalProperty =
        DependencyProperty.Register(nameof(Total), typeof(int), typeof(Table), new PropertyMetadata(-1, (d, _) => ((Table)d).Tally()));

    public int Total
    {
        get => (int)GetValue(TotalProperty);
        set => SetValue(TotalProperty, value);
    }

    /// <summary>「工具」選單有「匯出」：照畫面上列著的那幾筆匯出（一筆都沒有時按不下），按下去發出 <see cref="Exporting"/>；匯出的結果寫在工具列底下那一行</summary>
    public static readonly DependencyProperty ExportableProperty =
        DependencyProperty.Register(nameof(Exportable), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Barred()));

    public bool Exportable
    {
        get => (bool)GetValue(ExportableProperty);
        set => SetValue(ExportableProperty, value);
    }

    /// <summary>匯出完的那一句（例：已匯出 12 筆：HelixStudio 日誌 2026-10-15.csv），寫在工具列底下；沒匯出過是空字串</summary>
    public static readonly DependencyProperty ExportNoteProperty =
        DependencyProperty.Register(nameof(ExportNote), typeof(string), typeof(Table), new PropertyMetadata(string.Empty, (d, _) => ((Table)d).Barred()));

    public string ExportNote
    {
        get => (string)GetValue(ExportNoteProperty);
        set => SetValue(ExportNoteProperty, value);
    }

    /// <summary>匯出沒做成：那一句寫紅字（做成了寫綠字）</summary>
    public static readonly DependencyProperty ExportFailedProperty =
        DependencyProperty.Register(nameof(ExportFailed), typeof(bool), typeof(Table), new PropertyMetadata(false, (d, _) => ((Table)d).Barred()));

    public bool ExportFailed
    {
        get => (bool)GetValue(ExportFailedProperty);
        set => SetValue(ExportFailedProperty, value);
    }

    /// <summary>「工具」選單分隔線底下的那幾項：這張表自己的動作；畫面在 XAML 的 Table.Actions 裡一項寫一個，按下去發出 <see cref="Acted"/></summary>
    public ObservableCollection<TableAction> Actions { get; } = [];

    /// <summary>打字搜尋、改日期：<see cref="Act.Text"/> 搜尋框的字、<see cref="Act.From"/>、<see cref="Act.To"/> 兩格日期現在的字（原樣）</summary>
    public event EventHandler<Act>? Filtered;

    /// <summary>交回來的版面看不懂（不是這張表寫的 JSON）：版面回到預設，原文交給有掛上的那一頁記進日誌</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>按了「工具 › 匯出」：<see cref="Act.Rows"/> 是畫面上列著的每一列，照畫面上的先後</summary>
    public event EventHandler<Act>? Exporting;

    /// <summary>按了「工具」選單裡這張表自己的一項：<see cref="Act.Key"/> 是那一項的 <see cref="TableAction.Key"/></summary>
    public event EventHandler<Act>? Acted;

    /// <summary>封存資料夾讀不到那一條按了「重試」：畫面照現在的搜尋與日期再讀一次</summary>
    public event EventHandler<Act>? Retried;

    #endregion

    #region 表格發出的

    /// <summary>點了一列（或用上下鍵換到它）：<see cref="Act.Item"/> 是那一列</summary>
    public event EventHandler<Act>? Picked;

    /// <summary>點兩下一列、或選著一列按 Enter：<see cref="Act.Item"/> 是那一列</summary>
    public event EventHandler<Act>? Opened;

    /// <summary>按了表頭換排序：<see cref="Act.Key"/> 是那一欄，<see cref="Act.Descending"/> 是不是大到小</summary>
    public event EventHandler<Act>? Sorted;

    /// <summary>勾了或取消勾一列（<see cref="Act.Item"/>），或按了全選（Item 是 null）；值已經寫回 <see cref="CheckPath"/></summary>
    public event EventHandler<Act>? Checked;

    /// <summary>在格子裡打完字（Enter 或離開）：<see cref="Act.Item"/> 那一列、<see cref="Act.Key"/> 那一欄、<see cref="Act.Text"/> 打的字；屬性寫得進去的已經寫回</summary>
    public event EventHandler<Act>? Edited;

    /// <summary>按了連結格：<see cref="Act.Item"/> 那一列、<see cref="Act.Key"/> 那一欄、<see cref="Act.Text"/> 格子上的字</summary>
    public event EventHandler<Act>? Linked;

    /// <summary>在格子裡按 Esc 還原（不寫回）：<see cref="Act.Item"/> 那一列、<see cref="Act.Key"/> 那一欄；工具照它把擋下的值換回存著的</summary>
    public event EventHandler<Act>? Reverted;

    /// <summary>使用者調了版面：<see cref="Act.Text"/> 是新的 <see cref="Layout"/>，交給工具存起來</summary>
    public event EventHandler<Act>? LayoutChanged;

    /// <summary>現在顯示的每一欄，照畫面上的順序（凍結的在最前面，藏起來的不在裡面）：工具照它匯出畫面上的那張表</summary>
    public List<TableColumn> ShownColumns() =>
        Lay().Shown;

    #endregion

    #region 使用者調過的版面

    /// <summary>欄的順序：調過的照調過的，新增的欄接在後面</summary>
    private List<string> order = [];

    /// <summary>使用者勾過的顯示或隱藏；沒勾過的照欄的 Hide</summary>
    private Dictionary<string, bool> shownBy = new();

    /// <summary>凍結的欄</summary>
    private List<string> frozen = [];

    /// <summary>凍結標題列：上下捲時表頭留在上面；預設開著</summary>
    private bool headFrozen = true;

    /// <summary>使用者拉過、調過的寬</summary>
    private Dictionary<string, double> widths = new();

    /// <summary>使用者按過的表頭；沒按過是 null</summary>
    private string? sortKey;

    private bool sortDesc;

    #endregion

    #region 畫出來的樣子（每畫一次重算）

    /// <summary>照順序排好的每一欄（含隱藏的）</summary>
    private List<TableColumn> cols = [];

    /// <summary>顯示的欄：凍結的在最前面</summary>
    private List<TableColumn> shown = [];

    /// <summary>凍結而且顯示的欄</summary>
    private HashSet<string> stuck = [];

    /// <summary>每一欄從哪裡開始、多寬（表格裡的座標）</summary>
    private readonly Dictionary<string, (double X, double W)> spots = new();

    /// <summary>排好的列</summary>
    private List<object> rows = [];

    /// <summary>現在照哪一欄排、是不是大到小；沒有排是空字串</summary>
    private string onKey = string.Empty;

    private bool onDesc;

    /// <summary>一列多高（表頭一樣高）：字級 12 時 32，字放大時跟著放大</summary>
    private double unit = 32;

    /// <summary>整張表多寬</summary>
    private double sheetW;

    /// <summary>左右捲時留在左邊的那一塊到哪裡（勾選框與凍結的欄）；沒有是 0</summary>
    private double reach;

    /// <summary>左右捲時留在左邊的那一塊跟著捲多少</summary>
    private readonly TranslateTransform stick = new();

    /// <summary>表頭</summary>
    private Grid? head;

    /// <summary>沒有列時那一行</summary>
    private Border? blank;

    /// <summary>看得到的列：第幾列 → 畫在哪一個</summary>
    private readonly Dictionary<int, RowView> live = new();

    /// <summary>捲走的列：留著給下一列用</summary>
    private readonly Stack<RowView> spare = new();

    /// <summary>列是照哪一種欄的組合建的；組合換了就全部重建</summary>
    private string built = string.Empty;

    #endregion

    #region 正在做的事

    /// <summary>正在拖的表頭、滑到哪一欄、有沒有換過順序</summary>
    private string? headDrag;

    private string? headOver;

    private bool moved;

    /// <summary>正在拉寬的那一欄：從哪裡開始拉、原本多寬、最窄多寬；有沒有拉過</summary>
    private (string Key, double X, double W, double Min)? resize;

    private bool sized;

    /// <summary>欄位面板裡正在拖的那一欄、滑到哪一欄、有沒有換過；按下去的那一欄</summary>
    private string? panelDrag;

    private string? panelOver;

    private bool panelMoved;

    private string? panelPressed;

    /// <summary>有勾選框的表：框線在哪一列（上下鍵移它、空白鍵勾它；點一列也移到那裡）</summary>
    private object? cursor;

    /// <summary>框線是用鍵盤移過去的才畫；表格沒有鍵盤焦點了就不畫</summary>
    private bool kbd;

    /// <summary>版面是表格自己寫進 <see cref="Layout"/> 的：不再讀回來</summary>
    private bool writing;

    /// <summary>已經排了一次重畫</summary>
    private bool queued;

    /// <summary>現在聽著的清單與每一列</summary>
    private INotifyCollectionChanged? hooked;

    private List<INotifyPropertyChanged> watched = [];

    /// <summary>工具列的框是程式自己填的（照 Model 換字）：不當成使用者打字</summary>
    private bool syncing;

    /// <summary>封存資料夾讀不到那一條使用者關掉了；換成另一句時再出現</summary>
    private bool downDropped;

    /// <summary>選日期開著的是哪一格（from／to）、翻到哪一個月（那個月的第一天）</summary>
    private string pickKey = "from";

    private DateTime pickMonth = DateTime.Today;

    /// <summary>欄位面板是從「工具 › 欄位…」打開的：貼在工具鈕底下</summary>
    private bool fromMenu;

    #endregion

    /// <summary>建表格：平台沒有的顏色、字型才補上預設；欄位鈕、面板的圖示</summary>
    public Table()
    {
        InitializeComponent();

        // 平台沒有的才補（工具單獨開、或在設計工具裡預覽）；平台有的一律用平台的，高對比、字級放大跟著換
        new (string Key, object Value)[]
            {
                ("ContentBack", Paint("#fafafa")), ("Surface", Paint("#ffffff")), ("TextPrimary", Paint("#1b1b1b")),
                ("TextMuted", Paint("#5c5c5c")), ("TextFaint", Paint("#767676")), ("HairLine", Paint("#14000000")),
                ("Divider", Paint("#1a000000")), ("HoverBack", Paint("#0f000000")), ("PressBack", Paint("#1a000000")),
                ("Accent", Paint("#0f6cbd")), ("OnAccent", Paint("#ffffff")), ("Brand100", Paint("#e4f8ff")), ("Brand700", Paint("#004086")),
                ("TextSecondary", Paint("#3b3b3b")), ("Danger", Paint("#a4262c")), ("DangerBack", Paint("#fdf3f2")), ("Success", Paint("#107c10")),
                ("UiFont", new FontFamily("Microsoft JhengHei UI")), ("MonoFont", new FontFamily("Cascadia Mono, Consolas")), ("Text", 12.0), ("ControlHeight", 24.0),
            }
            .Where(one => Application.Current?.TryFindResource(one.Key) is null)
            .ToList()
            .ForEach(one => Resources[one.Key] = one.Value);

        // 字型、字級、字色、底色取平台的；畫面自己寫了就照畫面的（例：白底的表寫 Background="{DynamicResource Surface}"）
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(FontSizeProperty, "Text");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        SetResourceReference(BackgroundProperty, "ContentBack");

        // 欄位鈕與表頭同底色；面板的字跟表格一樣
        Toggle.SetBinding(BackgroundProperty, new Binding(nameof(Background)) { Source = this });
        Toggle.Content = Icon(16, Columns3);
        Plate.SetBinding(TextElement.FontFamilyProperty, new Binding(nameof(FontFamily)) { Source = this });
        Plate.SetBinding(TextElement.FontSizeProperty, new Binding(nameof(FontSize)) { Source = this });
        Plate.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");

        // 工具列、選單、選日期、封存那一條的圖示與底色；選單與選日期的字跟表格一樣
        Bar.SetBinding(Border.BackgroundProperty, new Binding(nameof(Background)) { Source = this });
        SearchIcon.Content = Tinted(Icon(12, SearchGlyph), "TextFaint");
        SearchClear.Content = Icon(12, CloseGlyph);
        FromPick.Content = Tinted(Icon(12, CalendarGlyph), "TextMuted");
        ToPick.Content = Tinted(Icon(12, CalendarGlyph), "TextMuted");
        ToolsChevron.Content = Tinted(Icon(12, ChevronDown), "TextMuted");
        DownIcon.Content = Tinted(Icon(16, TriangleGlyph), "Danger");
        DownClose.Content = Tinted(Icon(12, CloseGlyph), "TextPrimary");
        PickerPrev.Content = Tinted(Icon(12, ChevronLeft), "TextSecondary");
        PickerNext.Content = Tinted(Icon(12, ChevronRight), "TextSecondary");
        new[] { MenuPlate, PickerPlate }.ToList().ForEach(one =>
        {
            one.SetBinding(TextElement.FontFamilyProperty, new Binding(nameof(FontFamily)) { Source = this });
            one.SetBinding(TextElement.FontSizeProperty, new Binding(nameof(FontSize)) { Source = this });
            one.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");
        });

        // 欄增減就重畫；放上畫面時開始聽清單與每一列，拿下來時停（不讓清單拉著表格不放）
        Columns.CollectionChanged += (_, _) => Queue();
        Loaded += (_, _) =>
        {
            Hooked(null, ItemsSource);
            Barred();
            Order();
            Draw();
        };
        Unloaded += (_, _) =>
        {
            Hooked(ItemsSource, null);
            watched.ForEach(one => one.PropertyChanged -= ItemChanged);
            watched = [];
        };
    }

    #region 使用者的動作：表頭

    /// <summary>按下表頭：開始拖；放開時沒拖過就是按表頭排序</summary>
    /// <param name="column">按的那一欄</param>
    /// <param name="e">這一次按下</param>
    private void HeadPressed(TableColumn column, MouseButtonEventArgs e)
    {
        e.Handled = true;

        // 記下拖的是哪一欄；滑鼠移出表頭也收得到
        headDrag = column.Id;
        headOver = column.Id;
        moved = false;
        Root.CaptureMouse();
        Root.Cursor = Cursors.SizeAll;
        Draw();
    }

    /// <summary>按下表頭右邊的分隔線：開始拉寬；點兩下是這一欄依內容自動調整</summary>
    /// <param name="column">分隔線左邊的那一欄</param>
    /// <param name="e">這一次按下</param>
    private void SizePressed(TableColumn column, MouseButtonEventArgs e)
    {
        e.Handled = true;

        // 點兩下：這一欄調到剛好放得下表頭與每一列最長的字
        if (e.ClickCount == 2)
        {
            resize = null;
            sized = false;
            Root.ReleaseMouseCapture();
            widths[column.Id] = Widest(column);
            Draw();
            Commit();
            return;
        }

        // 從現在看到的寬開始拉；認得出是哪一列的那一欄最窄 80，其他 40
        var main = cols.FirstOrDefault(one => one.Main) ?? cols.FirstOrDefault();
        resize = (column.Id, e.GetPosition(Root).X, spots[column.Id].W, column == main ? 80 : 40);
        sized = false;
        Root.CaptureMouse();
        Root.Cursor = Cursors.SizeWE;
    }

    /// <summary>拖著滑鼠：拉寬時跟著變寬；拖表頭時滑到另一欄的表頭上，拖的那一欄換到那裡</summary>
    private void Dragged(object sender, MouseEventArgs e)
    {
        // 拉寬：照滑鼠移了多少
        if (resize is { } r)
        {
            var width = Math.Max(r.Min, Math.Round(r.W + e.GetPosition(Root).X - r.X));

            if (!widths.TryGetValue(r.Key, out var was) || was != width)
            {
                widths[r.Key] = width;
                sized = true;
                Draw();
            }

            return;
        }

        if (headDrag is null)
        {
            return;
        }

        // 滑鼠在哪一欄的表頭上：凍結的那幾欄跟著左右捲，先找它們
        var x = e.GetPosition(Sheet).X;
        var off = Scroller.HorizontalOffset;
        var over = shown.FirstOrDefault(one =>
        {
            var (left, w) = spots[one.Id];
            var at = stuck.Contains(one.Id) ? left + off : left;
            return x >= at && x < at + w + Gap;
        });

        // 剛滑進另一欄才換一次，換完拖的那一欄到了滑鼠底下也不會來回跳
        if (over is null || over.Id == headOver)
        {
            return;
        }

        headOver = over.Id;

        if (over.Id == headDrag)
        {
            return;
        }

        order = Moved(cols.Select(one => one.Id).ToList(), headDrag, over.Id);
        moved = true;
        Draw();
    }

    /// <summary>放開滑鼠：拉寬、拖表頭到此為止；按了表頭沒拖就換排序（再按一次反過來）</summary>
    private void Released(object sender, MouseButtonEventArgs e)
    {
        // 拉寬到此為止：拉過才存
        if (resize is not null)
        {
            resize = null;
            Root.ReleaseMouseCapture();
            Root.Cursor = null;

            if (sized)
            {
                sized = false;
                Commit();
            }

            return;
        }

        if (headDrag is null)
        {
            return;
        }

        // 拖表頭到此為止
        var key = headDrag;
        var over = headOver;
        headDrag = null;
        Root.ReleaseMouseCapture();
        Root.Cursor = null;

        if (moved)
        {
            moved = false;
            Draw();
            Commit();
            return;
        }

        // 按了表頭（放開時還在同一欄上）：換成照這一欄排；本來就照它排就反過來，不是的照這一欄第一次的方向
        var column = shown.FirstOrDefault(one => one.Id == key);

        if (column is null || column.NoSort || over != key)
        {
            Draw();
            return;
        }

        sortDesc = onKey == column.Id ? !onDesc : !column.Ascending;
        sortKey = column.Id;
        Order();
        Draw();
        Commit();
        Sorted?.Invoke(this, new Act { Key = column.Id, Descending = sortDesc });
    }

    /// <summary>滑鼠被別人拿走（例：切到別的視窗）：拉寬、拖表頭到此為止，調過的照樣存</summary>
    private void Lost(object sender, MouseEventArgs e)
    {
        if (resize is null && headDrag is null)
        {
            return;
        }

        var changed = sized || moved;
        resize = null;
        headDrag = null;
        sized = false;
        moved = false;
        Root.Cursor = null;
        Draw();

        if (changed)
        {
            Commit();
        }
    }

    /// <summary>凍結或取消凍結一欄：凍結的排到最前面，左右捲時留在左邊（表頭上凍結的欄前面那一顆是取消凍結）</summary>
    /// <param name="column">那一欄</param>
    private void Freeze(TableColumn column)
    {
        frozen = frozen.Contains(column.Id) ? frozen.Where(one => one != column.Id).ToList() : frozen.Append(column.Id).ToList();
        Draw();
        Commit();
    }

    /// <summary>按表頭的勾選框：全部勾了就全部取消，否則全部勾</summary>
    private void CheckAll()
    {
        var all = rows.Count > 0 && rows.All(one => Read(one, CheckPath) is true);
        rows.ForEach(one => Write(one, CheckPath, !all));
        Draw();
        Checked?.Invoke(this, new Act());
    }

    #endregion

    #region 使用者的動作：列

    /// <summary>點一列：選它（有勾選框的表是勾它）；點兩下是開它</summary>
    /// <param name="row">點的那一列</param>
    /// <param name="e">這一次按下</param>
    private void RowPressed(RowView row, MouseButtonEventArgs e)
    {
        if (row.Item is not { } item)
        {
            return;
        }

        // 點兩下：開這一列
        if (e.ClickCount == 2)
        {
            Opened?.Invoke(this, new Act { Item = item });
            return;
        }

        // 鍵盤上下鍵接著從這裡走
        Focus();

        // 有勾選框、點一列是選它的表：選這一列，勾選只靠勾選框
        if (CheckPath.Length > 0 && RowPicks)
        {
            cursor = item;
            kbd = false;
            Choose(item);
            return;
        }

        // 有勾選框的表：框線移到這一列（滑鼠點的不畫框）；點一列等於勾它
        if (CheckPath.Length > 0)
        {
            cursor = item;
            kbd = false;

            if (CheckOff)
            {
                Fill(true);
                return;
            }

            Write(item, CheckPath, Read(item, CheckPath) is not true);
            Draw();
            Checked?.Invoke(this, new Act { Item = item });
            return;
        }

        if (!Selectable)
        {
            return;
        }

        // 選這一列
        SetCurrentValue(SelectedItemProperty, item);
        Picked?.Invoke(this, new Act { Item = item });
    }

    /// <summary>選一列（已經選著就不再發）：那一列標出來，發出 Picked</summary>
    /// <param name="item">那一列</param>
    private void Choose(object item)
    {
        if (Equals(item, SelectedItem))
        {
            return;
        }

        SetCurrentValue(SelectedItemProperty, item);
        Fill(true);
        Picked?.Invoke(this, new Act { Item = item });
    }

    /// <summary>秘密的格子打完字（Enter 或離開）：有打字才發出 Edited（打的字只在這一次的 Act 裡，不寫回那一列）；格子換回圓點或範例</summary>
    /// <param name="row">那一列</param>
    /// <param name="cell">那一格</param>
    private void SecretDone(RowView row, CellView cell)
    {
        if (cell.Pass is not { } pass)
        {
            return;
        }

        var typed = cell.Typed;
        var text = pass.Password;
        cell.Typed = false;
        Veil(cell, row.Item);

        if (typed && row.Item is { } item)
        {
            Edited?.Invoke(this, new Act { Item = item, Key = cell.Column.Id, Text = text });
        }
    }

    /// <summary>秘密的格子沒在打字時的樣子：設了寫八個圓點，沒設寫範例</summary>
    /// <param name="cell">那一格</param>
    /// <param name="item">那一列</param>
    private static void Veil(CellView cell, object? item)
    {
        if (cell.Pass is not { } pass)
        {
            return;
        }

        var set = item is not null && Read(item, cell.Column.Path) is true;
        cell.Setting = true;
        pass.Password = set ? "••••••••" : string.Empty;
        cell.Setting = false;
        pass.Tag = cell.Column.Placeholder.Length > 0 ? cell.Column.Placeholder : "—";
        SetBlank(pass, !set);
    }

    /// <summary>按一列的勾選框：勾或取消勾那一列</summary>
    /// <param name="row">那一列</param>
    private void RowChecked(RowView row)
    {
        if (row.Item is not { } item)
        {
            return;
        }

        Write(item, CheckPath, Read(item, CheckPath) is not true);
        Draw();
        Checked?.Invoke(this, new Act { Item = item });
    }

    /// <summary>格子裡打完字（Enter 或離開）：寫回那一列、發出 Edited；沒改就不發</summary>
    /// <param name="row">那一列</param>
    /// <param name="cell">那一格</param>
    private void EditDone(RowView row, CellView cell)
    {
        if (row.Item is not { } item || cell.Edit is null || cell.Edit.Text == cell.Was)
        {
            return;
        }

        // 寫回那一列、發出 Edited
        var text = cell.Edit.Text;
        cell.Was = text;
        Write(item, cell.Column.Path, text);
        Edited?.Invoke(this, new Act { Item = item, Key = cell.Column.Id, Text = text });

        // 正照這一欄排：照格子現在的值重排（資料列不會通知值變了也一樣）
        if (SortRows && onKey == cell.Column.Id)
        {
            Queue();
        }
    }

    /// <summary>選單、選日期開著時按 Esc（鍵盤還在表格裡，例：日期框）：收起來</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        if (e.Key != Key.Escape || !(Menu.IsOpen || Picker.IsOpen))
        {
            return;
        }

        e.Handled = true;
        Menu.IsOpen = false;
        Picker.IsOpen = false;
    }

    /// <summary>鍵盤：上下鍵換選到的那一列（有勾選框的表只移動框線）、捲到看得到；空白鍵勾或取消框線所在的那一列；Enter 開選到的那一列</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // 在格子裡打字時的鍵是那一格的；勾選框自己收空白鍵
        if (e.Handled || e.OriginalSource is TextBox or PasswordBox)
        {
            return;
        }

        var check = CheckPath.Length > 0;

        if (e.Key == Key.Enter && SelectedItem is { } chosen)
        {
            e.Handled = true;
            Opened?.Invoke(this, new Act { Item = chosen });
            return;
        }

        // 有勾選框的表按空白鍵：勾或取消框線所在的那一列（跟按它的勾選框一樣）；勾選框暫時不能按時不勾
        if (check && e.Key == Key.Space)
        {
            e.Handled = true;

            if (CheckOff || cursor is not { } marked || !rows.Contains(marked))
            {
                return;
            }

            Write(marked, CheckPath, Read(marked, CheckPath) is not true);
            Draw();
            Checked?.Invoke(this, new Act { Item = marked });
            return;
        }

        if (e.Key is not (Key.Up or Key.Down) || rows.Count == 0 || (!check && !Selectable))
        {
            return;
        }

        e.Handled = true;

        // 下一列：還沒走過從第一列開始
        var from = check ? cursor : SelectedItem;
        var at = from is null ? -1 : rows.IndexOf(from);
        var next = at < 0 ? 0 : e.Key == Key.Down ? Math.Min(rows.Count - 1, at + 1) : Math.Max(0, at - 1);

        // 有勾選框的表：只把框線移過去（不改勾選、不換選到的那一列）；其他的表：選它
        if (check)
        {
            cursor = rows[next];
            kbd = true;
            Fill(true);
        }
        else
        {
            SetCurrentValue(SelectedItemProperty, rows[next]);
        }

        // 捲到看得到：凍結標題列時上面那一列被表頭蓋住的不算看得到
        var top = unit + next * unit;
        var cover = headFrozen ? unit : 0;

        if (top - cover < Scroller.VerticalOffset)
        {
            Scroller.ScrollToVerticalOffset(top - cover);
        }
        else if (top + unit > Scroller.VerticalOffset + Scroller.ViewportHeight)
        {
            Scroller.ScrollToVerticalOffset(top + unit - Scroller.ViewportHeight);
        }

        if (!check)
        {
            Picked?.Invoke(this, new Act { Item = rows[next] });
        }
    }

    /// <summary>表格本身沒有鍵盤焦點了（點到別處、進到格子裡打字）：框線不畫</summary>
    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);

        if (e.NewValue is true || !kbd)
        {
            return;
        }

        kbd = false;
        Fill(true);
    }

    /// <summary>按右鍵：按在列上先選那一列，再開畫面給的 ContextMenu（它的 Tag 是那一列）；按在表頭、空白處不開</summary>
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // 按在哪一列上；用鍵盤開的就是選到的那一列
        var at = e.OriginalSource as DependencyObject;

        while (at is not null && at != this && at is not FrameworkElement { Tag: RowView })
        {
            at = VisualTreeHelper.GetParent(at);
        }

        var item = at is FrameworkElement { Tag: RowView row } ? row.Item : e.CursorLeft < 0 ? SelectedItem : null;

        if (item is null || ContextMenu is null)
        {
            e.Handled = true;
            return;
        }

        if (Selectable && CheckPath.Length == 0 && !Equals(item, SelectedItem))
        {
            SetCurrentValue(SelectedItemProperty, item);
            Picked?.Invoke(this, new Act { Item = item });
        }

        ContextMenu.Tag = item;
        base.OnContextMenuOpening(e);
    }

    /// <summary>滾輪：按著 Shift 左右捲；這張表上下捲不動（照列數長高）就交給外面那一層捲</summary>
    private void Wheeled(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            e.Handled = true;
            Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - e.Delta);
            return;
        }

        if (Scroller.ScrollableHeight > 0)
        {
            return;
        }

        e.Handled = true;
        (VisualTreeHelper.GetParent(this) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
    }

    /// <summary>捲動：凍結的欄、凍結的標題列留在原地；捲到的列建出來；看得到的寬變了（例：出現上下捲軸）就重算欄寬</summary>
    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        // 格子裡打字的框自己也會捲，那不是這張表在捲
        if (e.OriginalSource != Scroller)
        {
            return;
        }

        if (e.ViewportWidthChange != 0)
        {
            Draw();
            return;
        }

        stick.X = Scroller.HorizontalOffset;

        if (head is not null)
        {
            Canvas.SetTop(head, headFrozen ? Scroller.VerticalOffset : 0);
        }

        Fill(false);
    }

    #endregion

    #region 使用者的動作：工具列

    /// <summary>在搜尋框打字：連同兩格日期現在的字一起交出去，由畫面照它重讀</summary>
    private void SearchTyped(object sender, TextChangedEventArgs e)
    {
        Hinted();

        if (syncing)
        {
            return;
        }

        Filtered?.Invoke(this, new Act { Text = SearchText.Text, From = FromText.Text, To = ToText.Text });
    }

    /// <summary>在搜尋框按 Esc：有字就清掉</summary>
    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SearchText.Text.Length == 0)
        {
            return;
        }

        e.Handled = true;
        SearchText.Text = string.Empty;
    }

    /// <summary>按清除鈕：清掉搜尋字，游標留在框裡</summary>
    private void SearchCleared(object sender, RoutedEventArgs e)
    {
        SearchText.Text = string.Empty;
        SearchText.Focus();
    }

    /// <summary>在日期框打字：框線、底下那一行的原因跟著換，連同搜尋字一起交出去</summary>
    private void DayTyped(object sender, TextChangedEventArgs e)
    {
        Hinted();
        Noted();

        if (syncing)
        {
            return;
        }

        Filtered?.Invoke(this, new Act { Text = SearchText.Text, From = FromText.Text, To = ToText.Text });
    }

    /// <summary>按日期框右邊的日曆：開選日期，翻到那一格的月份（那一格空的或看不懂就是今天那個月）；再按一次收起來</summary>
    private void DayPicked(object sender, RoutedEventArgs e)
    {
        var key = (string)((FrameworkElement)sender).Tag;

        if (Picker.IsOpen && pickKey == key)
        {
            Picker.IsOpen = false;
            return;
        }

        // 第一步：哪一格、翻到哪個月
        pickKey = key;
        var at = Day(key == "from" ? FromText.Text : ToText.Text) ?? DateTime.Today;
        pickMonth = new DateTime(at.Year, at.Month, 1);

        // 第二步：貼在那一格下面打開
        Picker.PlacementTarget = key == "from" ? FromFrame : ToFrame;
        AutomationProperties.SetName(PickerPlate, key == "from" ? "選開始日期" : "選結束日期");
        Month();
        Picker.IsOpen = true;
        // 鍵盤落在那一天；那一天不能點（封存檔不在的月份）就落在上個月鈕，Esc 一樣收得起來
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => ((UIElement?)PickerDays.Children.OfType<Button>().FirstOrDefault(one => one.IsEnabled && one.Tag is DateTime d && d == at.Date) ?? PickerPrev).Focus()));
    }

    /// <summary>選日期翻到上個月</summary>
    private void MonthPrev(object sender, RoutedEventArgs e)
    {
        pickMonth = pickMonth.AddMonths(-1);
        Month();
    }

    /// <summary>選日期翻到下個月</summary>
    private void MonthNext(object sender, RoutedEventArgs e)
    {
        pickMonth = pickMonth.AddMonths(1);
        Month();
    }

    /// <summary>在選日期點了一天：填進那一格、收起來（填進去就跟打字一樣交出去）</summary>
    /// <param name="day">那一天</param>
    private void DayChosen(DateTime day)
    {
        Picker.IsOpen = false;
        (pickKey == "from" ? FromText : ToText).Text = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>選日期收起來：鍵盤回到那一格的日曆鈕</summary>
    private void PickerClosed(object? sender, EventArgs e)
    {
        if (PickerPlate.IsKeyboardFocusWithin || Keyboard.FocusedElement is null)
        {
            (pickKey == "from" ? FromPick : ToPick).Focus();
        }
    }

    /// <summary>按「工具 ▾」：打開選單（欄位…、匯出、這張表自己的動作）；開著再按一次收起來</summary>
    private void ToolsClicked(object sender, RoutedEventArgs e)
    {
        if (Menu.IsOpen)
        {
            Menu.IsOpen = false;
            return;
        }

        // 第一步：選單裡的每一項
        MenuItems.Children.Clear();
        Row("cols", "欄位…", true);
        new[] { Exportable }.Where(one => one).ToList().ForEach(_ => Row("export", "匯出", rows.Count > 0));
        new[] { Actions.Count > 0 }.Where(one => one).ToList().ForEach(_ =>
        {
            var line = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4) };
            line.SetResourceReference(Border.BackgroundProperty, "HairLine");
            MenuItems.Children.Add(line);
        });
        Actions.ToList().ForEach(one => Row(one.Key, one.Label, true));

        // 第二步：放在哪裡、多高。以整個視窗為界、四邊留 8：下面放不下、上面比較寬就往上開；還放不下就在選單裡捲
        var need = 8 + 2 + MenuItems.Children.OfType<FrameworkElement>().Sum(one => one is Button ? 32 : 9);
        var (left, top, right, bottom) = Bounds();
        var button = ToolsButton.TransformToAncestor(Root).TransformBounds(new Rect(ToolsButton.RenderSize));
        var below = bottom - 8 - button.Bottom - 4;
        var above = button.Top - 8 - top - 4;
        var up = need > below && above > below;
        var max = Math.Floor(Math.Max(64, Math.Min(need, up ? above : below)));
        MenuPlate.MaxHeight = max;
        Menu.VerticalOffset = up ? button.Top - 4 - max : button.Bottom + 4;
        Menu.HorizontalOffset = Math.Max(left + 8, Math.Min(button.Right - MenuPlate.Width, right - 8 - MenuPlate.Width));

        // 第三步：打開，鍵盤落在第一項
        Menu.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => MenuItems.Children.OfType<Button>().FirstOrDefault(one => one.IsEnabled)?.Focus()));
    }

    /// <summary>在「工具」選單按了一項：欄位…打開欄位面板（貼在工具鈕底下）、匯出交出畫面上列著的每一列、其他的交出那一項的代碼</summary>
    /// <param name="key">那一項的代碼</param>
    private void MenuPicked(string key)
    {
        Menu.IsOpen = false;

        if (key == "cols")
        {
            fromMenu = true;
            Toggle.IsChecked = true;
            return;
        }

        if (key == "export")
        {
            Exporting?.Invoke(this, new Act { Rows = [.. rows] });
            return;
        }

        Acted?.Invoke(this, new Act { Key = key });
    }

    /// <summary>「工具」選單收起來：鍵盤回到工具鈕（打開了欄位面板就留給面板）</summary>
    private void MenuClosed(object? sender, EventArgs e)
    {
        if (!Drawer.IsOpen && (MenuPlate.IsKeyboardFocusWithin || Keyboard.FocusedElement is null))
        {
            ToolsButton.Focus();
        }
    }

    /// <summary>在選單、選日期裡按 Esc：收起來</summary>
    private void PopupKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        Menu.IsOpen = false;
        Picker.IsOpen = false;
    }

    /// <summary>封存資料夾讀不到那一條按「重試」：交給畫面照現在的搜尋與日期再讀一次</summary>
    private void DownRetried(object sender, RoutedEventArgs e) =>
        Retried?.Invoke(this, new Act { Text = SearchText.Text, From = FromText.Text, To = ToText.Text });

    /// <summary>封存資料夾讀不到那一條按「關閉」：收掉，換成另一句時再出現</summary>
    private void DownDropped(object sender, RoutedEventArgs e)
    {
        downDropped = true;
        Barred();
    }

    #endregion

    #region 使用者的動作：欄位面板

    /// <summary>面板打開：欄位鈕先不收點擊（按它是關面板）；面板放在裁得到它的那一層裡（沒有就是整個視窗），四邊留 8：下面放不下就往上推，再放不下就在裡面捲</summary>
    private void PanelOpened(object? sender, EventArgs e)
    {
        Toggle.IsHitTestVisible = false;

        // 界線：往外找第一層會裁掉裡面東西的（捲動區、ClipToBounds、Clip）；都沒有就是視窗裡面那一整塊
        UIElement? edge = null;

        for (var at = VisualTreeHelper.GetParent(this); at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is not UIElement one || at is Window)
            {
                continue;
            }

            edge = one;

            if (one is ScrollContentPresenter || one.ClipToBounds || one.Clip is not null)
            {
                break;
            }
        }

        var bound = edge is null ? new Rect(RenderSize) : edge.TransformToVisual(this).TransformBounds(new Rect(edge.RenderSize));

        // 高：上面一行、每一欄一列、分隔線、凍結標題列與全部欄寬，加上內距與框線
        var need = 8 + 2 + 24 + cols.Count * 32 + 9 + 64;

        // 放在欄位鈕底下（離表頭頂 32）；從「工具 › 欄位…」打開的貼在工具鈕底下 4。下面放不下就往上推，但不超過界線的頂；再放不下就在裡面捲（最矮 64）
        var anchor = fromMenu && Bar.Visibility == Visibility.Visible
            ? ToolsButton.TransformToAncestor(Root).TransformBounds(new Rect(ToolsButton.RenderSize)).Bottom + 4
            : Scroller.TransformToAncestor(Root).Transform(new Point(0, 0)).Y + 32;
        var low = Math.Floor(bound.Bottom) - 8;
        var high = Math.Ceiling(bound.Top) + 8;
        var top = Math.Max(high, Math.Min(anchor, low - need));
        Plate.MaxHeight = Math.Max(64, low - top);

        // 右邊貼著表格右邊 8。Popup 擺的是裡面那一塊面板本身的左上角（外面那一圈陰影的留白不必再扣；扣了會往左上多偏 24，2026-11-16 VM 實測蓋到表頭與欄位鈕）
        Drawer.HorizontalOffset = Root.ActualWidth - 8 - Plate.Width;
        Drawer.VerticalOffset = top;
    }

    /// <summary>面板關上：欄位鈕又能按；拖到一半的照樣存</summary>
    private void PanelClosed(object? sender, EventArgs e)
    {
        Toggle.IsHitTestVisible = true;
        fromMenu = false;
        var changed = panelMoved;
        panelDrag = null;
        panelPressed = null;
        panelMoved = false;

        if (changed)
        {
            Draw();
            Commit();
        }
    }

    /// <summary>按住一欄左邊的握把：開始拖換順序</summary>
    /// <param name="column">那一欄</param>
    /// <param name="e">這一次按下</param>
    private void PanelGrabbed(TableColumn column, MouseButtonEventArgs e)
    {
        e.Handled = true;
        panelDrag = column.Id;
        panelOver = column.Id;
        panelMoved = false;
        Draw();
    }

    /// <summary>在面板裡拖著：滑到另一欄上，拖的那一欄換到那裡</summary>
    private void PanelDragged(object sender, MouseEventArgs e)
    {
        if (panelDrag is null)
        {
            return;
        }

        // 滑鼠在哪一欄上；剛滑進另一欄才換一次
        var over = Choices.Children.OfType<FrameworkElement>()
            .FirstOrDefault(one => e.GetPosition(one).Y is var y && y >= 0 && y < one.ActualHeight)?.Tag as string;

        if (over is null || over == panelOver)
        {
            return;
        }

        panelOver = over;

        if (over == panelDrag)
        {
            return;
        }

        order = Moved(cols.Select(one => one.Id).ToList(), panelDrag, over);
        panelMoved = true;
        Draw();
    }

    /// <summary>在面板裡放開：拖到此為止就存；沒拖是按了那一欄，顯示或隱藏它（只剩一欄顯示時那一欄取消不了，表格不會變成空的）</summary>
    private void PanelReleased(object sender, MouseButtonEventArgs e)
    {
        // 拖換順序到此為止
        if (panelDrag is not null)
        {
            var changed = panelMoved;
            panelDrag = null;
            panelMoved = false;
            Draw();

            if (changed)
            {
                Commit();
            }

            return;
        }

        // 按下去和放開是同一欄才算按了它
        var pressed = panelPressed;
        panelPressed = null;
        var over = Choices.Children.OfType<FrameworkElement>()
            .FirstOrDefault(one => e.GetPosition(one).Y is var y && y >= 0 && y < one.ActualHeight)?.Tag as string;
        var column = cols.FirstOrDefault(one => one.Id == pressed);

        if (column is null || over != pressed)
        {
            return;
        }

        var on = shownBy.TryGetValue(column.Id, out var seen) ? seen : !column.Hide;

        if (on && shown.Count == 1)
        {
            return;
        }

        shownBy[column.Id] = !on;
        Order();
        Draw();
        Commit();
    }

    /// <summary>滑鼠離開面板：拖換順序到此為止</summary>
    private void PanelLeft(object sender, MouseEventArgs e)
    {
        panelPressed = null;

        if (panelDrag is null)
        {
            return;
        }

        var changed = panelMoved;
        panelDrag = null;
        panelMoved = false;
        Draw();

        if (changed)
        {
            Commit();
        }
    }

    /// <summary>凍結標題列的開關：開著時上下捲表頭留在上面</summary>
    private void HeadFlipped(object sender, RoutedEventArgs e)
    {
        headFrozen = HeadSwitch.IsChecked == true;
        Draw();
        Commit();
    }

    /// <summary>全部欄寬・自動調整：每一欄調到剛好放得下表頭與每一列最長的字</summary>
    private void FitClicked(object sender, RoutedEventArgs e)
    {
        widths = shown.ToDictionary(one => one.Id, Widest);
        Draw();
        Commit();
    }

    /// <summary>全部欄寬・平均分配：每一欄一樣寬，剛好佔滿看得到的寬（最窄 40）</summary>
    private void EvenClicked(object sender, RoutedEventArgs e)
    {
        var width = Scroller.ViewportWidth;
        var lead = CheckPath.Length > 0 ? 24 : 0;

        if (width <= 0 || shown.Count == 0)
        {
            return;
        }

        var each = Math.Max(40, Math.Floor((width - Pad - Tail - lead - Gap * (shown.Count - 1)) / shown.Count));
        widths = shown.ToDictionary(one => one.Id, _ => each);
        Draw();
        Commit();
    }

    #endregion

    #region 畫

    /// <summary>照現在的排序把列排好：使用者按過的表頭照按的，那一欄藏起來了回到畫面給的預設，都沒有就照交進來的先後；一樣大的照原本的先後；釘選的列排在最上面</summary>
    private void Order()
    {
        // 這一次的欄與列
        (cols, shown, _) = Lay();
        var items = (ItemsSource ?? Array.Empty<object>()).Cast<object?>().OfType<object>().ToList();

        // 照哪一欄排：顯示的欄才排得了
        var chosen = new[] { (Key: sortKey ?? string.Empty, Desc: sortDesc), (Key: Sort, Desc: Descending) }
            .FirstOrDefault(one => one.Key.Length > 0 && shown.Any(c => c.Id == one.Key));
        onKey = chosen.Key ?? string.Empty;
        onDesc = chosen.Desc;
        var column = shown.FirstOrDefault(one => one.Id == onKey);

        // 排：「—」與空白不論大小排在最後
        var ranked = items.Select((item, at) => (Item: item, At: at,
            Rank: column is null ? null : column.SortPath.Length > 0 ? Given(Read(item, column.SortPath)) : Rank(Text(Read(item, column.Path))))).ToList();
        var sign = onDesc ? -1 : 1;

        if (SortRows && column is not null)
        {
            ranked.Sort((a, b) =>
            {
                if (a.Rank is null || b.Rank is null)
                {
                    var last = (a.Rank is null ? 1 : 0) - (b.Rank is null ? 1 : 0);
                    return last != 0 ? last : a.At - b.At;
                }

                var d = a.Rank is double x && b.Rank is double y ? x.CompareTo(y)
                    : string.Compare(Convert.ToString(a.Rank, CultureInfo.CurrentCulture), Convert.ToString(b.Rank, CultureInfo.CurrentCulture), StringComparison.CurrentCulture);
                return d != 0 ? d * sign : a.At - b.At;
            });
        }

        // 釘選的列排在最上面
        rows = SortRows && PinPath.Length > 0
            ? ranked.Where(one => Read(one.Item, PinPath) is true).Concat(ranked.Where(one => Read(one.Item, PinPath) is not true)).Select(one => one.Item).ToList()
            : ranked.Select(one => one.Item).ToList();

        // 工具整份換上新的列：照 KeyPath 把選到的那一列對回來
        if (SelectedItem is { } was && KeyPath.Length > 0 && !rows.Contains(was))
        {
            var key = Read(was, KeyPath);
            SetCurrentValue(SelectedItemProperty, rows.FirstOrDefault(one => Equals(Read(one, KeyPath), key)));
        }

        // 框線所在的那一列也照 KeyPath 對回來；對不到就從第一列重新走
        if (cursor is { } marked && !rows.Contains(marked))
        {
            var key = KeyPath.Length > 0 ? Read(marked, KeyPath) : null;
            cursor = key is null ? null : rows.FirstOrDefault(one => Equals(Read(one, KeyPath), key));
        }

        // 某一列的值變了就重畫
        watched.ForEach(one => one.PropertyChanged -= ItemChanged);
        watched = items.OfType<INotifyPropertyChanged>().ToList();
        watched.ForEach(one => one.PropertyChanged += ItemChanged);
    }

    /// <summary>照現在的欄、寬、凍結、排好的列把表頭、看得到的列、欄位面板畫出來</summary>
    private void Draw()
    {
        // 這一次的欄；一列多高跟著字級
        (cols, shown, var frozenCols) = Lay();
        stuck = frozenCols.Select(one => one.Id).ToHashSet();
        unit = Math.Round(32 * FontSize / 12);
        var lead = CheckPath.Length > 0 ? 24 : 0;

        // 窄的時候藏欄：每一欄的寬（拉過的照拉過的）加起來放不下時，照 HidePriority 一欄一欄藏（數字大的先藏），不縮字；認得出是哪一列的那一欄與凍結的欄不藏；寬了就回來（使用者在欄位面板的勾選不動）
        var head0 = cols.FirstOrDefault(one => one.Main) ?? cols.FirstOrDefault();
        var room = Math.Floor(Scroller.ViewportWidth);
        double Need() => Pad + lead + shown.Sum(one => (widths.TryGetValue(one.Id, out var w) ? w : one.Width) + Gap) - (shown.Count > 0 ? Gap : 0) + Tail;

        while (room > 0 && Need() > room
            && shown.Where(one => one.HidePriority > 0 && one != head0 && !stuck.Contains(one.Id)).OrderByDescending(one => one.HidePriority).FirstOrDefault() is { } hide)
        {
            shown = shown.Where(one => one != hide).ToList();
        }

        // 欄寬：拉過的照拉過的，沒拉過的照預設；會長的那一欄（沒指定就是認得出是哪一列的那一欄）吃掉剩下的寬，放不下時先縮它（最窄 Main 80、其他 40），還放不下才左右捲
        var main = cols.FirstOrDefault(one => one.Main) ?? cols.FirstOrDefault();
        var grow = shown.FirstOrDefault(one => one.Grow) ?? main;
        var view = Math.Floor(Scroller.ViewportWidth);
        var least = Pad + lead + shown.Sum(one => (widths.TryGetValue(one.Id, out var w) ? w : one.Width) + Gap) - (shown.Count > 0 ? Gap : 0) + Tail;
        var extra = view > 0 ? view - least : 0;
        var x = Pad + lead;
        spots.Clear();

        foreach (var one in shown)
        {
            var w = widths.TryGetValue(one.Id, out var set) ? set : one == grow ? Math.Max(one.Main ? 80 : 40, one.Width + extra) : one.Width;
            spots[one.Id] = (x, w);
            x += w + Gap;
        }

        sheetW = Math.Max(view, x - (shown.Count > 0 ? Gap : 0) + Tail);
        reach = frozenCols.Count > 0 ? spots[frozenCols[^1].Id].X + spots[frozenCols[^1].Id].W : lead > 0 ? Pad + 16 : 0;
        stick.X = Scroller.HorizontalOffset;

        // 表頭：一欄一格，排序中的那一欄深色字加箭頭；凍結的欄前面一顆取消凍結；右邊一條分隔線（拖它調寬、點兩下自動調整）
        if (head is not null)
        {
            Sheet.Children.Remove(head);
        }

        head = new Grid { Width = sheetW, Height = unit };
        head.SetBinding(Panel.BackgroundProperty, new Binding(nameof(Background)) { Source = this });
        Panel.SetZIndex(head, 2);
        var moving = new Canvas();
        var still = new Canvas { Width = reach, Height = unit - 1, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, RenderTransform = stick };
        still.SetBinding(Panel.BackgroundProperty, new Binding(nameof(Background)) { Source = this });
        head.Children.Add(moving);
        head.Children.Add(still);
        head.Children.Add(Line(VerticalAlignment.Bottom));

        foreach (var one in shown)
        {
            var column = one;
            var (left, w) = spots[column.Id];
            var layer = stuck.Contains(column.Id) ? still : moving;
            var on = onKey == column.Id;
            var cell = new DockPanel { Width = w, Height = 24, Tag = column, ClipToBounds = true, LastChildFill = true, Cursor = column.NoSort ? Cursors.Arrow : Cursors.Hand, Background = Brushes.Transparent };

            // 按著還沒拖動、有回饋的表頭：按下的樣子交給回饋那一層，不另外上底色
            var pressing = Responds && !column.NoSort && headDrag == column.Id && !moved;

            if (headDrag == column.Id && !pressing)
            {
                cell.SetResourceReference(Panel.BackgroundProperty, "HoverBack");
            }

            if (stuck.Contains(column.Id))
            {
                var unpin = new Button { Width = 20, Height = 24, Style = (Style)FindResource("Flat"), ToolTip = "取消凍結", Content = Icon(12, Snowflake) };
                unpin.SetResourceReference(ForegroundProperty, "Accent");
                AutomationProperties.SetName(unpin, "取消凍結");
                unpin.Click += (_, _) => Freeze(column);
                DockPanel.SetDock(unpin, Dock.Left);
                cell.Children.Add(unpin);
            }

            var label = new TextBlock
            {
                Text = column.Header + (on ? (onDesc ? " ↓" : " ↑") : string.Empty),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = column.Number ? TextAlignment.Right : TextAlignment.Left,
                TextWrapping = TextWrapping.NoWrap,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, on ? "TextPrimary" : "TextMuted");
            cell.Children.Add(label);

            if (column.Tip.Length > 0)
            {
                cell.ToolTip = column.Tip;
            }

            cell.MouseLeftButtonDown += (_, e) => HeadPressed(column, e);
            Canvas.SetLeft(cell, left);
            Canvas.SetTop(cell, (unit - 1 - 24) / 2);

            // 按得下去的表頭：滑鼠移上去、按下的回饋墊在字的後面
            if (Responds && !column.NoSort)
            {
                var feel = new Feedback { Host = cell, Width = w, Height = 24, CornerRadius = new CornerRadius(4), Held = pressing };
                Canvas.SetLeft(feel, left);
                Canvas.SetTop(feel, (unit - 1 - 24) / 2);
                layer.Children.Add(feel);
            }

            layer.Children.Add(cell);

            var divider = new Border { Width = 8, Height = 24, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, Child = new Border { Width = 1, Margin = new Thickness(0, 4, 0, 4) } };
            ((Border)divider.Child).SetResourceReference(Border.BackgroundProperty, "HairLine");
            divider.MouseLeftButtonDown += (_, e) => SizePressed(column, e);
            Canvas.SetLeft(divider, left + w);
            Canvas.SetTop(divider, (unit - 1 - 24) / 2);
            layer.Children.Add(divider);
        }

        // 最後一欄凍結的右邊畫一條線
        if (frozenCols.Count > 0)
        {
            var edge = new Border { Width = 1, Height = 24 };
            edge.SetResourceReference(Border.BackgroundProperty, "HairLine");
            Canvas.SetLeft(edge, reach);
            Canvas.SetTop(edge, (unit - 1 - 24) / 2);
            still.Children.Add(edge);
        }

        // 表頭的勾選框：全部勾了打勾，勾了一部分是一橫
        if (lead > 0)
        {
            var count = rows.Count(one => Read(one, CheckPath) is true);
            var all = new Button { Style = (Style)FindResource("Box"), IsEnabled = !CheckOff, Content = Icon(12, count > 0 && count < rows.Count ? MinusIcon : CheckIcon) };
            all.SetResourceReference(BackgroundProperty, count > 0 ? "Accent" : "Surface");
            all.SetResourceReference(BorderBrushProperty, count > 0 ? "Accent" : "TextFaint");
            all.SetResourceReference(ForegroundProperty, "OnAccent");
            AutomationProperties.SetName(all, "全選");
            all.Click += (_, _) => CheckAll();
            Canvas.SetLeft(all, Pad);
            Canvas.SetTop(all, (unit - 1 - 16) / 2);
            still.Children.Add(all);
        }

        Canvas.SetTop(head, headFrozen ? Scroller.VerticalOffset : 0);
        Sheet.Children.Add(head);

        // 列：欄的組合換了（顯示哪幾欄、順序、凍結、勾選框、列高）就全部重建，只換寬就沿用
        var shape = string.Join(",", shown.Select(one => one.Id + "#" + RuntimeHelpers.GetHashCode(one))) + "|" + string.Join(",", stuck) + "|" + lead + "|" + unit + "|" + Responds + RowPicks;

        if (shape != built)
        {
            live.Values.Concat(spare).ToList().ForEach(one => Sheet.Children.Remove(one.Root));
            live.Clear();
            spare.Clear();
            built = shape;
        }

        // 沒有列時那一行
        if (blank is not null)
        {
            Sheet.Children.Remove(blank);
            blank = null;
        }

        var blankH = 0.0;

        if (rows.Count == 0 && Empty.Length > 0)
        {
            var words = new TextBlock { Text = Empty, TextWrapping = TextWrapping.Wrap, LineHeight = Math.Round(19 * FontSize / 12), VerticalAlignment = VerticalAlignment.Center };
            words.SetResourceReference(TextBlock.ForegroundProperty, "TextFaint");
            blank = new Border { Width = sheetW, MinHeight = unit, Padding = new Thickness(Pad, 6, Pad, 6), BorderThickness = new Thickness(0, 0, 0, 1), Child = words };
            blank.SetResourceReference(Border.BorderBrushProperty, "HairLine");
            blank.Measure(new Size(sheetW, double.PositiveInfinity));
            blankH = blank.DesiredSize.Height;
            Canvas.SetTop(blank, unit);
            Sheet.Children.Add(blank);
        }

        Sheet.Width = sheetW;
        Sheet.Height = unit + (rows.Count > 0 ? rows.Count * unit : blankH);
        Fill(true);

        // 欄位面板：每一欄一列，左邊握把拖換順序、勾選顯示、右邊凍結
        Choices.Children.Clear();

        foreach (var one in cols)
        {
            var column = one;
            var on = shownBy.TryGetValue(column.Id, out var seen) ? seen : !column.Hide;
            var fz = frozen.Contains(column.Id);
            var choice = new Border { Height = 32, CornerRadius = new CornerRadius(4), Tag = column.Id, Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var inside = new DockPanel { LastChildFill = true };
            choice.Child = inside;
            AutomationProperties.SetName(choice, column.Header);

            if (panelDrag == column.Id)
            {
                choice.SetResourceReference(Border.BackgroundProperty, "HoverBack");
            }

            var grip = new Border { Width = 20, Height = 24, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Child = Icon(12, GripIcon) };
            grip.SetResourceReference(TextElement.ForegroundProperty, "TextFaint");
            AutomationProperties.SetName(grip, "換順序");
            grip.MouseLeftButtonDown += (_, e) => PanelGrabbed(column, e);
            DockPanel.SetDock(grip, Dock.Left);

            var box = new Border { Width = 14, Height = 14, Margin = new Thickness(8, 0, 0, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = Icon(10, CheckIcon) };
            box.SetResourceReference(Border.BackgroundProperty, on ? "Accent" : "Surface");
            box.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "TextFaint");
            box.SetResourceReference(TextElement.ForegroundProperty, "OnAccent");
            DockPanel.SetDock(box, Dock.Left);

            var pin = new Button { Width = 24, Height = 24, Margin = new Thickness(8, 0, 4, 0), Style = (Style)FindResource("Flat"), ToolTip = fz ? "取消凍結" : "凍結", Content = Icon(12, Snowflake) };
            pin.SetResourceReference(ForegroundProperty, fz ? "Accent" : "TextPrimary");
            AutomationProperties.SetName(pin, fz ? "取消凍結" : "凍結");
            pin.Click += (_, _) => Freeze(column);
            DockPanel.SetDock(pin, Dock.Right);

            var name = new TextBlock { Text = column.Header, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

            inside.Children.Add(grip);
            inside.Children.Add(box);
            inside.Children.Add(pin);
            inside.Children.Add(name);
            choice.MouseLeftButtonDown += (_, _) => panelPressed = column.Id;
            Choices.Children.Add(choice);
        }

        HeadSwitch.IsChecked = headFrozen;

        // 工具列的「N 筆」
        Tally();
    }

    /// <summary>工具列的「N 筆」：交進來的筆數；沒交就是表格上現在列著幾筆</summary>
    private void Tally() =>
        CountNumber.Text = (Total >= 0 ? Total : rows.Count).ToString("#,0", CultureInfo.CurrentCulture);

    /// <summary>建出看得到的列、收起捲走的列</summary>
    /// <param name="all">看得到的每一列都重新填（列或欄變了）；false 只填剛捲進來的</param>
    private void Fill(bool all)
    {
        var top = Scroller.VerticalOffset;
        var height = Scroller.ViewportHeight > 0 ? Scroller.ViewportHeight : ActualHeight;
        var first = Math.Max(0, (int)Math.Floor((top - unit) / unit));
        var last = Math.Min(rows.Count - 1, (int)Math.Floor((top + height - unit) / unit));

        // 捲走的收起來
        foreach (var gone in live.Where(one => one.Key < first || one.Key > last).ToList())
        {
            live.Remove(gone.Key);
            gone.Value.Root.Visibility = Visibility.Collapsed;
            spare.Push(gone.Value);
        }

        // 看得到的
        for (var i = first; i <= last; i++)
        {
            if (live.TryGetValue(i, out var row))
            {
                if (all)
                {
                    Put(row, i);
                }

                continue;
            }

            row = spare.Count > 0 ? spare.Pop() : Build();
            live[i] = row;
            row.Root.Visibility = Visibility.Visible;
            Put(row, i);
        }
    }

    /// <summary>建一列：照現在顯示的欄一欄一格，凍結的格與勾選框放在左右捲時留在左邊的那一塊</summary>
    private RowView Build()
    {
        var row = new RowView();
        row.Root.Tag = row;
        row.Root.Height = unit;
        row.Still.HorizontalAlignment = HorizontalAlignment.Left;
        row.Still.VerticalAlignment = VerticalAlignment.Top;
        row.Still.RenderTransform = stick;
        row.Edge.Width = 1;
        row.Edge.Height = unit - 1;
        row.Edge.SetResourceReference(Border.BackgroundProperty, "HairLine");
        row.Still.Children.Add(row.Edge);
        row.Bar.Width = 2;
        row.Bar.Height = unit - 1;
        row.Bar.HorizontalAlignment = HorizontalAlignment.Left;
        row.Bar.VerticalAlignment = VerticalAlignment.Top;
        row.Bar.SetResourceReference(Border.BackgroundProperty, "Accent");
        row.Ring.Height = unit - 1;
        row.Ring.VerticalAlignment = VerticalAlignment.Top;
        row.Ring.BorderThickness = new Thickness(2);
        row.Ring.IsHitTestVisible = false;
        row.Ring.SetResourceReference(Border.BorderBrushProperty, "Accent");
        row.Root.Children.Add(row.Moving);
        row.Root.Children.Add(row.Still);

        // 點得到的列：滑鼠移上去、按下疊一層（只疊色、不縮），蓋在格子上面、不擋滑鼠
        row.Root.Children.Add(new Feedback { Host = row.Root, Shrink = false, Height = unit - 1, VerticalAlignment = VerticalAlignment.Top, On = Responds && (CheckPath.Length > 0 || Selectable) });
        row.Root.Children.Add(Line(VerticalAlignment.Bottom));
        row.Root.Children.Add(row.Bar);
        row.Root.Children.Add(row.Ring);

        // 勾選框
        if (CheckPath.Length > 0)
        {
            row.Check = new Button { Style = (Style)FindResource("Box"), Content = Icon(12, CheckIcon) };
            row.Check.SetResourceReference(ForegroundProperty, "OnAccent");
            row.Check.Click += (_, _) => RowChecked(row);
            Canvas.SetLeft(row.Check, Pad);
            Canvas.SetTop(row.Check, (unit - 1 - 16) / 2);
            row.Still.Children.Add(row.Check);
        }

        // 每一格：字（可以帶進度條）、連結、可以打字的框
        foreach (var column in shown)
        {
            var cell = new CellView { Column = column, Box = new Border { Height = unit - 1 } };
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
            cell.Text = text;

            // 名稱再長也看得出差別：太長時前面省略、最後幾個字一直留著（兩段接在一起，字短時就是一整段）
            var tail = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
            Typography.SetNumeralAlignment(tail, FontNumeralAlignment.Tabular);
            var both = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            Grid.SetColumn(tail, 1);
            both.Children.Add(text);
            both.Children.Add(tail);
            cell.Tail = tail;
            cell.Words = both;

            if (column.Edit && column.Secret)
            {
                // 秘密的格子：點進去是空的，有打字才算改了；Enter 寫回、Esc 不動，都回到表格
                var pass = new PasswordBox { Style = (Style)FindResource("SecretCell"), Margin = new Thickness(-5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, PasswordChar = '•' };

                // 右鍵開的是這一列的選單，不是框自己的「貼上」
                pass.ContextMenu = null;
                pass.GotKeyboardFocus += (_, _) =>
                {
                    cell.Setting = true;
                    pass.Password = string.Empty;
                    cell.Setting = false;
                    cell.Typed = false;
                    pass.Tag = column.Typing.Length > 0 ? column.Typing : column.Placeholder;
                    SetBlank(pass, true);
                    Editing = true;
                    EditingKey = column.Id;

                    if (RowPicks && row.Item is { } item)
                    {
                        Choose(item);
                    }
                };
                pass.PasswordChanged += (_, _) =>
                {
                    if (cell.Setting)
                    {
                        return;
                    }

                    cell.Typed = true;
                    SetBlank(pass, pass.Password.Length == 0);
                };
                pass.LostKeyboardFocus += (_, _) =>
                {
                    Editing = false;
                    EditingKey = string.Empty;
                    SecretDone(row, cell);
                };
                pass.KeyDown += (_, e) =>
                {
                    if (e.Key is not (Key.Enter or Key.Escape))
                    {
                        return;
                    }

                    e.Handled = true;
                    cell.Typed = cell.Typed && e.Key == Key.Enter;
                    Focus();
                };
                cell.Pass = pass;
                cell.Box.Child = pass;
            }
            else if (column.Edit)
            {
                var edit = new TextBox { Style = (Style)FindResource(column.Quiet ? "QuietCell" : "Cell"), Margin = column.Quiet ? new Thickness(-5, 0, 0, 0) : new Thickness(0, 0, -5, 0), VerticalAlignment = VerticalAlignment.Center, Tag = column.Placeholder.Length > 0 ? column.Placeholder : "—" };

                // 安靜的框（TableColumn.Quiet）：右鍵開的是這一列的選單，不是框自己的「剪下、複製、貼上」
                if (column.Quiet)
                {
                    edit.ContextMenu = null;
                }

                edit.GotKeyboardFocus += (_, _) =>
                {
                    cell.Was = edit.Text;
                    Editing = true;
                    EditingKey = column.Id;

                    if (RowPicks && row.Item is { } item)
                    {
                        Choose(item);
                    }
                };
                edit.LostKeyboardFocus += (_, _) =>
                {
                    Editing = false;
                    EditingKey = string.Empty;
                    EditDone(row, cell);
                };
                edit.KeyDown += (_, e) =>
                {
                    // Enter 寫回；Esc 還原；都回到表格
                    if (e.Key is not (Key.Enter or Key.Escape))
                    {
                        return;
                    }

                    e.Handled = true;

                    if (e.Key == Key.Escape)
                    {
                        edit.Text = cell.Was;
                    }

                    Focus();

                    if (e.Key == Key.Escape)
                    {
                        Reverted?.Invoke(this, new Act { Item = row.Item, Key = column.Id });
                    }
                };
                cell.Edit = edit;
                cell.Box.Child = edit;
            }
            else
            {
                var plain = new DockPanel { LastChildFill = true };
                var track = new Border { Width = 64, Height = 4, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
                var fill = new Border { Height = 4, HorizontalAlignment = HorizontalAlignment.Left };
                track.SetResourceReference(Border.BackgroundProperty, "HairLine");
                fill.SetResourceReference(Border.BackgroundProperty, "Accent");
                track.Child = fill;
                AutomationProperties.SetName(track, column.Header);
                DockPanel.SetDock(track, Dock.Left);
                plain.Children.Add(track);
                plain.Children.Add(both);
                cell.Track = track;
                cell.Fill = fill;
                cell.Plain = plain;

                if (column.Link)
                {
                    var words = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
                    var link = new Button { Height = 24, Margin = new Thickness(-4, 0, 0, 0), Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left, Style = (Style)FindResource("Flat"), Content = words };
                    link.SetResourceReference(ForegroundProperty, "Accent");
                    link.Click += (_, _) => Linked?.Invoke(this, new Act { Item = row.Item, Key = column.Id, Text = words.Text });
                    cell.Link = link;
                    cell.LinkText = words;
                    cell.Box.Child = new Grid { Children = { plain, link } };
                }
                else
                {
                    cell.Box.Child = plain;
                }
            }

            row.Cells.Add(cell);
            (stuck.Contains(column.Id) ? row.Still : row.Moving).Children.Add(cell.Box);
        }

        row.Root.MouseLeftButtonDown += (_, e) => RowPressed(row, e);
        Sheet.Children.Add(row.Root);
        return row;
    }

    /// <summary>把第幾列的資料填進一列：選到（或勾了）的上色、左邊一條主色；每一格的字、顏色、寬</summary>
    /// <param name="row">畫在哪一個</param>
    /// <param name="index">排好的第幾列</param>
    private void Put(RowView row, int index)
    {
        var item = rows[index];

        // 是不是原本那一列：同一個物件，或工具整份換上新的列之後 KeyPath 對得上的那一列（正在打的字留著）
        var same = ReferenceEquals(row.Item, item) || (KeyPath.Length > 0 && row.Item is not null && Equals(Read(row.Item, KeyPath), Read(item, KeyPath)));

        // 換成別列之前，正在打的字先寫回原本那一列
        if (!same && row.Cells.Any(one => one.Edit?.IsKeyboardFocused == true || one.Pass?.IsKeyboardFocused == true))
        {
            Focus();
        }

        row.Item = item;
        var on = CheckPath.Length > 0 && !RowPicks ? Read(item, CheckPath) is true : (Selectable || RowPicks) && Equals(item, SelectedItem);

        // 這一列的位置、底色、字色
        Canvas.SetTop(row.Root, unit + index * unit);
        row.Root.Width = sheetW;
        row.Root.Cursor = CheckPath.Length > 0 || Selectable ? Cursors.Hand : Cursors.Arrow;
        row.Root.SetResourceReference(TextElement.ForegroundProperty, on ? "Brand700" : "TextPrimary");

        if (on)
        {
            row.Root.SetResourceReference(Panel.BackgroundProperty, "Brand100");
            row.Still.SetResourceReference(Panel.BackgroundProperty, "Brand100");
        }
        else
        {
            row.Root.Background = Brushes.Transparent;
            row.Still.SetBinding(Panel.BackgroundProperty, new Binding(nameof(Background)) { Source = this });
        }

        row.Bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

        // 有勾選框的表用鍵盤移到的那一列：裡面一圈 2px 主色框線
        row.Ring.Visibility = kbd && CheckPath.Length > 0 && Equals(item, cursor) ? Visibility.Visible : Visibility.Collapsed;
        row.Still.Width = reach;
        row.Still.Height = unit - 1;
        row.Still.Visibility = reach > 0 ? Visibility.Visible : Visibility.Collapsed;
        row.Edge.Visibility = stuck.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(row.Edge, reach);

        // 勾選框
        if (row.Check is not null)
        {
            var ticked = Read(item, CheckPath) is true;
            row.Check.SetResourceReference(BackgroundProperty, ticked ? "Accent" : "Surface");
            row.Check.SetResourceReference(BorderBrushProperty, ticked ? "Accent" : "TextFaint");
            row.Check.IsEnabled = !CheckOff;
            AutomationProperties.SetName(row.Check, "勾選" + Text(Read(item, shown.FirstOrDefault()?.Path ?? string.Empty)));
        }

        // 每一格
        foreach (var cell in row.Cells)
        {
            var column = cell.Column;
            var (left, w) = spots[column.Id];
            Canvas.SetLeft(cell.Box, left);
            cell.Box.Width = w;
            var value = Read(item, column.Path);
            var text = Text(value);
            var tip = column.TipPath.Length > 0 ? Text(Read(item, column.TipPath)) : text;
            var mono = (column.Number || column.Mono) && text != "—";

            // 秘密的格子：正在打的不蓋掉；沒在打寫圓點或範例
            if (cell.Pass is not null)
            {
                if (!(same && cell.Pass.IsKeyboardFocused))
                {
                    Veil(cell, item);
                }

                cell.Pass.IsEnabled = Read(item, column.OffPath) is not true;
                cell.Pass.ToolTip = tip == "—" ? null : tip;
                AutomationProperties.SetName(cell.Pass, column.Header);
                continue;
            }

            // 可以打字的框：正在打的不蓋掉
            if (cell.Edit is not null)
            {
                if (!(same && cell.Edit.IsKeyboardFocused))
                {
                    cell.Edit.Text = text == "—" ? string.Empty : text;
                    cell.Was = cell.Edit.Text;
                }

                cell.Edit.IsEnabled = Read(item, column.OffPath) is not true;
                SetBad(cell.Edit, Read(item, column.BadPath) is true);
                cell.Edit.ToolTip = tip == "—" ? null : tip;
                cell.Edit.SetResourceReference(FontFamilyProperty, column.Mono || column.Number ? "MonoFont" : "UiFont");
                AutomationProperties.SetName(cell.Edit, column.Header);
                continue;
            }

            // 連結：沒有值的寫「—」不能按；這一列暫時不能按的寫灰字
            var off = cell.Link is not null && Read(item, column.OffPath) is true;
            var link = cell.Link is not null && text != "—" && !off && (column.LinkPath.Length == 0 || Read(item, column.LinkPath) is not null);

            if (cell.Link is not null && cell.LinkText is not null)
            {
                cell.Link.Visibility = link ? Visibility.Visible : Visibility.Collapsed;
                cell.Link.MaxWidth = w + 4;
                cell.Link.ToolTip = column.LinkTip.Length > 0 ? column.LinkTip : tip;
                cell.LinkText.Text = text;
                cell.LinkText.SetResourceReference(TextBlock.FontFamilyProperty, column.Mono ? "MonoFont" : "UiFont");
            }

            // 字：數字靠右；數字與代碼用等寬字，「—」用介面字（各欄的「—」才一樣長）；顏色、粗細照那一列
            cell.Plain!.Visibility = link ? Visibility.Collapsed : Visibility.Visible;
            // 不是數字、超過 16 個字的：最後 6 個字另外一段、一直留著，前面那一段放不下才省略；交界的空白照樣留著
            var (headText, tailText) = Split(text, !column.Number);
            cell.Text!.Text = headText;
            cell.Tail!.Text = tailText;
            cell.Words!.HorizontalAlignment = column.Number ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            cell.Text.TextAlignment = column.Number ? TextAlignment.Right : TextAlignment.Left;
            cell.Words.SetResourceReference(TextElement.FontFamilyProperty, mono ? "MonoFont" : "UiFont");
            cell.Words.SetValue(TextElement.FontWeightProperty, Read(item, column.BoldPath) is true ? FontWeights.SemiBold : FontWeights.Normal);
            cell.Words.ToolTip = tip == "—" ? null : tip;
            Paint(cell.Words, TextElement.ForegroundProperty, Read(item, column.InkPath));
            new[] { cell.Words }.Where(_ => off).ToList().ForEach(one => one.SetResourceReference(TextElement.ForegroundProperty, "TextFaint"));

            // 進度條：有值才畫
            var pct = Read(item, column.BarPath) is { } p && double.TryParse(Convert.ToString(p, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? Math.Max(0, Math.Min(100, n)) : (double?)null;
            cell.Track!.Visibility = pct is null ? Visibility.Collapsed : Visibility.Visible;
            cell.Fill!.Width = 64 * (pct ?? 0) / 100;
        }
    }

    /// <summary>每一欄剛好放得下的寬：表頭（排序箭頭、取消凍結鈕也算）和每一列裡最長的那一格；最窄 40</summary>
    /// <param name="column">那一欄</param>
    private double Widest(TableColumn column)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var mono = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("Consolas");
        var measured = new Dictionary<(string, bool, bool), double>();
        double Measure(string text, bool fixedWidth, bool bold)
        {
            if (!measured.TryGetValue((text, fixedWidth, bold), out var width))
            {
                width = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(fixedWidth ? mono : FontFamily, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                    FontSize, Brushes.Black, dpi).WidthIncludingTrailingWhitespace;
                measured[(text, fixedWidth, bold)] = width;
            }

            return width;
        }

        var heading = column.Header + (onKey == column.Id ? " ↓" : string.Empty);
        var widest = Measure(heading, false, false) + 12 + (stuck.Contains(column.Id) ? 20 : 0);

        foreach (var item in rows)
        {
            var text = Text(Read(item, column.Path));
            var width = column.Edit ? Measure(text, column.Mono || column.Number, false) + 12
                : column.BarPath.Length > 0 && Read(item, column.BarPath) is not null ? 72 + Measure(text, false, false)
                : column.Link && text != "—" ? Measure(text, column.Mono, false) + 8
                : Measure(text, (column.Number || column.Mono) && text != "—", Read(item, column.BoldPath) is true);
            widest = Math.Max(widest, width);
        }

        return Math.Max(40, Math.Ceiling(widest) + 4);
    }

    /// <summary>照現在的順序、顯示、凍結排出每一欄</summary>
    /// <returns>每一欄（含隱藏的）、顯示的欄（凍結的在最前面）、凍結而且顯示的欄</returns>
    private (List<TableColumn> Cols, List<TableColumn> Shown, List<TableColumn> Frozen) Lay()
    {
        var keys = Columns.Select(one => one.Id).Distinct().ToList();
        var saved = order.Where(keys.Contains).Distinct().ToList();
        var all = saved.Concat(keys.Where(one => !saved.Contains(one))).Select(key => Columns.First(one => one.Id == key)).ToList();
        var on = all.Where(one => shownBy.TryGetValue(one.Id, out var seen) ? seen : !one.Hide).ToList();
        var fz = on.Where(one => frozen.Contains(one.Id)).ToList();
        return (all, fz.Concat(on.Where(one => !frozen.Contains(one.Id))).ToList(), fz);
    }

    /// <summary>照現在交進來的開關與值擺工具列：哪幾樣顯示、框裡的字（使用者正在打的不蓋掉）、封存資料夾讀不到那一條、底下那一行</summary>
    private void Barred()
    {
        // 工具列與欄位鈕：有工具列的表欄位鈕收進「工具」選單
        var on = Toolbar;
        Bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Visibility = on ? Visibility.Collapsed : Visibility.Visible;

        // 搜尋：沒有搜尋的表，筆數、工具照樣靠右
        SearchSpot.Visibility = Searchable ? Visibility.Visible : Visibility.Collapsed;
        SearchColumn.Width = Searchable ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SearchColumn.MinWidth = Searchable ? 120 : 0;
        GapColumn.Width = Searchable ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        SearchHint.Text = QueryHint;
        AutomationProperties.SetName(SearchText, QueryLabel.Length > 0 ? QueryLabel : QueryHint);
        Days.Visibility = Dated ? Visibility.Visible : Visibility.Collapsed;
        Days.Margin = new Thickness(Searchable ? 12 : 0, 0, 0, 0);
        Count.Visibility = Counted ? Visibility.Visible : Visibility.Collapsed;

        // 框裡的字照 Model；使用者正在打的那一格字一樣就不動（游標不跳）
        syncing = true;
        new[] { (Box: SearchText, Value: Query ?? string.Empty), (Box: FromText, Value: From ?? string.Empty), (Box: ToText, Value: To ?? string.Empty) }
            .Where(one => one.Box.Text != one.Value)
            .ToList()
            .ForEach(one => one.Box.Text = one.Value);
        syncing = false;

        // 封存資料夾讀不到：最上面那一條，按重試再讀、按關閉收掉
        var archive = Dated ? Archive : null;
        Down.Visibility = archive is { Unreachable: true, Down.Length: > 0 } && !downDropped ? Visibility.Visible : Visibility.Collapsed;
        DownTitle.Text = archive?.Down ?? string.Empty;

        Hinted();
        Noted();
    }

    /// <summary>換了一份封存（重讀過）：讀不到那一條換成另一句時，使用者關掉過的再出現</summary>
    /// <param name="was">原本那一份</param>
    /// <param name="now">新的那一份</param>
    private void Archived(ArchiveRead? was, ArchiveRead? now)
    {
        if ((was?.Down ?? string.Empty) != (now?.Down ?? string.Empty))
        {
            downDropped = false;
        }

        Barred();
    }

    /// <summary>框裡沒有字才寫的範例；清除鈕沒字時按不下</summary>
    private void Hinted()
    {
        SearchHint.Visibility = SearchText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FromHint.Visibility = FromText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ToHint.Visibility = ToText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchClear.IsEnabled = SearchText.Text.Length > 0;
        SearchClear.SetResourceReference(ForegroundProperty, SearchText.Text.Length > 0 ? "TextSecondary" : "TextFaint");
    }

    /// <summary>日期框的框線與工具列底下那一行：日期看不懂（紅字）、範圍裡封存檔不在的月份（灰字）、匯出好了（綠字；沒做成紅字）。有日期或匯出的表這一行一直留著，表格不跳</summary>
    private void Noted()
    {
        // 日期框：看不懂的那一格紅框；結束早於開始，結束那一格紅框
        var from = Day(FromText.Text);
        var to = Day(ToText.Text);
        var fromBad = FromText.Text.Trim().Length > 0 && from is null;
        var toBad = ToText.Text.Trim().Length > 0 && to is null;
        var backwards = from is not null && to is not null && to < from;
        Edge(FromFrame, fromBad);
        Edge(ToFrame, toBad || backwards);

        // 那一行的每一句
        var why = !Dated ? string.Empty
            : fromBad && toBad ? "開始與結束日期看不懂，要寫成 YYYY-MM-DD；這兩格先不篩"
            : fromBad ? "開始日期看不懂，要寫成 YYYY-MM-DD；這一格先不篩"
            : toBad ? "結束日期看不懂，要寫成 YYYY-MM-DD；這一格先不篩"
            : backwards ? "結束日期早於開始日期" : string.Empty;
        var lost = Dated && Archive is { Unreachable: false } archive ? archive.Lost : string.Empty;
        var notes = new[]
            {
                (Text: why, Ink: "Danger"),
                (Text: lost, Ink: "TextMuted"),
                (Text: ExportNote ?? string.Empty, Ink: ExportFailed ? "Danger" : "Success"),
            }
            .Where(one => one.Text.Length > 0)
            .ToList();

        Notes.Children.Clear();
        notes.ForEach(one =>
        {
            var words = new TextBlock { Text = one.Text, Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap, LineHeight = Math.Round(19 * FontSize / 12) };
            words.SetResourceReference(TextBlock.ForegroundProperty, one.Ink);
            AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
            Notes.Children.Add(words);
        });

        var line = Toolbar && (Dated || Exportable);
        Notes.Visibility = line ? Visibility.Visible : Visibility.Collapsed;
        BarRow.Margin = new Thickness(12, 12, 12, line ? 4 : 12);
    }

    /// <summary>選日期那個月的 6 週：選到的那一天實心、今天畫框、別的月份的日子淡一點；封存檔不在的月份不能點，下面寫為什麼</summary>
    private void Month()
    {
        PickerTitle.Text = $"{pickMonth.Year} 年 {pickMonth.Month} 月";
        var chosen = Day(pickKey == "from" ? FromText.Text : ToText.Text);
        var gone = (Archive?.Gone ?? []).ToDictionary(one => one.Month, one => one.Reason);
        var start = pickMonth.AddDays(-(int)pickMonth.DayOfWeek);

        PickerDays.Children.Clear();

        foreach (var day in Enumerable.Range(0, 42).Select(one => start.AddDays(one)))
        {
            var off = gone.ContainsKey(day.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            var picked = chosen == day;
            var today = day == DateTime.Today;
            var words = new TextBlock { Text = $"{day.Day}", TextDecorations = off ? TextDecorations.Strikethrough : null, FontWeight = picked || today ? FontWeights.SemiBold : FontWeights.Normal };
            words.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
            words.SetResourceReference(TextBlock.ForegroundProperty, picked ? "OnAccent" : day.Month == pickMonth.Month && !off ? "TextPrimary" : "TextFaint");
            var one = new Button { Style = (Style)FindResource("TableDay"), Content = words, Tag = day, IsEnabled = !off, BorderBrush = Brushes.Transparent, Background = Brushes.Transparent };
            new[] { picked }.Where(x => x).ToList().ForEach(_ => one.SetResourceReference(BackgroundProperty, "Accent"));
            new[] { today && !picked }.Where(x => x).ToList().ForEach(_ => one.SetResourceReference(BorderBrushProperty, "Accent"));
            AutomationProperties.SetName(one, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (off ? "，封存檔讀不到" : string.Empty));
            one.Click += (_, _) => DayChosen(day);
            PickerDays.Children.Add(one);
        }

        // 翻到的那個月封存檔不在：下面寫為什麼（資料夾讀不到寫紅字）
        var month = pickMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        PickerWhy.Visibility = gone.ContainsKey(month) ? Visibility.Visible : Visibility.Collapsed;
        PickerWhyText.Text = gone.TryGetValue(month, out var reason) ? reason : string.Empty;
        PickerWhyText.SetResourceReference(TextBlock.ForegroundProperty, Archive?.Unreachable == true ? "Danger" : "TextMuted");
    }

    /// <summary>「工具」選單的一項：一列高、名字太長就省略，滑過看全文</summary>
    /// <param name="key">那一項的代碼</param>
    /// <param name="label">寫的字</param>
    /// <param name="enabled">按得下</param>
    private void Row(string key, string label, bool enabled)
    {
        var one = new Button
        {
            Style = (Style)FindResource("TableMenuRow"),
            IsEnabled = enabled,
            ToolTip = label,
            Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(one, label);
        one.Click += (_, _) => MenuPicked(key);
        MenuItems.Children.Add(one);
    }

    /// <summary>整個視窗（裡面那一整塊）在表格裡的座標：左、上、右、下</summary>
    private (double Left, double Top, double Right, double Bottom) Bounds()
    {
        var content = Window.GetWindow(this)?.Content as FrameworkElement;

        if (content is null || !content.IsAncestorOf(Root))
        {
            return (0, 0, Root.ActualWidth, Root.ActualHeight);
        }

        var at = Root.TransformToAncestor(content).Transform(new Point(0, 0));
        return (-at.X, -at.Y, content.ActualWidth - at.X, content.ActualHeight - at.Y);
    }

    /// <summary>日期框的框線：看不懂、結束早於開始是紅的，其他照 SearchFrame（打字時主色）</summary>
    /// <param name="frame">那一格</param>
    /// <param name="bad">紅框</param>
    private static void Edge(Border frame, bool bad)
    {
        if (bad)
        {
            frame.SetResourceReference(Border.BorderBrushProperty, "Danger");
            return;
        }

        frame.ClearValue(Border.BorderBrushProperty);
    }

    /// <summary>日期框的字：YYYY-MM-DD（也收 / 與一位數的月日）換成那一天；空的、看不懂是 null</summary>
    /// <param name="text">框裡的字</param>
    private static DateTime? Day(string text) =>
        DateTime.TryParseExact(text.Trim(), DayForms, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day.Date : null;

    /// <summary>排一次重畫：同一刻變了好幾樣（例：一秒內很多列的值變了）只畫一次</summary>
    private void Queue()
    {
        if (queued)
        {
            return;
        }

        queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            queued = false;
            Order();
            Draw();
        }));
    }

    /// <summary>換聽另一份清單：清單自己增減時重畫</summary>
    /// <param name="was">原本的清單</param>
    /// <param name="now">新的清單</param>
    private void Hooked(object? was, object? now)
    {
        if (hooked is not null)
        {
            hooked.CollectionChanged -= ListChanged;
            hooked = null;
        }

        if (now is INotifyCollectionChanged list && IsLoaded)
        {
            hooked = list;
            hooked.CollectionChanged += ListChanged;
        }

        if (was != now)
        {
            Queue();
        }
    }

    private void ListChanged(object? sender, NotifyCollectionChangedEventArgs e) => Queue();

    private void ItemChanged(object? sender, PropertyChangedEventArgs e) => Queue();

    /// <summary>字級變了（平台放大字）：列高跟著變</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.Property == FontSizeProperty && IsLoaded)
        {
            Queue();
        }
    }

    #endregion

    #region 版面

    /// <summary>把使用者調過的版面寫進 <see cref="Layout"/>，發出 <see cref="LayoutChanged"/></summary>
    private void Commit()
    {
        var text = JsonSerializer.Serialize(new ColumnLayout
        {
            Order = cols.Select(one => one.Id).ToList(),
            Shown = shownBy,
            Frozen = frozen,
            Head = headFrozen,
            Widths = widths,
            Sort = sortKey ?? string.Empty,
            Desc = sortDesc,
        });

        writing = true;
        SetCurrentValue(LayoutProperty, text);
        writing = false;
        LayoutChanged?.Invoke(this, new Act { Text = text });
    }

    /// <summary>工具交回上次存的版面：照它擺；空的或看不懂的回到預設</summary>
    private void Restore()
    {
        if (writing)
        {
            return;
        }

        var saved = new ColumnLayout();

        try
        {
            saved = string.IsNullOrWhiteSpace(Layout) ? saved : JsonSerializer.Deserialize<ColumnLayout>(Layout) ?? saved;
        }
        catch (JsonException error)
        {
            // 看不懂的版面不用，回到預設；原文交出去記進日誌
            Failed?.Invoke(this, error);
        }

        order = saved.Order ?? [];
        shownBy = saved.Shown ?? new();
        frozen = saved.Frozen ?? [];
        headFrozen = saved.Head;
        widths = (saved.Widths ?? new()).Where(one => one.Value > 0).ToDictionary(one => one.Key, one => Math.Max(40, one.Value));
        sortKey = string.IsNullOrEmpty(saved.Sort) ? null : saved.Sort;
        sortDesc = saved.Desc;
        Queue();
    }

    #endregion

    #region 共用的小工具

    /// <summary>lucide 圖示的路徑</summary>
    private static readonly string[] Columns3 = ["M 5,3 L 19,3 A 2,2 0 0 1 21,5 L 21,19 A 2,2 0 0 1 19,21 L 5,21 A 2,2 0 0 1 3,19 L 3,5 A 2,2 0 0 1 5,3 Z", "M9 3v18", "M15 3v18"];

    /// <summary>雪花：只用在凍結一欄（藍色＝凍結中）</summary>
    private static readonly string[] Snowflake = ["M2 12h20", "M12 2v20", "m20 16-4-4 4-4", "m4 8 4 4-4 4", "m16 4-4 4-4-4", "m8 20 4-4 4 4"];

    private static readonly string[] GripIcon =
    [
        "M 8,12 A 1,1 0 1 0 10,12 A 1,1 0 1 0 8,12 Z", "M 8,5 A 1,1 0 1 0 10,5 A 1,1 0 1 0 8,5 Z", "M 8,19 A 1,1 0 1 0 10,19 A 1,1 0 1 0 8,19 Z",
        "M 14,12 A 1,1 0 1 0 16,12 A 1,1 0 1 0 14,12 Z", "M 14,5 A 1,1 0 1 0 16,5 A 1,1 0 1 0 14,5 Z", "M 14,19 A 1,1 0 1 0 16,19 A 1,1 0 1 0 14,19 Z",
    ];

    private static readonly string[] CheckIcon = ["M20 6 9 17l-5-5"];

    private static readonly string[] MinusIcon = ["M6 12h12"];

    /// <summary>每一段路徑只解析一次</summary>
    private static readonly Dictionary<string, Geometry> Shapes = new();

    /// <summary>每一種資料列的每一個屬性只找一次</summary>
    private static readonly Dictionary<(Type, string), PropertyInfo?> Props = new();

    /// <summary>開頭是日期（YYYY-MM-DD）的字：照字比，不當成數字</summary>
    private static readonly Regex DatePrefix = new(@"^\d{4}-\d{2}-\d{2}", RegexOptions.Compiled);

    /// <summary>日期框收得下的寫法：- 或 /，月與日一位數也可以</summary>
    private static readonly string[] DayForms = ["yyyy-M-d", "yyyy/M/d", "yyyy-M/d", "yyyy/M-d"];

    /// <summary>工具列、選單、選日期、封存那一條的圖示</summary>
    private static readonly string[] SearchGlyph = ["m21 21-4.34-4.34", "M 3.0,11.0 A 8.0,8.0 0 0 1 19.0,11.0 A 8.0,8.0 0 0 1 3.0,11.0 Z"];

    private static readonly string[] CloseGlyph = ["M18 6 6 18", "m6 6 12 12"];

    private static readonly string[] CalendarGlyph = ["M8 2v4", "M16 2v4", "M 5,4 L 19,4 A 2,2 0 0 1 21,6 L 21,20 A 2,2 0 0 1 19,22 L 5,22 A 2,2 0 0 1 3,20 L 3,6 A 2,2 0 0 1 5,4 Z", "M3 10h18"];

    private static readonly string[] ChevronDown = ["m6 9 6 6 6-6"];

    private static readonly string[] ChevronLeft = ["m15 18-6-6 6-6"];

    private static readonly string[] ChevronRight = ["m9 18 6-6-6-6"];

    private static readonly string[] TriangleGlyph = ["m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3", "M12 9v4", "M12 17h.01"];

    /// <summary>開頭的數字（逗號已拿掉）</summary>
    private static readonly Regex Leading = new(@"^-?\d+(\.\d+)?", RegexOptions.Compiled);

    /// <summary>畫一個 lucide 圖示：24×24 的線條縮到指定大小，顏色跟著字色</summary>
    private static Viewbox Icon(double size, string[] paths)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };

        foreach (var data in paths)
        {
            if (!Shapes.TryGetValue(data, out var shape))
            {
                shape = Geometry.Parse(data);
                shape.Freeze();
                Shapes[data] = shape;
            }

            var glyph = new Glyph { Data = shape, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self });
            canvas.Children.Add(glyph);
        }

        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    /// <summary>圖示換成平台的某一個顏色</summary>
    private static Viewbox Tinted(Viewbox icon, string ink)
    {
        icon.SetResourceReference(TextElement.ForegroundProperty, ink);
        return icon;
    }

    /// <summary>一條細線（表頭與每一列底下）</summary>
    private static Border Line(VerticalAlignment at)
    {
        var line = new Border { Height = 1, VerticalAlignment = at };
        line.SetResourceReference(Border.BackgroundProperty, "HairLine");
        return line;
    }

    /// <summary>色碼換成顏色</summary>
    private static SolidColorBrush Paint(string code)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(code));
        brush.Freeze();
        return brush;
    }

    /// <summary>上色：Brush、Color、色碼字串、或平台的顏色名稱；沒有值就跟著外面</summary>
    private static void Paint(FrameworkElement target, DependencyProperty property, object? ink)
    {
        switch (ink)
        {
            case Brush brush:
                target.SetValue(property, brush);
                break;
            case Color color:
                target.SetValue(property, new SolidColorBrush(color));
                break;
            case string { Length: > 0 } code when code.StartsWith("#", StringComparison.Ordinal):
                target.SetValue(property, Paint(code));
                break;
            case string { Length: > 0 } key:
                target.SetResourceReference(property, key);
                break;
            default:
                target.ClearValue(property);
                break;
        }
    }

    /// <summary>讀資料列的一個屬性：用點一段一段往下取；中間是 null 或沒有這個屬性就是沒有值</summary>
    private static object? Read(object? item, string path) =>
        path.Length == 0 ? null : path.Split('.').Aggregate(item, (at, name) => at is null ? null : Prop(at.GetType(), name)?.GetValue(at));

    /// <summary>寫回資料列的一個屬性：寫不進去（唯讀、型別換不過去）就不寫</summary>
    private static void Write(object item, string path, object? value)
    {
        var names = path.Split('.');
        var owner = names.Length == 1 ? item : Read(item, string.Join(".", names.Take(names.Length - 1)));
        var prop = owner is null ? null : Prop(owner.GetType(), names[^1]);

        if (owner is null || prop is not { CanWrite: true })
        {
            return;
        }

        // 打的字換不成那一個型別：不寫，畫面照 Edited 自己處理
        var type = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        var converter = TypeDescriptor.GetConverter(type);

        if (value is null || type.IsInstanceOfType(value))
        {
            prop.SetValue(owner, value);
        }
        else if (converter.CanConvertFrom(value.GetType()) && converter.IsValid(value))
        {
            prop.SetValue(owner, converter.ConvertFrom(null, CultureInfo.CurrentCulture, value));
        }
    }

    private static PropertyInfo? Prop(Type type, string name)
    {
        if (!Props.TryGetValue((type, name), out var prop))
        {
            prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            Props[(type, name)] = prop is not null && prop.GetIndexParameters().Length == 0 ? prop : null;
        }

        return Props[(type, name)];
    }

    /// <summary>長名稱拆成兩段：不是數字、超過 16 個字的，最後 6 個字另外一段（照字算，不拆開一個字）；交界的空白換成不斷行空白才不會被吃掉；其他的整段在前面、後段是空的</summary>
    /// <param name=text>格子上的字</param>
    /// <param name=cut>可以拆（不是數字欄）</param>
    private static (string Head, string Tail) Split(string text, bool cut)
    {
        var runes = text.EnumerateRunes().Select(one => one.ToString()).ToList();

        if (!cut || runes.Count <= 16)
        {
            return (text, string.Empty);
        }

        var head = string.Concat(runes.Take(runes.Count - 6));
        var tail = string.Concat(runes.Skip(runes.Count - 6));
        var keep = (string part, bool end) => end
            ? part.TrimEnd(' ') + new string(' ', part.Length - part.TrimEnd(' ').Length)
            : new string(' ', part.Length - part.TrimStart(' ').Length) + part.TrimStart(' ');
        return (keep(head, true), keep(tail, false));
    }

    /// <summary>格子上的字：沒有值或空白寫「—」</summary>
    private static string Text(object? value) =>
        value switch
        {
            null => "—",
            string s => string.IsNullOrWhiteSpace(s) ? "—" : s,
            IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
            _ => value.ToString() is { Length: > 0 } s ? s : "—",
        };

    /// <summary>排序用的值：數字、時間換成數字；格子上的字開頭是數字的照數字（逗號不算）；「—」或空白是 null（排在最後）</summary>
    private static object? Rank(object? value) =>
        value switch
        {
            null => null,
            DateTime t => (double)t.Ticks,
            DateTimeOffset t => (double)t.UtcTicks,
            TimeSpan t => (double)t.Ticks,
            bool b => b ? 1.0 : 0.0,
            string s when s.Trim() is var t && (t.Length == 0 || t == "—") => null,
            string s when DatePrefix.IsMatch(s.Trim()) => s.Trim(),
            string s when Leading.Match(s.Trim().Replace(",", string.Empty)) is { Success: true } m => double.Parse(m.Value, CultureInfo.InvariantCulture),
            string s => s.Trim(),
            IConvertible c when c is not DBNull => c.ToDouble(CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };

    /// <summary>欄給的排序值（SortPath）：字照原樣比（例：補好零的位址、時間），空的排在最後；數字、時間照 Rank</summary>
    private static object? Given(object? value) =>
        value switch
        {
            string s => s.Trim().Length == 0 ? null : s.Trim(),
            _ => Rank(value),
        };

    /// <summary>從一份順序裡把一欄搬到另一欄的位置（往後拖放在它後面，往前拖放在它前面）</summary>
    private static List<string> Moved(List<string> keys, string from, string to)
    {
        var next = keys.Where(one => one != from).ToList();
        next.Insert(next.IndexOf(to) + (keys.IndexOf(from) < keys.IndexOf(to) ? 1 : 0), from);
        return next;
    }

    #endregion

    #region 模型

    /// <summary>表格發出的一件事</summary>
    public class Act : EventArgs
    {
        /// <summary>哪一列（資料列本身）；整張表的事（全選、版面、排序）是 null</summary>
        public object? Item { get; init; }

        /// <summary>哪一欄的代碼</summary>
        public string Key { get; init; } = string.Empty;

        /// <summary>打的字、連結上的字、新的版面</summary>
        public string Text { get; init; } = string.Empty;

        /// <summary>排序是不是大到小</summary>
        public bool Descending { get; init; }

        /// <summary>工具列的開始日期框現在的字（原樣）</summary>
        public string From { get; init; } = string.Empty;

        /// <summary>工具列的結束日期框現在的字（原樣）</summary>
        public string To { get; init; } = string.Empty;

        /// <summary>匯出：畫面上列著的每一列，照畫面上的先後</summary>
        public List<object> Rows { get; init; } = [];
    }

    /// <summary>使用者調過的版面：存成 <see cref="Layout"/> 的那一段 JSON</summary>
    public class ColumnLayout
    {
        /// <summary>欄的順序（欄的代碼）</summary>
        public List<string> Order { get; set; } = [];

        /// <summary>使用者勾過的顯示（true）或隱藏（false）；沒勾過的照欄的 Hide</summary>
        public Dictionary<string, bool> Shown { get; set; } = new();

        /// <summary>凍結的欄</summary>
        public List<string> Frozen { get; set; } = [];

        /// <summary>凍結標題列</summary>
        public bool Head { get; set; } = true;

        /// <summary>使用者調過的寬</summary>
        public Dictionary<string, double> Widths { get; set; } = new();

        /// <summary>使用者按過的表頭；沒按過是空字串</summary>
        public string Sort { get; set; } = string.Empty;

        /// <summary>那一欄是不是大到小</summary>
        public bool Desc { get; set; }
    }

    /// <summary>畫在表格上的一列：捲到看得到才建，捲走了留著給下一列用</summary>
    private class RowView
    {
        /// <summary>整列：底色、字色</summary>
        public Grid Root { get; } = new();

        /// <summary>跟著左右捲的格子</summary>
        public Canvas Moving { get; } = new();

        /// <summary>左右捲時留在左邊的那一塊：勾選框與凍結的格子</summary>
        public Canvas Still { get; } = new();

        /// <summary>最後一欄凍結的右邊那一條線</summary>
        public Border Edge { get; } = new();

        /// <summary>選到時左邊那一條主色</summary>
        public Border Bar { get; } = new();

        /// <summary>有勾選框的表用鍵盤移到這一列時，裡面一圈主色框線</summary>
        public Border Ring { get; } = new();

        public Button? Check { get; set; }

        public List<CellView> Cells { get; } = [];

        /// <summary>現在畫的是哪一列資料</summary>
        public object? Item { get; set; }
    }

    /// <summary>一列裡的一格</summary>
    private class CellView
    {
        public TableColumn Column { get; set; } = new();

        /// <summary>這一格的範圍（寬就是欄寬）</summary>
        public Border Box { get; set; } = new();

        /// <summary>進度條＋字</summary>
        public DockPanel? Plain { get; set; }

        public TextBlock? Text { get; set; }

        /// <summary>長名稱最後那幾個字（一直留著）</summary>
        public TextBlock? Tail { get; set; }

        /// <summary>前段與最後那幾個字接在一起的那一塊</summary>
        public Grid? Words { get; set; }

        public Border? Track { get; set; }

        public Border? Fill { get; set; }

        public Button? Link { get; set; }

        public TextBlock? LinkText { get; set; }

        public TextBox? Edit { get; set; }

        /// <summary>秘密的格子（密碼框）</summary>
        public PasswordBox? Pass { get; set; }

        /// <summary>秘密的格子點進去之後打過字</summary>
        public bool Typed { get; set; }

        /// <summary>程式正在換秘密的格子裡的字（不算使用者打的）</summary>
        public bool Setting { get; set; }

        /// <summary>開始打字前的字：Esc 還原成它，沒改就不發 Edited</summary>
        public string Was { get; set; } = string.Empty;
    }

    #endregion
}
