using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HelixStudio.Contract;
using HelixStudio.Core;
using HelixStudio.Store;
using Models.HelixStudio;

namespace HelixStudio.Logic;

/// <summary>日誌這個主題的邏輯：使用者的一個動作一支方法，查、攤、寫回依序寫在裡面</summary>
/// <remarks>
/// 查與寫交給 LogStore（封存的月份它交給平台的封存，跟工具用的是同一份 <see cref="IArchiveReader"/>），自己不碰資料庫與檔案。
/// 事件名、訊息、輸入、花多久、時間的字、離現在多久、顏色、複製的那一段、篩過幾筆、沒有一筆時寫什麼、先後都是 vw_event_log 算好的；讀不到的封存月份怎麼寫是 vw_archive 算好的。
/// 這裡只把列攤成畫面要的形狀、把匯出的表照畫面的欄排好、接上這台電腦的資訊；欄名、顏色寫在日誌頁的 XAML，CSV 的寫法在 LogStore。
/// </remarks>
public class LogLogic(LogStore store)
{
    #region 日誌

    /// <summary>打開日誌、搜尋、改日期範圍、排序、選一筆、複製：照現在的搜尋字、日期與排法查一次（日期範圍涵蓋到封存過的月份就連封存檔一起讀），攤成這一頁</summary>
    /// <param name="query">搜尋框打的字</param>
    /// <param name="from">開始日期框裡的字：YYYY-MM-DD，也收 / 與一位數的月日；空的不限</param>
    /// <param name="to">結束日期框裡的字；空的不限</param>
    /// <param name="picked">選中那一筆的 row_key；還沒選過是空字串</param>
    /// <param name="copied">選中那一筆剛被複製</param>
    /// <param name="layout">表格上次調過的版面（照哪一欄排也在裡面）；沒調過是空字串</param>
    /// <param name="exported">上一次匯出的結果；改了搜尋或日期、還沒匯出過是 null。有匯出結果時表格只列匯出的那幾筆（之後才發生的，例：這一次「匯出日誌」的紀錄，不在畫面上），「N 筆」跟「已匯出 N 筆」對得上</param>
    public LogView Log(string query, string from, string to, string picked, bool copied, string layout, Answer? exported)
    {
        // 日期框的字：看得懂才拿來篩，看不懂的那一邊先不篩（框線轉紅、原因由表格的工具列寫）
        var start = new[] { from.Trim() }.Where(one => DateOnly.TryParseExact(one, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).Select(one => (DateOnly?)DateOnly.ParseExact(one, Days, CultureInfo.InvariantCulture)).FirstOrDefault();
        var end = new[] { to.Trim() }.Where(one => DateOnly.TryParseExact(one, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).Select(one => (DateOnly?)DateOnly.ParseExact(one, Days, CultureInfo.InvariantCulture)).FirstOrDefault();

        // 照哪一欄排：表格交出來的版面；那一欄藏起來了、沒排過，就是預設的時間新的在前
        var arranged = new[] { layout }.Where(one => one.Trim().StartsWith("{", StringComparison.Ordinal)).Select(one => JsonSerializer.Deserialize<Table.ColumnLayout>(one)).OfType<Table.ColumnLayout>().FirstOrDefault() ?? new Table.ColumnLayout { Sort = "at", Desc = true };
        var keyed = Sorts.ContainsKey(arranged.Sort) && arranged.Shown.GetValueOrDefault(arranged.Sort, !Hidden.Contains(arranged.Sort));
        var sort = keyed ? arranged.Sort : "at";
        var desc = keyed ? arranged.Desc : true;

        // 日期範圍涵蓋到的封存月份：讀得到的檔讀出來交給資料庫，讀不到的月份照實寫
        var archived = store.QueryArchive(Records, start, end);

        // 總數與篩過的每一筆，照畫面的排法
        var rows = store.QueryItems(query, start, end, archived, Sorts[sort], desc, exported?.keys);
        var total = rows.Where(row => row.type == "total").DefaultIfEmpty(new vw_event_log { event_count = 0, shown_count = 0, none_text = "還沒有發生過任何事", tools_text = "—" }).First();
        var events = rows.Where(row => row.type == "event").ToList();

        // 選中的那一筆：選過的還在就留著，沒選過是一打開先看的那一筆，都不在就是清單第一筆
        var chosen = events.Where(row => row.row_key == picked)
            .Concat(events.Where(row => picked.Length == 0 && row.first_pick == true))
            .Concat(events)
            .FirstOrDefault();

        // 匯出的範圍與建議的檔名：日期照看得懂的那幾邊
        var range = start is null && end is null
            ? "全部"
            : $"{Day(start, "最早")}{(start == end ? string.Empty : $" ～ {Day(end, "現在")}")}";

        // 表格的每一列
        var list = events.Select(row => new RowItem
            {
                row_key = $"{row.row_key}",
                created_text = $"{row.created_text}",
                ago_text = $"{row.ago_text}",
                event_name = $"{row.event_name}",
                failed = row.failed == true,
                ink = $"{row.ink}",
                tool_name = $"{row.tool_name}",
                account = $"{row.account}",
                function_name = $"{row.function_name}",
                message = $"{row.message}",
            }).ToList();

        return new LogView
        {
            query = query,
            event_count = total.event_count ?? 0,
            shown_count = total.shown_count ?? 0,
            rows = list,
            picked = $"{chosen?.row_key}",
            selected = list.FirstOrDefault(one => one.row_key == chosen?.row_key),
            sort_key = sort,
            sort_desc = desc,
            archive = archived,
            none_text = $"{total.none_text}",
            from_text = from,
            to_text = to,
            layout = layout,
            from_day = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            to_day = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            range_text = range,
            export_name = $"HelixStudio 日誌 {range.Replace(" ～ ", "～")}.csv",
            exported = exported,
            export_failed = exported?.kind == "error",

            // 右邊：選中那一筆；一筆都沒有是 null，XAML 每一格寫破折號
            pick = new[] { chosen }.OfType<vw_event_log>().Select(row => new PickView
            {
                event_name = $"{row.event_name}",
                failed = row.failed == true,
                at_text = $"{row.created_text} · {row.ago_text}",
                tool_name = $"{row.tool_name}",
                account = $"{row.account}",
                function_name = $"{row.function_name}",
                input_text = $"{row.input_text}",
                message = $"{row.message}",
                stack_trace = $"{row.stack_trace}",
                copy_text = $"{row.copy_text}",
                copied = copied && row.row_key == picked,
            }).FirstOrDefault(),
        };
    }

    /// <summary>匯出：跟 Bootstrap DataTables 的匯出一樣，畫面上篩出什麼就匯出什麼（搜尋、日期範圍、排法照畫面），寫成一張表（CSV）：
    /// 最上面一小段是範圍、筆數、讀不到的封存月份、匯出時間、這台電腦、Windows、HelixStudio 與資料庫結構的版本、每一支工具的版本（項目、內容兩欄），空一列，接著表頭與一筆一列</summary>
    /// <param name="view">畫面現在那一份（搜尋字、日期、排法、範圍都照它）</param>
    /// <param name="columns">表的每一欄，照畫面上的順序：表格顯示的欄，再接表格上沒有的帳號、方法、輸入、呼叫堆疊</param>
    /// <param name="path">另存新檔選的位置</param>
    public Answer Export(LogView view, List<ExportColumn> columns, string path)
    {
        // 畫面上那一份：跟畫面同一個查法、同一個排法
        var start = view.from_day.Length > 0 ? DateOnly.ParseExact(view.from_day, "yyyy-MM-dd", CultureInfo.InvariantCulture) : (DateOnly?)null;
        var end = view.to_day.Length > 0 ? DateOnly.ParseExact(view.to_day, "yyyy-MM-dd", CultureInfo.InvariantCulture) : (DateOnly?)null;
        var archived = store.QueryArchive(Records, start, end);
        // 只寫畫面上列著的那幾筆：按下匯出之後才發生的（例：這一次「匯出日誌 · 開始」）不在畫面上，也不寫進去
        var shown = view.rows.Select(one => one.row_key).ToList();
        var rows = store.QueryItems(view.query, start, end, archived, Sorts[view.sort_key], view.sort_desc, shown);
        var total = rows.Where(row => row.type == "total").DefaultIfEmpty(new vw_event_log { shown_count = 0, tools_text = "—" }).First();
        var events = rows.Where(row => row.type == "event").ToList();
        var device = store.QueryDevice();

        // 最上面一小段：這台電腦的資訊（項目、內容），維護的人不用再回頭問
        var head = new List<List<string>> { new() { "HelixStudio 日誌" }, new() { "範圍", view.range_text } }
            .Concat(new[] { view.query.Trim() }.Where(one => one.Length > 0).Select(one => new List<string> { "搜尋", one }))
            .Concat([new() { "筆數", $"{total.shown_count ?? 0}" }])
            .Concat(new[] { archived.Lost }.Where(one => one.Length > 0).Select(one => new List<string> { "封存", one }))
            .Concat(
            [
                new() { "匯出時間", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) },
                new() { "電腦", device.Host },
                new() { "Windows", device.Windows },
                new() { "HelixStudio", device.Client },
                new() { "資料庫結構", device.Schema },
                new() { "工具", $"{total.tools_text}" },
            ]);

        // 空一列，接著表頭與一筆一列：每一格照那一欄取 vw_event_log 寫好的字（沒有值是破折號）
        var table = new[] { columns.Select(one => one.header).ToList() }
            .Concat(events.Select(row => columns.Select(one => Cells.TryGetValue(one.key, out var cell) ? cell(row) : "—").ToList()));
        var sheet = head.Concat([[]]).Concat(table).ToList();

        // 寫進選的位置；寫不進去（沒有權限、檔被別的程式開著）回原因，錯誤原文帶回去由匯出這個動作連整條呼叫堆疊記進日誌
        var faults = new List<Exception>();

        try
        {
            store.InsertSheet(path, sheet);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            faults.Add(error);
        }

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = $"沒有匯出：{one.Message}", faults = faults })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"已匯出 {total.shown_count ?? 0} 筆：{System.IO.Path.GetFileName(path)}", keys = [.. events.Select(row => $"{row.row_key}")] })
            .First();
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>使用者的一個動作開始（工具或平台自己）：記一筆 start，哪一支工具、哪一個動作、哪一支方法、這一次的輸入；回那一筆的流水號</summary>
    /// <param name="toolNo">哪一支工具；平台自己是空字串</param>
    /// <param name="action">這個動作叫什麼</param>
    /// <param name="method">由哪一支方法處理</param>
    /// <param name="input">這一次用了什麼值</param>
    public int Start(string toolNo, string action, string method, IReadOnlyList<(string Name, string Value)> input)
    {
        var now = DateTime.UtcNow;
        var row = new event_log
        {
            type = "start",
            account = store.QueryAccount(),
            tool_no = toolNo.Length > 0 ? toolNo : null,
            action = Clip(action, 50),
            function_name = Clip(method, 2047),
            input = Input(input),
            created_at = now,
            updated_at = now,
        };

        store.InsertEventLogList([row]);

        return row.id;
    }

    /// <summary>那個動作做完：記一筆 success 或 failure（沒做成的原因寫在訊息），帶著同樣的工具、動作、方法與輸入；花多久由 vw_event_log 從開始那一筆算</summary>
    /// <param name="startId">開始那一筆的流水號；沒寫進去是 0</param>
    /// <param name="toolNo">哪一支工具</param>
    /// <param name="action">這個動作叫什麼</param>
    /// <param name="method">由哪一支方法處理</param>
    /// <param name="input">這一次用了什麼值</param>
    /// <param name="ok">做成了</param>
    /// <param name="reason">沒做成的原因；做成了、做到一半出錯（原文在錯誤那一筆）是空字串</param>
    public Answer Finish(int startId, string toolNo, string action, string method, IReadOnlyList<(string Name, string Value)> input, bool ok, string reason)
    {
        var now = DateTime.UtcNow;

        store.InsertEventLogList([new event_log
        {
            type = ok ? "success" : "failure",
            account = store.QueryAccount(),
            tool_no = toolNo.Length > 0 ? toolNo : null,
            action = Clip(action, 50),
            function_name = Clip(method, 2047),
            input = Input(input),
            start_id = startId > 0 ? startId : null,
            message = reason.Length > 0 ? reason : null,
            created_at = now,
            updated_at = now,
        }]);

        return new Answer { kind = "success", message = string.Empty };
    }

    /// <summary>一個錯誤：記一筆 error，原文、整條例外鏈、誰；在動作裡出的錯連同那個動作的工具、方法與輸入一起記，並標成記過了（平台接住時不再記）</summary>
    /// <param name="error">那一個錯誤</param>
    /// <param name="run">在哪一個動作裡出的錯；沒人接住的錯誤是 null（方法照例外的 TargetSite）</param>
    public Answer Fail(Exception error, ActionRun? run)
    {
        var site = error.TargetSite;
        var now = DateTime.UtcNow;

        var row = new event_log
        {
            type = "error",
            account = store.QueryAccount(),
            tool_no = run is not null && run.tool_no.Length > 0 ? run.tool_no : null,
            action = run is not null ? Clip(run.action, 50) : null,
            function_name = Clip(run is not null ? run.method : $"{site?.DeclaringType?.Name}.{site?.Name}", 2047),
            input = run is not null ? Input(run.input) : null,
            start_id = run is not null && run.start_id > 0 ? run.start_id : null,
            message = error.Message,
            // 整條例外鏈：包在 TargetInvocationException 這類外層裡的真正原因也記下來
            stack_trace = error.ToString(),
            created_at = now,
            updated_at = now,
        };

        store.InsertEventLogList([row]);

        // 記下的是哪一筆：頂端出錯那一條按「看日誌」選到它
        error.Data[Row] = $"event_log:{row.id}";

        // 在動作裡記過了：再往外丟到平台接住時不再記一次
        new[] { run }.OfType<ActionRun>().ToList().ForEach(_ => error.Data[Mark] = true);

        return new Answer { kind = "success", message = string.Empty };
    }

    /// <summary>畫面沒有回應：看門狗看到畫面執行緒一直忙超過 5 秒，記一筆 hang，原文是那一刻 HelixStudio 自己的狀況，方法是畫面執行緒正在做的那一件</summary>
    /// <param name="stall">卡住那一刻的狀況</param>
    public Answer Hang(Watchdog.Stall stall)
    {
        var now = DateTime.UtcNow;

        store.InsertEventLogList([new event_log
        {
            type = "hang",
            account = store.QueryAccount(),
            function_name = stall.Method.Length > 0 ? Clip(stall.Method, 2047) : null,
            message = string.Create(CultureInfo.InvariantCulture,
                $"畫面 {stall.Seconds:0} 秒沒有回應：CPU {stall.Cpu:0.0}%、私人記憶體 {stall.PrivateBytes / 1024 / 1024:#,0} MB、控制代碼 {stall.Handles:#,0}、執行緒 {stall.Threads:#,0}、GDI 物件 {stall.Gdi:#,0}、USER 物件 {stall.User:#,0}；這段時間畫面執行緒做了 {stall.Operations:#,0} 件，卡住時正在做的那一件優先順序是 {stall.Priority}"),
            created_at = now,
            updated_at = now,
        }]);

        return new Answer { kind = "success", message = string.Empty };
    }

    /// <summary>這個錯誤記在日誌的哪一筆（event_log:流水號）；還沒記過是空字串</summary>
    /// <param name="error">那一個錯誤</param>
    public static string RowOf(Exception error) =>
        $"{error.Data[Row]}";

    /// <summary>這個錯誤已經在動作裡記過了</summary>
    /// <param name="error">那一個錯誤</param>
    public static bool Logged(Exception error) =>
        error.Data.Contains(Mark);

    #endregion

    #region 對照

    /// <summary>日期框收得下的寫法：- 或 /，月與日一位數也可以</summary>
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d", "yyyy-M/d", "yyyy/M-d"];

    /// <summary>日誌這一張紀錄表的名稱：封存檔裡照它找</summary>
    private const string Records = "event_log";

    /// <summary>日誌頁每一欄照 vw_event_log 的哪一欄排（欄的代碼照 LogPanel.xaml）；訊息不排序</summary>
    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["at"] = "created_at",
        ["type"] = "event_name",
        ["tool"] = "tool_name",
        ["who"] = "account",
        ["fn"] = "function_name",
    };

    /// <summary>匯出的表每一欄（欄的代碼照 LogPanel.xaml 的表格與 Detail）取 vw_event_log 的哪一個字</summary>
    private static readonly Dictionary<string, Func<vw_event_log, string>> Cells = new()
    {
        ["at"] = row => $"{row.created_text}",
        ["type"] = row => $"{row.event_name}",
        ["tool"] = row => $"{row.tool_name}",
        ["who"] = row => $"{row.account}",
        ["fn"] = row => $"{row.function_name}",
        ["message"] = row => $"{row.message}",
        ["input"] = row => $"{row.input_text}",
        ["stack"] = row => $"{row.stack_trace}",
    };

    /// <summary>日誌頁一開始藏起來的欄（照 LogPanel.xaml 的 Hide）：照它排、又沒在欄位面板打開時，回到預設的排法</summary>
    private static readonly string[] Hidden = ["fn"];

    /// <summary>標在例外上、表示在動作裡記過了的那一格</summary>
    private const string Mark = "HelixStudio.Logged";

    /// <summary>標在例外上、記在日誌哪一筆的那一格</summary>
    private const string Row = "HelixStudio.Row";

    /// <summary>日期寫成 YYYY-MM-DD；不限的那一邊寫給的字</summary>
    /// <param name="day">那一天；不限是 null</param>
    /// <param name="open">不限時寫什麼</param>
    private static string Day(DateOnly? day, string open) =>
        day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? open;

    /// <summary>超過欄位長度的字截掉</summary>
    /// <param name="text">那一段字</param>
    /// <param name="length">欄位最長多少字</param>
    private static string Clip(string text, int length) =>
        text.Length > length ? text[..length] : text;

    /// <summary>輸入寫成 event_log.input 的 JSON：一項一個元素（name、value），照給的順序；沒有是 null</summary>
    /// <param name="input">這一次用了什麼值</param>
    private static string? Input(IReadOnlyList<(string Name, string Value)> input) =>
        input.Count == 0 ? null : JsonSerializer.Serialize(input.Select(one => new InputItem { name = one.Name, value = one.Value }));

    #endregion

    #region 模型

    /// <summary>日誌這一頁</summary>
    public class LogView
    {
        /// <summary>搜尋框現在的字</summary>
        [StringLength(100)]
        public string query { get; set; } = string.Empty;

        /// <summary>全部幾筆（含這一次讀到的封存列）：一筆都沒有時表格寫「還沒有發生過任何事」</summary>
        public int event_count { get; set; }

        /// <summary>搜尋與日期篩過幾筆：表格的「N 筆」照它寫（vw_event_log 數好的）</summary>
        public int shown_count { get; set; }

        /// <summary>搜尋與日期篩過的每一筆，照畫面的排法；「N 筆」數它</summary>
        public List<RowItem> rows { get; set; } = [];

        /// <summary>選中那一筆的 row_key；一筆都沒有是空字串</summary>
        [StringLength(20)]
        public string picked { get; set; } = string.Empty;

        /// <summary>選中的那一列：表格落在它上面；一筆都沒有是 null</summary>
        public RowItem? selected { get; set; }

        /// <summary>照哪一欄排（欄的代碼）：表頭的箭頭；列的先後由資料庫照它排好</summary>
        [StringLength(10)]
        public string sort_key { get; set; } = "at";

        /// <summary>大到小（新的在前）</summary>
        public bool sort_desc { get; set; } = true;

        /// <summary>日期範圍涵蓋到的封存（vw_archive 寫好的）：表格照它在工具列底下寫讀不到的月份、資料夾讀不到時最上面畫一條、選日期裡讀不到的月份不能點</summary>
        public ArchiveRead? archive { get; set; }

        /// <summary>表格沒有列時那一行：還沒有發生過任何事，或沒有符合的紀錄</summary>
        public string none_text { get; set; } = string.Empty;

        /// <summary>開始日期看得懂時的 YYYY-MM-DD：匯出照它</summary>
        [StringLength(10)]
        public string from_day { get; set; } = string.Empty;

        /// <summary>結束日期看得懂時的 YYYY-MM-DD</summary>
        [StringLength(10)]
        public string to_day { get; set; } = string.Empty;

        /// <summary>右邊選中那一筆；一筆都沒有是 null（XAML 每一格寫破折號）</summary>
        public PickView? pick { get; set; }

        /// <summary>開始日期框裡打的字，原樣帶回去</summary>
        [StringLength(10)]
        public string from_text { get; set; } = string.Empty;

        /// <summary>結束日期框裡打的字，原樣帶回去</summary>
        [StringLength(10)]
        public string to_text { get; set; } = string.Empty;

        /// <summary>表格上次調過的版面；沒調過是空字串（表格照預設）</summary>
        public string layout { get; set; } = string.Empty;

        /// <summary>匯出的範圍：全部、某一天，或「開始 ～ 結束」（不限的那一邊寫最早、現在）</summary>
        [StringLength(30)]
        public string range_text { get; set; } = string.Empty;

        /// <summary>另存新檔先帶好的檔名（例：HelixStudio 日誌 2026-10-15.csv）</summary>
        [StringLength(60)]
        public string export_name { get; set; } = string.Empty;

        /// <summary>匯出完寫在工具列底下的那一句：「已匯出 N 筆：檔名」，寫不進去是原因；改了搜尋或日期、還沒匯出過是 null</summary>
        public Answer? exported { get; set; }

        /// <summary>匯出沒做成：那一句寫紅字</summary>
        public bool export_failed { get; set; }
    }

    /// <summary>匯出的表的一欄：照畫面上的順序交進來</summary>
    public class ExportColumn
    {
        /// <summary>欄的代碼（照 LogPanel.xaml）：取哪一個字照它</summary>
        [StringLength(10)]
        public string key { get; set; } = string.Empty;

        /// <summary>表頭寫什麼：畫面上那一欄的字</summary>
        [StringLength(10)]
        public string header { get; set; } = string.Empty;
    }

    /// <summary>表格上的一列</summary>
    public class RowItem
    {
        /// <summary>哪一張表的哪一列</summary>
        [StringLength(20)]
        public string row_key { get; set; } = string.Empty;

        /// <summary>發生的時刻</summary>
        [StringLength(19)]
        public string created_text { get; set; } = string.Empty;

        /// <summary>離現在多久：時間那一格滑過看</summary>
        [StringLength(20)]
        public string ago_text { get; set; } = string.Empty;

        /// <summary>事件</summary>
        [StringLength(10)]
        public string event_name { get; set; } = string.Empty;

        /// <summary>錯誤或安裝失敗</summary>
        public bool failed { get; set; }

        /// <summary>事件那一格的字色：錯誤、安裝失敗、畫面沒有回應是平台的 Danger，其餘跟著那一列（共用表格的 InkPath）</summary>
        [StringLength(6)]
        public string ink { get; set; } = string.Empty;

        /// <summary>哪一支工具</summary>
        [StringLength(255)]
        public string tool_name { get; set; } = string.Empty;

        /// <summary>誰</summary>
        [StringLength(256)]
        public string account { get; set; } = string.Empty;

        /// <summary>由哪一支方法處理</summary>
        [StringLength(2047)]
        public string function_name { get; set; } = string.Empty;

        /// <summary>訊息</summary>
        public string message { get; set; } = string.Empty;
    }

    /// <summary>右邊選中那一筆</summary>
    public class PickView
    {
        /// <summary>事件</summary>
        [StringLength(10)]
        public string event_name { get; set; } = string.Empty;

        /// <summary>錯誤、安裝失敗或畫面沒有回應：事件寫紅字</summary>
        public bool failed { get; set; }

        /// <summary>發生的時刻 · 離現在多久</summary>
        [StringLength(42)]
        public string at_text { get; set; } = string.Empty;

        /// <summary>哪一支工具</summary>
        [StringLength(255)]
        public string tool_name { get; set; } = string.Empty;

        /// <summary>誰</summary>
        [StringLength(256)]
        public string account { get; set; } = string.Empty;

        /// <summary>由哪一支方法處理</summary>
        [StringLength(2047)]
        public string function_name { get; set; } = string.Empty;

        /// <summary>這一次用了什麼值</summary>
        public string input_text { get; set; } = string.Empty;

        /// <summary>訊息</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>呼叫堆疊</summary>
        public string stack_trace { get; set; } = string.Empty;

        /// <summary>按複製時放進剪貼簿的字</summary>
        public string copy_text { get; set; } = string.Empty;

        /// <summary>剛被複製：按鈕寫已複製，直到選了別一筆</summary>
        public bool copied { get; set; }
    }

    /// <summary>開始了的一個動作：做完、出錯時那一筆帶著同樣的工具、動作、方法與輸入</summary>
    public class ActionRun
    {
        /// <summary>開始那一筆的流水號；沒寫進去是 0</summary>
        public int start_id { get; set; }

        /// <summary>哪一支工具；平台自己是空字串</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>這個動作叫什麼</summary>
        [StringLength(50)]
        public string action { get; set; } = string.Empty;

        /// <summary>由哪一支方法處理</summary>
        [StringLength(2047)]
        public string method { get; set; } = string.Empty;

        /// <summary>這一次用了什麼值</summary>
        public List<(string Name, string Value)> input { get; set; } = [];
    }

    /// <summary>輸入的一項：寫進 event_log.input 的那一個元素</summary>
    public class InputItem
    {
        /// <summary>名稱（例：條碼）</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>值</summary>
        public string value { get; set; } = string.Empty;
    }

    /// <summary>回給畫面的那一句：寫入動作都回這個形狀</summary>
    public class Answer
    {
        /// <summary>success／error／warning／info</summary>
        [StringLength(7)]
        public string kind { get; set; } = string.Empty;

        /// <summary>提示寫什麼</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>匯出：寫進檔的每一筆的 row_key；重讀時表格只列這幾筆，「N 筆」跟「已匯出 N 筆」對得上。其他動作是 null</summary>
        public List<string>? keys { get; set; }

        /// <summary>寫檔出的錯（整條呼叫堆疊）：接住結果的那一層記進日誌；沒有是零筆</summary>
        [JsonIgnore]
        public List<Exception> faults { get; set; } = [];
    }

    #endregion
}
