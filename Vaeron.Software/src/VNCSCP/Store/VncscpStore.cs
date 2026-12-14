using System.IO;
using System.Text.Json;
using HelixStudio.Contract;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;
using VNCSCP.Logic;

namespace VNCSCP.Store;

/// <summary>VNCSCP 唯一碰資料庫與本機檔案的型別</summary>
/// <remarks>讀走 vw_vncscp 一支，寫才碰 vncscp，而且只新增；每一次呼叫開一條連線現查、用完就關。連線字串是平台塞給畫面的 IData.Connection。
/// 畫面上勾了哪幾台、機台的搜尋字、正在改的遠端路徑、最近送出與測試選到哪一筆、機台上的資料夾（從 UltraVNC 讀到的每一項）、日期範圍涵蓋到的封存列，資料庫看不到：
/// 查之前在同一個交易裡用 set_config 交進去，勾了沒、搜得到沒、不能送的原因、遠端路徑能不能存、每個檔送到沒有、資料夾裡每一項的字與先後、總數都由 vw_vncscp 算。
/// 本機的來源（資料夾或挑的檔）在這裡讀、在這裡看它的變動；讀到的交給 Logic 寫成列，比較、大小與時間的字、先後都由 vw_vncscp 算。</remarks>
public class VncscpStore(string connection)
{
    #region 統一的查詢來源

    /// <summary>連平台資料庫：每一次呼叫開一條</summary>
    private HelixStudioDbContext Db() =>
        new(new DbContextOptionsBuilder<HelixStudioDbContext>().UseNpgsql(connection).Options);

    /// <summary>這支工具讀得到的每一列：現在的來源與它的每一個檔、每一台機台、每一次送出與測試、總數與最後一批；先後 vw_vncscp 已經排好</summary>
    /// <param name="db">這一次呼叫的連線</param>
    private static IQueryable<vw_vncscp> ValidRows(HelixStudioDbContext db) =>
        db.vw_vncscps.AsNoTracking();

    #endregion

    #region 專用查詢方法

    /// <summary>單一：現在的來源與它的每一個檔、總數與勾選（照交進來的勾）、編號在清單裡的那幾台機台、選到的那一筆送出或測試與它的每一個檔、機台上的資料夾</summary>
    /// <param name="picked">畫面上勾了的每一台的編號</param>
    /// <param name="ids">要的那幾台機台的編號；空的只查到來源與總數</param>
    /// <param name="ask">正在改的遠端路徑、選到的那一筆、機台上的資料夾；沒有就是空的</param>
    public List<vw_vncscp> QueryItem(IReadOnlyList<int> picked, IReadOnlyList<int> ids, VncscpLogic.Ask? ask = null)
    {
        using var db = Db();
        using var scope = db.Database.BeginTransaction();
        var given = ask ?? new VncscpLogic.Ask();

        var marks = JsonSerializer.Serialize(picked);
        db.Database.ExecuteSql($"SELECT set_config('vncscp.picked', {marks}, true), set_config('vncscp.path', {given.path}, true), set_config('vncscp.path_machine', {given.path_machine.ToString(System.Globalization.CultureInfo.InvariantCulture)}, true)");
        db.Database.ExecuteSql($"SELECT set_config('vncscp.event', {given.event_id.ToString(System.Globalization.CultureInfo.InvariantCulture)}, true), set_config('vncscp.browse', {given.browse}, true)");

        var rows = ValidRows(db)
            .Where(row => row.type == "source" || row.type == "file" || row.type == "summary" || row.type == "arrival" || row.type == "browse" || row.type == "crumb" || row.type == "entry"
                || (row.type == "machine" && ids.Contains(row.id!.Value)) || (row.type == "event" && row.id == given.event_id))
            .ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>列表：現在的來源與它的每一個檔、總數與勾選、搜得到的每一台機台、內容裡有那個字而且在日期範圍裡的每一次送出與測試（含日期範圍涵蓋到的封存列）</summary>
    /// <param name="picked">畫面上勾了的每一台的編號</param>
    /// <param name="keyword">機台的搜尋字；vw_vncscp 轉小寫比對，空的是全部</param>
    /// <param name="logKeyword">送出與測試的搜尋字，已經轉成小寫；空的是全部</param>
    /// <param name="from">從哪一天起（含）；空的不限</param>
    /// <param name="to">到哪一天（含）；空的不限</param>
    /// <param name="archived">日期範圍涵蓋到的封存列：查之前交給資料庫</param>
    /// <param name="ask">正在改的遠端路徑、選到的那一筆、機台上的資料夾；沒有就是空的</param>
    public List<vw_vncscp> QueryItems(IReadOnlyList<int> picked, string keyword, string logKeyword, DateOnly? from, DateOnly? to, ArchiveRead archived, VncscpLogic.Ask? ask = null)
    {
        using var db = Db();
        using var scope = db.Database.BeginTransaction();
        var given = ask ?? new VncscpLogic.Ask();

        var marks = JsonSerializer.Serialize(picked);
        db.Database.ExecuteSql($"SELECT set_config({archived.Name}, {archived.Value}, true)");
        db.Database.ExecuteSql($"SELECT set_config('vncscp.picked', {marks}, true), set_config('vncscp.query', {keyword}, true), set_config('vncscp.path', {given.path}, true), set_config('vncscp.path_machine', {given.path_machine.ToString(System.Globalization.CultureInfo.InvariantCulture)}, true)");
        db.Database.ExecuteSql($"SELECT set_config('vncscp.event', {given.event_id.ToString(System.Globalization.CultureInfo.InvariantCulture)}, true), set_config('vncscp.browse', {given.browse}, true)");

        var rows = ValidRows(db)
            .Where(row => row.type == "source" || row.type == "file" || row.type == "summary" || row.type == "arrival" || row.type == "browse" || row.type == "crumb" || row.type == "entry"
                || (row.type == "machine" && row.shown == true)
                || (row.type == "event" && row.find!.Contains(logKeyword) && (from == null || row.day >= from) && (to == null || row.day <= to)))
            .ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>讀本機的來源：選資料夾是它（含子資料夾）裡的每一個檔，相對路徑從那個資料夾本身起（資料夾名稱\…），送過去是遠端路徑底下的整個資料夾；挑檔案是那幾個檔，相對路徑是檔名</summary>
    /// <remarks>讀不到的子資料夾、已經不在的檔跳過；資料夾本身不在就是零個。大小與修改時間是列舉時一起讀到的。
    /// 相對路徑照資料夾的上一層算；選的是磁碟機根目錄（沒有上一層、也沒有資料夾名稱）就照它自己算。</remarks>
    /// <param name="folder">來源資料夾，以 \ 結尾；挑檔案時是 null</param>
    /// <param name="paths">挑的每一個檔的完整路徑；選資料夾時是空的</param>
    public List<VncscpLogic.SourceFile> ReadSourceList(string? folder, IReadOnlyList<string> paths) =>
        [.. new[] { folder }
            .OfType<string>()
            .Where(Directory.Exists)
            .Select(one => new DirectoryInfo(one))
            .SelectMany(one => one.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Select(info => new VncscpLogic.SourceFile { local_path = info.FullName, relative = Path.GetRelativePath((one.Parent ?? one).FullName, info.FullName), bytes = info.Length, mtime = info.LastWriteTimeUtc }))
            .Concat(paths
                .Where(File.Exists)
                .Select(one => new FileInfo(one))
                .Select(info => new VncscpLogic.SourceFile { local_path = info.FullName, relative = info.Name, bytes = info.Length, mtime = info.LastWriteTimeUtc }))];

    /// <summary>看來源資料夾的變動：裡面（含子資料夾）有檔案新增、修改、刪除、改名就叫一次 changed（在系統的執行緒上）；資料夾不在就不看，回 null</summary>
    /// <param name="folder">來源資料夾</param>
    /// <param name="changed">有變動時叫它</param>
    public IDisposable? WatchSource(string folder, Action changed)
    {
        var watcher = new[] { folder }
            .Where(Directory.Exists)
            .Select(one => new FileSystemWatcher(one) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size })
            .FirstOrDefault();

        if (watcher is null) return null;

        watcher.Changed += (_, _) => changed();
        watcher.Created += (_, _) => changed();
        watcher.Deleted += (_, _) => changed();
        watcher.Renamed += (_, _) => changed();
        watcher.EnableRaisingEvents = true;

        return watcher;
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>vncscp 唯一的寫入：只新增，送來的每一列都是一件剛發生的事；寫完每一列帶著資料庫給的編號</summary>
    /// <remarks>寫入方法照資料表開，不照功能開；讀來源、讀到的檔、新增、改、換密碼、移除機台、換遠端路徑、送與測的結束都呼叫這一支。建立時刻由資料庫給。</remarks>
    /// <param name="rows">要新增的每一列</param>
    public void InsertVncscpList(IReadOnlyList<vncscp> rows)
    {
        using var db = Db();

        db.vncscps.AddRange(rows);
        db.SaveChanges();
    }

    #endregion
}
