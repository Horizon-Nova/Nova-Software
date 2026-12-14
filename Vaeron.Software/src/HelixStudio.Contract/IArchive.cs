namespace HelixStudio.Contract;

/// <summary>工具要讀已經封存的紀錄</summary>
/// <remarks>
/// 工具的畫面實作這個介面，平台建立畫面之後把封存塞進來；沒實作就是不需要。
/// 紀錄不刪：每次 HelixStudio 開起來，過完的每一個月還沒封存的紀錄，平台寫成一個月一個壓縮檔放進「封存資料夾」（設定 › 這台電腦 › 紀錄），寫好才從資料庫移掉，並記下那個月封存好了與寫進檔的每一列。
/// 封存哪幾個主題由資料庫決定：archive.archive 一列 source（主題名，也是它所在的 schema），寫在 archive 主題的 seed（database\PostgreSQL\databases\helix_studio\schemas\archive\seed\archive.sql）。
/// 每個主題哪幾列要封存、怎麼移掉由它自己的兩支函式決定，封存不碰別的主題的表：
/// {主題}.{主題}_archive_rows() 回過完的月份裡要封存的每一列（month、id、record 整列的 JSONB），{主題}.{主題}_archive_remove(ids integer[]) 移掉寫進檔的那幾列。
/// 不放設定、欄位、版面這類現在的樣子整個從它算的列。紀錄裡只有幾列現在還要用的（例：還沒處理的一筆、每一台最後一次的結果），由 _archive_rows 先不交出來
/// （例：從工具的 vw_ 的 keep 列算，才不會漏）；等它不再要用，之後的封存才寫進那個月的下一個檔（YYYY-MM-2.json.gz）。
/// 所以算現在的樣子（狀態、等著處理的）只讀資料庫裡的列，不必接封存的列。
/// <code>
/// INSERT INTO archive.archive (type, table_name) VALUES ('source', 'vncscp');
/// -- 另外在 vncscp schema 寫 vncscp.vncscp_archive_rows() 與 vncscp.vncscp_archive_remove(integer[])
/// </code>
///
/// 畫面上的日期範圍涵蓋到封存過的月份時，照下面三步讀，讀出來的列和資料庫裡的一起由工具的 vw_ 篩、排、算：
/// <code>
/// // 一、工具的 vw_ 讀紀錄時把封存的列接上（同一張表的欄位，照它原本的型別攤回來）：
/// //     FROM (SELECT * FROM vncscp.vncscp
/// //           UNION ALL
/// //           SELECT * FROM jsonb_populate_recordset(NULL::vncscp.vncscp, archive.archived('vncscp')) AS a
/// //            WHERE NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = a.id)) AS v
///
/// // 二、Store 查之前先讀封存檔，在同一個交易裡把讀到的列交給資料庫，再照平常的寫法查
/// var read = archive.Read("vncscp", from, to);
///
/// using var scope = Db.Database.BeginTransaction();
///
/// Db.Database.ExecuteSql($"SELECT set_config({read.Name}, {read.Value}, true)");
///
/// var rows = ValidRows().Where(row => ...).ToList();
///
/// scope.Commit();
///
/// // 三、讀不到的月份寫在日期旁邊（read.Unreachable 紅字，否則灰字），表格沒有列時那一行也寫它，不要讓人以為那幾個月沒有紀錄
/// </code>
/// 沒有日期範圍（兩邊都空）就是涵蓋每一個封存過的月份。讀到的列只在這一次交易裡看得到，不寫回資料庫。
/// archive.archived 回的列同一個流水號只有一次（同一個月晚一點封存的列在 YYYY-MM-2.json.gz）；它不讀各主題的表，還在表裡的那幾列由工具的 vw_ 自己用 NOT EXISTS 濾掉，接上表裡的不會重複。
/// </remarks>
public interface IArchive
{
    /// <summary>平台的封存：平台建立畫面之後塞進來</summary>
    IArchiveReader Archive { get; set; }
}

/// <summary>平台的封存：讀出已封存的紀錄</summary>
public interface IArchiveReader
{
    /// <summary>讀一張紀錄表在日期範圍裡已封存的那幾個月：封存資料夾裡找得到的檔讀出來，找不到的月份照實寫出來</summary>
    /// <param name="table">紀錄表的名稱，也是它所在的 schema（例：vncscp）</param>
    /// <param name="from">開始日期；不限是 null</param>
    /// <param name="to">結束日期（含那一天）；不限是 null</param>
    ArchiveRead Read(string table, DateOnly? from, DateOnly? to);
}

/// <summary>讀封存的結果：查詢前要交給資料庫的那一項設定，與讀不到的那幾個月</summary>
public class ArchiveRead
{
    /// <summary>set_config 的名稱：archive.表名；archive.archived('表名') 讀的就是它</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>set_config 的值：讀到的每一列（JSON 陣列，欄名照資料表）；一列都沒有是 []</summary>
    public string Value { get; init; } = "[]";

    /// <summary>日期範圍涵蓋到、卻讀不到封存檔的月份怎麼寫（例：2025-12 的封存檔不在 C:\ProgramData\HelixStudio\封存；好幾個月是「2025-11 等 3 個月的封存檔不在 …」）；都讀得到是空字串</summary>
    public string Lost { get; init; } = string.Empty;

    /// <summary>封存資料夾連不到：表格不在工具列底下寫 <see cref="Lost"/>，改在最上面畫 <see cref="Down"/> 那一條；連得到、只是檔被刪了是 false（Lost 寫在工具列底下，灰字）</summary>
    public bool Unreachable { get; init; }

    /// <summary>封存資料夾連不到時表格最上面那一條的標題（例：讀不到封存資料夾 C:\ProgramData\HelixStudio\封存，2025-11 到 2026-09 的紀錄列不出來。）；連得到、或還沒封存過任何一個月是空字串</summary>
    public string Down { get; init; } = string.Empty;

    /// <summary>封存過、卻讀不到檔的每一個月（不看日期範圍）：表格的選日期裡那個月整個月不能點，下面寫為什麼；都讀得到是空的</summary>
    public List<ArchiveMonth> Gone { get; init; } = [];
}

/// <summary>讀不到封存檔的一個月</summary>
public class ArchiveMonth
{
    /// <summary>哪一個月：YYYY-MM</summary>
    public string Month { get; init; } = string.Empty;

    /// <summary>為什麼讀不到，寫在選日期下面（例：2025-12 的封存檔不在 C:\ProgramData\HelixStudio\封存，這個月的紀錄列不出來）</summary>
    public string Reason { get; init; } = string.Empty;
}
