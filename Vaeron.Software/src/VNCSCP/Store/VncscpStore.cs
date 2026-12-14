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
/// 畫面上的值（勾了哪幾台、點選的那一台、搜尋字與日期、選過的那一筆、正在改的那一格、本機與機台上的資料夾、正在跑的那一批、新增機台那一列打的字）資料庫看不到：
/// 查之前在同一個交易裡用 set_config('vncscp.ask', JSON) 交進去，篩選、計數、先後、每一格的字與能不能按都由 vw_vncscp 算，這裡不篩不排。
/// 本機的資料夾在這裡讀、在這裡看它的變動；終端機要上傳的檔、下載回來的輸出也在這裡寫與讀。讀到的交給 Logic，大小與時間的字、先後都由 vw_vncscp 算。</remarks>
public class VncscpStore(string connection)
{
    #region 統一的查詢來源

    /// <summary>這支工具讀得到的每一列；要哪幾種、哪幾台、先後都由 vncscp.ask 與 vw_vncscp 決定</summary>
    /// <param name="db">這一次呼叫的連線</param>
    private static IQueryable<vw_vncscp> ValidRows(HelixStudioDbContext db) =>
        db.vw_vncscps.AsNoTracking();

    #endregion

    #region 專用查詢方法

    /// <summary>單一：寫入之前查一次現在的樣子（不接封存的月份）：交進去的編號那幾台、總數、勾選與檢查的結果</summary>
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

    /// <summary>讀本機的資料夾最上面那一層：每一個檔案與資料夾的名稱、大小、修改時間；資料夾不在就是零個</summary>
    /// <remarks>讀不到的項目跳過。資料夾裡面的東西這裡不讀，上傳時才由 <see cref="ReadUploadList"/> 讀。</remarks>
    /// <param name="folder">本機的資料夾，以 \ 結尾；還沒選是空字串</param>
    public List<VncscpLogic.EntryAsk> ReadLocalList(string folder) =>
        [.. new[] { folder }
            .Where(one => one.Length > 0 && Directory.Exists(one))
            .Select(one => new DirectoryInfo(one))
            .SelectMany(one => one.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
            .Select(info => new VncscpLogic.EntryAsk
            {
                name = info.Name,
                dir = info is DirectoryInfo,
                size = (info as FileInfo)?.Length,
                mtime = info.LastWriteTimeUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            })];

    /// <summary>本機的資料夾在不在；還沒選（空字串）算不在</summary>
    /// <param name="folder">本機的資料夾</param>
    public bool QueryFolder(string folder) =>
        folder.Length > 0 && Directory.Exists(folder);

    /// <summary>讀要上傳的每一個檔與資料夾：勾的是檔案就是它，勾的是資料夾就是它本身與裡面（含子資料夾）的每一個資料夾與檔；相對路徑從勾的那一項起（第一層是它的名稱）</summary>
    /// <remarks>讀不到的子資料夾、已經不在的項目跳過。資料夾那一項的大小是 null。</remarks>
    /// <param name="folder">本機的資料夾，以 \ 結尾</param>
    /// <param name="names">勾了的每一項的名稱</param>
    public List<VncscpLogic.LocalFile> ReadUploadList(string folder, IReadOnlyList<string> names) =>
        [.. names
            .Select(name => Path.Combine(folder, name))
            .SelectMany(one => File.Exists(one)
                ? [new FileInfo(one)]
                : Directory.Exists(one)
                    ? new FileSystemInfo[] { new DirectoryInfo(one) }.Concat(new DirectoryInfo(one).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                    : Array.Empty<FileSystemInfo>())
            .Select(info => new VncscpLogic.LocalFile
            {
                local_path = info.FullName,
                relative = Path.GetRelativePath(folder, info.FullName),
                bytes = (info as FileInfo)?.Length,
                mtime = info.LastWriteTimeUtc,
            })];

    /// <summary>這幾個本機路徑裡，哪幾個已經有檔了（下載前看會不會蓋掉）</summary>
    /// <param name="paths">本機的完整路徑</param>
    public HashSet<string> QueryExistingList(IReadOnlyList<string> paths) =>
        [.. paths.Where(File.Exists)];

    /// <summary>看本機的資料夾最上面那一層的變動：有檔案或資料夾新增、修改、刪除、改名就叫一次 changed（在系統的執行緒上）；資料夾不在就不看，回 null</summary>
    /// <param name="folder">本機的資料夾</param>
    /// <param name="changed">有變動時叫它</param>
    public IDisposable? WatchLocal(string folder, Action changed)
    {
        if (!QueryFolder(folder)) return null;

        var watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };

        watcher.Changed += (_, _) => changed();
        watcher.Created += (_, _) => changed();
        watcher.Deleted += (_, _) => changed();
        watcher.Renamed += (_, _) => changed();
        watcher.EnableRaisingEvents = true;

        return watcher;
    }

    /// <summary>讀終端機下載回來的那一行指令的輸出：output.txt 的位元組與 codepage.txt 寫的字碼頁（機台自己的）；檔不在是空的與 0</summary>
    /// <param name="folder">這一行指令在本機的暫存資料夾</param>
    public VncscpLogic.CommandOutput ReadCommandOutput(string folder) =>
        new()
        {
            bytes = File.Exists(Path.Combine(folder, OutputFile)) ? File.ReadAllBytes(Path.Combine(folder, OutputFile)) : [],
            codepage = File.Exists(Path.Combine(folder, CodepageFile)) && int.TryParse(File.ReadAllText(Path.Combine(folder, CodepageFile)).Trim(), out var page) ? page : 0,
        };

    #endregion

    #region 基本 CRUD 操作

    /// <summary>vncscp 唯一的寫入：id 0 的列新增（寫完帶著資料庫給的編號），其他的整列換掉（建立時刻不動）</summary>
    /// <remarks>寫入方法照資料表開，不照功能開；換本機的資料夾、新增、改、換密碼、移除機台、換遠端路徑、上傳、下載、指令的開始與結束、要傳與試過的每一個檔、連線都呼叫這一支。
    /// 這支工具的每一件事都是剛發生的，所以送來的都是 id 0；同一批同一台的 start、send／fetch／term 重複寫由資料庫的唯一索引擋下。</remarks>
    /// <param name="rows">要寫的每一列</param>
    public void InsertVncscpList(IReadOnlyList<vncscp> rows)
    {
        using var db = Database.Open(connection);

        db.vncscps.AddRange(rows.Where(row => row.id == 0));
        rows.Where(row => row.id != 0).ToList().ForEach(row => db.Entry(db.vncscps.Update(row).Entity).Property(one => one.created_at).IsModified = false);
        db.SaveChanges();
    }

    /// <summary>寫終端機一行指令要上傳的三個檔到本機的一個新暫存資料夾：run.cmd（工具自帶的固定檔）、command.txt（那一行指令，照原樣）、cwd.txt（從哪一個資料夾開始）；回那個暫存資料夾</summary>
    /// <remarks>command.txt、cwd.txt 是 UTF-8、不帶 BOM，一行、以換行結尾；run.cmd 在機台上先換成 UTF-8 讀這兩個檔。指令的字不經過任何組字，寫進自己的檔。</remarks>
    /// <param name="command">使用者打的那一行指令</param>
    /// <param name="cwd">機台上從哪一個資料夾開始</param>
    public string InsertCommandFolder(string command, string cwd)
    {
        var folder = Directory.CreateTempSubdirectory("vncscp-").FullName;
        var plain = new System.Text.UTF8Encoding(false);

        using (var wrapper = typeof(VncscpStore).Assembly.GetManifestResourceStream(WrapperResource)!)
        using (var file = File.Create(Path.Combine(folder, WrapperFile)))
        {
            wrapper.CopyTo(file);
        }

        File.WriteAllText(Path.Combine(folder, CommandFile), command + Environment.NewLine, plain);
        File.WriteAllText(Path.Combine(folder, CwdFile), cwd + Environment.NewLine, plain);

        return folder;
    }

    /// <summary>刪掉終端機一行指令在本機的暫存資料夾（連裡面的檔）；已經不在就什麼都不做</summary>
    /// <param name="folders">要刪的暫存資料夾</param>
    public void DeleteCommandFolderList(IReadOnlyList<string> folders) =>
        folders.Where(Directory.Exists).ToList().ForEach(one => Directory.Delete(one, true));

    #endregion

    #region 對照

    /// <summary>工具自帶、上傳到機台執行的那個檔（組件裡的資源）</summary>
    private const string WrapperResource = "VNCSCP.Assets.run.cmd";

    /// <summary>終端機在機台上那個資料夾裡的檔名：run.cmd 照這幾個名字讀與寫</summary>
    public const string WrapperFile = "run.cmd";
    public const string CommandFile = "command.txt";
    public const string CwdFile = "cwd.txt";
    public const string OutputFile = "output.txt";
    public const string CodepageFile = "codepage.txt";

    #endregion
}
