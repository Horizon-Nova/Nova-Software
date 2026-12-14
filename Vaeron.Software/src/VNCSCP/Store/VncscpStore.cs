using System.IO;
using System.Text.Json;
using HelixStudio.Contract;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;
using VNCSCP.Core;
using VNCSCP.Logic;

namespace VNCSCP.Store;

/// <summary>VNCSCP 唯一碰資料庫與本機檔案的型別</summary>
/// <remarks>讀走 vw_vncscp 一支，寫只有 <see cref="InsertVncscpList"/>；每一次呼叫開一條連線現查、用完就關。連線字串是平台塞給畫面的 IData.Connection。
/// 畫面上的值（勾了哪幾台、要哪幾台、搜尋字與日期、選過的那一筆、正在改的遠端路徑、機台上的資料夾、正在跑的那一批、新增機台那一列打的字）資料庫看不到：
/// 查之前在同一個交易裡用 set_config('vncscp.ask', JSON) 交進去，篩選、計數、先後、每一格的字與能不能按都由 vw_vncscp 算，這裡不篩不排。
/// 本機的來源（資料夾或挑的檔）在這裡讀、在這裡看它的變動；讀到的交給 Logic 寫成列，比較、大小與時間的字、先後都由 vw_vncscp 算。</remarks>
public class VncscpStore(string connection)
{
    #region 統一的查詢來源

    /// <summary>這支工具讀得到的每一列；要哪幾種、哪幾台、先後都由 vncscp.ask 與 vw_vncscp 決定</summary>
    /// <param name="db">這一次呼叫的連線</param>
    private static IQueryable<vw_vncscp> ValidRows(HelixStudioDbContext db) =>
        db.vw_vncscps.AsNoTracking();

    #endregion

    #region 專用查詢方法

    /// <summary>單一：寫入之前查一次現在的樣子（不接封存的月份）：交進去的編號那幾台、總數、勾選、檢查的結果與現在的來源</summary>
    /// <param name="ask">交給 vw_vncscp 的畫面上的值</param>
    public List<vw_vncscp> QueryItem(VncscpLogic.Ask ask)
    {
        using var db = Database.Open(connection);
        using var scope = db.Database.BeginTransaction();

        var given = JsonSerializer.Serialize(ask);
        db.Database.ExecuteSql($"SELECT set_config('vncscp.ask', {given}, true)");

        var rows = ValidRows(db).ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>列表：主畫面的每一列（日期範圍涵蓋到封存過的月份時，連同讀到的封存列一起交給資料庫）</summary>
    /// <param name="ask">交給 vw_vncscp 的畫面上的值</param>
    /// <param name="archived">日期範圍涵蓋到的封存列：查之前交給資料庫</param>
    public List<vw_vncscp> QueryItems(VncscpLogic.Ask ask, ArchiveRead archived)
    {
        using var db = Database.Open(connection);
        using var scope = db.Database.BeginTransaction();

        var given = JsonSerializer.Serialize(ask);
        db.Database.ExecuteSql($"SELECT set_config({archived.Name}, {archived.Value}, true)");
        db.Database.ExecuteSql($"SELECT set_config('vncscp.ask', {given}, true)");

        var rows = ValidRows(db).ToList();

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
        if (!Directory.Exists(folder)) return null;

        var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };

        watcher.Changed += (_, _) => changed();
        watcher.Created += (_, _) => changed();
        watcher.Deleted += (_, _) => changed();
        watcher.Renamed += (_, _) => changed();
        watcher.EnableRaisingEvents = true;

        return watcher;
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>vncscp 唯一的寫入：id 0 的列新增（寫完帶著資料庫給的編號），其他的整列換掉（建立時刻不動）</summary>
    /// <remarks>寫入方法照資料表開，不照功能開；讀來源、讀到的檔、新增、改、換密碼、移除機台、換遠端路徑、送與測的開始與結束都呼叫這一支。
    /// 這支工具的每一件事都是剛發生的，所以送來的都是 id 0；同一批同一台的 start、send／test 重複寫由資料庫的唯一索引擋下。</remarks>
    /// <param name="rows">要寫的每一列</param>
    public void InsertVncscpList(IReadOnlyList<vncscp> rows)
    {
        using var db = Database.Open(connection);

        db.vncscps.AddRange(rows.Where(row => row.id == 0));
        rows.Where(row => row.id != 0).ToList().ForEach(row => db.Entry(db.vncscps.Update(row).Entity).Property(one => one.created_at).IsModified = false);
        db.SaveChanges();
    }

    #endregion
}
