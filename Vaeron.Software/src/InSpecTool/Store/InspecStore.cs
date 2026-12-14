using System.IO;
using System.Text;
using System.Text.Json;
using HelixStudio.Contract;
using InSpecTool.Logic;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace InSpecTool.Store;

/// <summary>InSpecTool 唯一碰資料庫與檔案的型別</summary>
/// <remarks>讀資料庫走 vw_inspec 一支，寫才碰 inspec，而且只新增（每一列是一件發生過的事）；每一次呼叫現查。
/// 最近執行涵蓋到已封存的月份時，平台讀出的封存列在同一個交易裡交給資料庫（set_config），vw_inspec 跟資料庫裡的一起算。
/// 檔案：搜尋資料夾裡的量測程式、InSpec 寫入的檔、執行用的副本、歸檔檔。連線是平台塞給這支工具的 IData.Connection。</remarks>
/// <param name="connection">平台資料庫的連線</param>
public class InspecStore(string connection)
{
    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = new(
        new DbContextOptionsBuilder<HelixStudioDbContext>()
            .UseNpgsql(connection)
            .Options);

    #region 統一的查詢來源

    /// <summary>這支工具讀得到的每一列：vw_inspec 算好的設定、欄位、量測程式、執行、等著歸檔的、還沒收尾的、提示與一共幾次</summary>
    private IQueryable<vw_inspec> ValidRows() =>
        Db.vw_inspecs.AsNoTracking();

    #endregion

    #region 專用查詢方法

    /// <summary>單一：每一項設定、欄位（給了編號就只留那一欄，給了提示文字就只留提示相同的，不分大小寫），與編號是這個的那一次執行（或寫入是這一筆的那一次）、那一筆等著歸檔的、那一次問的每一個提示</summary>
    /// <remarks>給了 draft 就是「假如這件事發生了」的樣子：在一個交易裡先記下它、照 vw_inspec 讀，再整個退回，不留下任何一列
    /// （歸檔視窗打字時，路徑照 vw_inspec 的規則跟著料號換，按下歸檔才真的記下來）。</remarks>
    /// <param name="id">欄位、執行（或 InSpec 自己寫入）或等著歸檔那一筆的編號；零查到設定與每一個欄位</param>
    /// <param name="prompt">InSpec 問的提示文字；空字串是不看提示</param>
    /// <param name="draft">假如發生了的那一件事；沒有是 null</param>
    public List<vw_inspec> QueryItem(int id, string prompt, inspec? draft = null)
    {
        using var trial = Db.Database.BeginTransaction();
        Db.inspecs.AddRange(new[] { draft }.OfType<inspec>());
        Db.SaveChanges();

        var key = prompt.ToUpperInvariant();
        var rows = ValidRows().Where(row => row.type == "setting"
                                            || (row.type == "field" && (id == 0 || row.id == id) && (key == "" || row.prompt_key == key))
                                            || ((row.type == "run" || row.type == "pending") && row.id == id)
                                            || (row.type == "run" && row.write_id == id)
                                            || (row.type == "prompt" && row.ref_id == id))
            .ToList();

        // 只是讀：假如的那一件事退回去
        trial.Rollback();
        Db.ChangeTracker.Clear();

        return rows;
    }

    /// <summary>列表：每一項設定、每一個欄位、檔名含 SETUP 與料號的量測程式、每一筆等著歸檔的、每一次還沒收尾的；要最近執行時再加看的那幾天裡搜得到的每一次與一共幾次</summary>
    /// <remarks>要最近執行時在一個交易裡先把平台讀出的封存列交給資料庫（set_config，只在這一次交易裡看得到），再照平常的寫法查。</remarks>
    /// <param name="part">打的料號轉大寫；空字串就沒有量測程式</param>
    /// <param name="normal">整理過的料號（同一個就跟 part 一樣）；檔名含 part 或 normal 都算</param>
    /// <param name="keyword">以最近執行每一欄的字搜尋；空字串是全部</param>
    /// <param name="from">從哪一天 YYYY-MM-DD；null 是不限</param>
    /// <param name="to">到哪一天 YYYY-MM-DD；null 是不限</param>
    /// <param name="archived">平台讀出的封存列；null 是不要最近執行</param>
    public List<vw_inspec> QueryItems(string part, string normal, string keyword, string? from, string? to, ArchiveRead? archived)
    {
        var word = keyword.ToUpperInvariant();
        var second = normal.Length > 0 ? normal : part;
        var recent = archived is not null;

        using var scope = Db.Database.BeginTransaction();

        new[] { archived }.OfType<ArchiveRead>().ToList().ForEach(one => Db.Database.ExecuteSql($"SELECT set_config({one.Name}, {one.Value}, true)"));

        var rows = ValidRows().Where(row => row.type == "setting" || row.type == "field" || row.type == "pending" || row.type == "open"
                                            || (row.type == "program" && part != "" && row.setup == true && (row.name_key!.Contains(part) || row.name_key!.Contains(second)))
                                            || (row.type == "total" && recent)
                                            || (row.type == "run" && recent
                                                && (from == null || row.day!.CompareTo(from) >= 0)
                                                && (to == null || row.day!.CompareTo(to) <= 0)
                                                && (word == "" || row.search_key!.Contains(word))))
            .ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>搜尋資料夾（含子資料夾）裡的每一支 .iwp：完整路徑、大小與修改時刻；資料夾不在是零支</summary>
    /// <param name="root">搜尋資料夾</param>
    public List<InspecLogic.ProgramFile> ReadProgramList(string root) =>
        [.. new[] { root }
            .Where(Directory.Exists)
            .SelectMany(one => new DirectoryInfo(one).EnumerateFiles("*.iwp", SearchOption.AllDirectories))
            .Select(one => new InspecLogic.ProgramFile { Path = one.FullName, Size = one.Length, At = one.LastWriteTimeUtc })];

    /// <summary>一個文字檔的內容（量測程式原檔）；不在是 null</summary>
    /// <param name="path">檔案的完整路徑</param>
    public string? ReadText(string path) =>
        File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>InSpec 寫入的檔現在的內容與寫入的時刻：跟寫的人共用、不擋它寫；不在是空字串</summary>
    /// <param name="path">InSpec 寫入的檔</param>
    public InspecLogic.InputFile ReadInput(string path)
    {
        if (!File.Exists(path)) return new InspecLogic.InputFile();

        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.Default, detectEncodingFromByteOrderMarks: true);

        return new InspecLogic.InputFile { Content = reader.ReadToEnd(), At = File.GetLastWriteTimeUtc(path) };
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>inspec 唯一的寫入：每一列都是新的一件事，只新增；寫完每一列就拿到編號</summary>
    /// <param name="rows">這一次發生的每一件事</param>
    public void InsertInspecList(IReadOnlyList<inspec> rows)
    {
        Db.inspecs.AddRange(rows);
        Db.SaveChanges();

        // 寫完就不再追蹤：只新增不改寫，留著只會越積越多
        Db.ChangeTracker.Clear();
    }

    /// <summary>掃了一次搜尋資料夾：掃到的每一支整份交給 inspec.inspec_scan，由它記一列 scan、只記新的或改過的、不見的記 gone（比對在資料庫）</summary>
    /// <param name="root">掃的資料夾</param>
    /// <param name="files">掃到的每一支：完整路徑、大小、修改時刻</param>
    public void InsertScanList(string root, IReadOnlyList<InspecLogic.ProgramFile> files)
    {
        var listed = JsonSerializer.Serialize(files);

        Db.Database.ExecuteSql($"SELECT inspec.inspec_scan({root}, {listed}::jsonb)");
    }

    /// <summary>InSpec 寫入的檔所在的資料夾：不在就建起來，量測頁才看得到 InSpec 寫入</summary>
    /// <param name="path">InSpec 寫入的檔</param>
    public void InsertInputFolder(string path) =>
        new[] { Path.GetDirectoryName(path) }.OfType<string>().Where(one => one.Length > 0).ToList().ForEach(one => Directory.CreateDirectory(one));

    /// <summary>清空 InSpec 寫入的檔：記下來之後清掉，下一筆不會疊上這一筆；資料夾不在就建起來</summary>
    /// <param name="path">InSpec 寫入的檔</param>
    public void InsertBlankInput(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
    }

    /// <summary>執行用的副本落地（UTF-16LE，InSpec 讀得懂），並清空 InSpec 寫入的檔；原檔不動</summary>
    /// <param name="copy">副本的完整路徑</param>
    /// <param name="content">副本的內容</param>
    /// <param name="input">InSpec 寫入的檔</param>
    public void InsertCopy(string copy, string content, string input)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, content, Encoding.Unicode);
        InsertBlankInput(input);
    }

    /// <summary>歸檔檔落地：照先後第一個所在的磁碟或網路資料夾找得到的，附加這一筆內容（新檔寫 UTF-16LE 加 BOM）；回寫進去的那一個，都找不到是 null</summary>
    /// <remarks>寫不進去（沒有權限、被鎖住）不吞掉，交給平台記進 event_log。</remarks>
    /// <param name="targets">可以寫的歸檔檔，照先後</param>
    /// <param name="content">要附加的內容</param>
    public string? InsertArchive(IReadOnlyList<string> targets, string content)
    {
        var target = targets.FirstOrDefault(one => Path.GetPathRoot(Path.GetFullPath(one)) is { Length: > 0 } root && Directory.Exists(root));

        if (target is null) return null;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);

        var fresh = !File.Exists(target) || new FileInfo(target).Length == 0;
        using var stream = new FileStream(target, FileMode.Append, FileAccess.Write, FileShare.Read);
        var bytes = (fresh ? Encoding.Unicode.GetPreamble() : []).Concat(Encoding.Unicode.GetBytes(content)).ToArray();
        stream.Write(bytes, 0, bytes.Length);

        return target;
    }

    #endregion
}
