using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HelixStudio.Contract;
using InSpecTool.Core;
using InSpecTool.Logic;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace InSpecTool.Store;

/// <summary>InSpecTool 唯一碰資料庫與檔案的型別</summary>
/// <remarks>讀資料庫走 vw_inspec 一支，寫才碰 inspec，而且只新增（每一列是一件發生過的事）；每一次呼叫現查。
/// 畫面上的值資料庫看不到：查之前在同一個交易裡用 set_config('inspec.ask', …, true) 交進去，由 vw_inspec 照它算，這裡不篩。
/// 最近執行涵蓋到已封存的月份時，平台讀出的封存列也在同一個交易裡交給資料庫，vw_inspec 跟資料庫裡的一起算。
/// 檔案：搜尋資料夾裡的量測程式、InSpec 寫入的檔、執行用的副本、歸檔檔。連線是平台塞給這支工具的 IData.Connection。</remarks>
/// <param name="connection">平台資料庫的連線</param>
public class InspecStore(string connection)
{
    /// <summary>平台的資料庫（每一次連上先交代帳號）</summary>
    private HelixStudioDbContext Db { get; } = Database.Open(connection);

    /// <summary>畫面上的值交給資料庫時的寫法：沒給的不寫（vw_inspec 用預設）</summary>
    private static readonly JsonSerializerOptions Asked = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    #region 統一的查詢來源

    /// <summary>這支工具讀得到的每一列，照 vw_inspec 排好的先後（同一種列裡照 ord，一樣的照 id）</summary>
    private IQueryable<vw_inspec> ValidRows() =>
        Db.vw_inspecs.AsNoTracking().OrderBy(row => row.ord).ThenBy(row => row.id);

    #endregion

    #region 專用查詢方法

    /// <summary>單一：照畫面上的值（編號、提示文字、要列的事…）算好的每一列，不讀封存</summary>
    /// <param name="ask">畫面上的值；什麼都沒給是現在的樣子</param>
    public List<vw_inspec> QueryItem(InspecLogic.AskItem ask)
    {
        var asked = JsonSerializer.Serialize(ask, Asked);

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config('inspec.ask', {asked}, true)");

        var rows = ValidRows().ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>列表：照畫面上的值算好的每一列；交了平台讀出的封存列，最近執行連已封存的月份一起算</summary>
    /// <param name="ask">畫面上的值</param>
    /// <param name="archived">平台讀出的封存列；不讀封存是 null</param>
    public List<vw_inspec> QueryItems(InspecLogic.AskItem ask, ArchiveRead? archived)
    {
        var asked = JsonSerializer.Serialize(ask, Asked);

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config('inspec.ask', {asked}, true)");
        if (archived is not null) Db.Database.ExecuteSql($"SELECT set_config({archived.Name}, {archived.Value}, true)");

        var rows = ValidRows().ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>搜尋資料夾（含子資料夾）裡的每一支 .iwp：完整路徑、大小與修改時刻；資料夾不在是零支</summary>
    /// <param name="root">搜尋資料夾</param>
    public List<InspecLogic.ProgramFile> QueryProgramList(string root) =>
        [.. new[] { root }
            .Where(Directory.Exists)
            .SelectMany(one => new DirectoryInfo(one).EnumerateFiles("*.iwp", SearchOption.AllDirectories))
            .Select(one => new InspecLogic.ProgramFile { Path = one.FullName, Size = one.Length, At = one.LastWriteTimeUtc })];

    /// <summary>一個文字檔的內容（量測程式原檔）；不在是 null</summary>
    /// <param name="path">檔案的完整路徑</param>
    public string? QueryText(string path) =>
        File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>InSpec 寫入的檔現在的內容與寫入的時刻：跟寫的人共用、不擋它寫；不在是空字串</summary>
    /// <param name="path">InSpec 寫入的檔</param>
    public InspecLogic.InputFile QueryInput(string path)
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

    /// <summary>InSpec 寫入的檔所在的資料夾：不在就建起來，量測頁才看得到 InSpec 寫入</summary>
    /// <param name="path">InSpec 寫入的檔</param>
    public void InsertInputFolder(string path)
    {
        var folder = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
    }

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
