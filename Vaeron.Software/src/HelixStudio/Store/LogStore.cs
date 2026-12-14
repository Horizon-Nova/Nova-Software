using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using HelixStudio.Contract;
using HelixStudio.Core;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace HelixStudio.Store;

/// <summary>日誌這個主題唯一碰資料庫與檔案的型別</summary>
/// <remarks>
/// 讀走 vw_event_log 一支，寫才碰 event_log（不屬於任何一個主題的事：使用者的動作、沒被接住的錯誤）；每一次呼叫現查。
/// 打的字、日期範圍、只看哪幾筆與日期範圍涵蓋到的封存列，都在同一個交易裡用 set_config 交給資料庫，由 vw_event_log 篩、算；這裡只照使用者按的那一欄排。
/// </remarks>
public class LogStore
{
    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = Database.Open();

    #region 統一的查詢來源

    /// <summary>日誌讀得到的每一列：總數與每一筆</summary>
    private IQueryable<vw_event_log> ValidRows() =>
        Db.vw_event_logs.AsNoTracking();

    #endregion

    #region 專用查詢方法

    /// <summary>單一：總數與這一筆（沒打字、沒限日期）</summary>
    /// <param name="key">那一筆的 row_key</param>
    public List<vw_event_log> QueryItem(string key) =>
        [.. ValidRows().Where(row => row.type == "total" || row.row_key == key)];

    /// <summary>列表：總數，與 vw_event_log 照打的字、日期、只看哪幾筆篩過的每一筆，照畫面那一欄排（同一個值新的在前）</summary>
    /// <remarks>排法跟著畫面：使用者按哪一欄的表頭由畫面帶來，資料庫照那一欄排，畫面與匯出的檔是同一個先後。</remarks>
    /// <param name="keyword">搜尋框打的字；沒打就是全部</param>
    /// <param name="from">開始日期；不限是 null</param>
    /// <param name="to">結束日期（含那一天）；不限是 null</param>
    /// <param name="archived">日期範圍涵蓋到的封存列：查之前交給資料庫</param>
    /// <param name="column">照 vw_event_log 的哪一欄排</param>
    /// <param name="desc">大到小</param>
    /// <param name="only">只要這幾筆（row_key）：匯出時是畫面上列著的那幾筆，匯出完重讀時是寫進檔的那幾筆；null 是不限</param>
    public List<vw_event_log> QueryItems(string keyword, DateOnly? from, DateOnly? to, ArchiveRead archived, string column, bool desc, IReadOnlyCollection<string>? only)
    {
        var ask = JsonSerializer.Serialize(new AskItem { word = keyword, from = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), only = only });

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config({archived.Name}, {archived.Value}, true)");
        Db.Database.ExecuteSql($"SELECT set_config('event_log.ask', {ask}, true)");

        // 總數那一列在最前面；接著照畫面那一欄排，同一個值照 vw_event_log 的先後（新的在前）
        var rows = ValidRows();
        var ordered = (column, desc) switch
        {
            ("event_name", false) => rows.OrderByDescending(row => row.type).ThenBy(row => row.event_name),
            ("event_name", true) => rows.OrderByDescending(row => row.type).ThenByDescending(row => row.event_name),
            ("tool_name", false) => rows.OrderByDescending(row => row.type).ThenBy(row => row.tool_name),
            ("tool_name", true) => rows.OrderByDescending(row => row.type).ThenByDescending(row => row.tool_name),
            ("account", false) => rows.OrderByDescending(row => row.type).ThenBy(row => row.account),
            ("account", true) => rows.OrderByDescending(row => row.type).ThenByDescending(row => row.account),
            ("function_name", false) => rows.OrderByDescending(row => row.type).ThenBy(row => row.function_name),
            ("function_name", true) => rows.OrderByDescending(row => row.type).ThenByDescending(row => row.function_name),
            (_, false) => rows.OrderByDescending(row => row.type).ThenByDescending(row => row.sort),
            _ => rows.OrderByDescending(row => row.type).ThenBy(row => row.sort),
        };

        var list = ordered.ThenBy(row => row.sort).ToList();

        scope.Commit();

        return list;
    }

    /// <summary>日期範圍涵蓋到的已封存月份：交給平台的封存讀（跟工具用的是同一份），讀不開的檔它記進日誌</summary>
    /// <param name="table">哪一個主題</param>
    /// <param name="from">開始日期；不限是 null</param>
    /// <param name="to">結束日期（含那一天）；不限是 null</param>
    public ArchiveRead QueryArchive(string table, DateOnly? from, DateOnly? to) =>
        new ArchiveReader().Read(table, from, to);

    /// <summary>現在登入 Windows 的 網域\帳號</summary>
    public string QueryAccount() =>
        Device.Account();

    /// <summary>匯出檔頭要的這台電腦的資訊：名字、Windows、HelixStudio 的版本、資料庫結構的版本</summary>
    public (string Host, string Windows, string Client, string Schema) QueryDevice() =>
        (Device.Host(), Device.Windows(), Device.Client(), Device.Schema());

    #endregion

    #region 基本 CRUD 操作

    /// <summary>event_log 唯一的寫入：流水號是 0 的新增一列，寫進去拿得到流水號；不是 0 的整列換掉（建立的時刻不動）。日誌只新增</summary>
    /// <param name="rows">要寫進去的每一件</param>
    public void InsertEventLogList(IReadOnlyList<event_log> rows)
    {
        Db.event_logs.AddRange(rows.Where(row => row.id == 0));

        rows.Where(row => row.id != 0).ToList().ForEach(row => Db.Entry(Db.event_logs.Update(row).Entity).Property(one => one.created_at).IsModified = false);

        Db.SaveChanges();
    }

    /// <summary>匯出的表落地成 CSV：UTF-8 帶 BOM（Excel 才認得中文）、一列一行、Windows 的換行；每一格用雙引號包起來，值裡的雙引號寫兩個，多行的值（例：呼叫堆疊）留在同一格</summary>
    /// <param name="path">另存新檔選的位置</param>
    /// <param name="sheet">每一列的每一格；空的一列是空行</param>
    public void InsertSheet(string path, IReadOnlyList<List<string>> sheet) =>
        File.WriteAllText(path, string.Concat(sheet.Select(row => string.Join(",", row.Select(cell => $"\"{cell.Replace("\"", "\"\"")}\"")) + "\r\n")), new UTF8Encoding(true));

    #endregion

    /// <summary>交給 vw_event_log 的那一份（event_log.ask）：有名字的型別，不用匿名型別（混淆後匿名型別的建構子參數沒有名字，序列化會被擋下來）</summary>
    public class AskItem
    {
        /// <summary>搜尋框打的字</summary>
        public string word { get; set; } = string.Empty;

        /// <summary>開始日期 yyyy-MM-dd；不限是 null</summary>
        public string? from { get; set; }

        /// <summary>結束日期 yyyy-MM-dd（含那一天）；不限是 null</summary>
        public string? to { get; set; }

        /// <summary>只要這幾筆（row_key）；null 是不限</summary>
        public IReadOnlyCollection<string>? only { get; set; }
    }
}
