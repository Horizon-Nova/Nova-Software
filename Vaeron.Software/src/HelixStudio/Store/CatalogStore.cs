using System.Text.Json;
using HelixStudio.Core;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace HelixStudio.Store;

/// <summary>工具目錄這個主題唯一碰資料庫、檔案與 Windows 的型別</summary>
/// <remarks>
/// 讀走 vw_catalog 一支，寫才碰 catalog；每一次呼叫現查。搜尋、選中哪一支、指令面板各組誰在前與命中的字都是 vw_catalog 算的：
/// 打的字與選中的那一支在同一個交易裡用 set_config('catalog.ask', …, true) 交進去，這裡不篩、不排。
/// 套件檔、工具資料夾、組件載入、工具金鑰與這台電腦交給 Core 的那幾支，這裡只轉手，不決定要不要做。
/// </remarks>
public class CatalogStore
{
    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = Database.Open();

    #region 統一的查詢來源

    /// <summary>工具目錄讀得到的每一列：總數、每一支裝著的工具、側欄、更新日誌、操作說明、指令面板</summary>
    private IQueryable<vw_catalog> ValidRows() =>
        Db.vw_catalogs.AsNoTracking().OrderBy(row => row.type).ThenBy(row => row.sort);

    #endregion

    #region 專用查詢方法

    /// <summary>單一：代碼完全相同的那一支工具的每一列（工具、側欄、自動啟動、更新日誌、操作說明、指令面板），沒打字、沒選</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    public List<vw_catalog> QueryItem(string toolNo) =>
        [.. ValidRows().Where(row => row.tool_no == toolNo)];

    /// <summary>列表：每一列，照打的字與選中的那一支由 vw_catalog 篩好、排好（工具目錄的清單、指令面板打中的組與列、總數）</summary>
    /// <param name="keyword">搜尋框或指令面板打的字；沒打就是全部</param>
    /// <param name="picked">工具目錄選中的那一支；沒選是空字串</param>
    public List<vw_catalog> QueryItems(string keyword, string picked)
    {
        var ask = JsonSerializer.Serialize(new AskItem { word = keyword, pick = picked });

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config('catalog.ask', {ask}, true)");

        var rows = ValidRows().ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>打開一個套件檔：讀到、驗到的事實</summary>
    /// <param name="path">挑的那一個檔案</param>
    public Package.PackageItem QueryPackage(string path) =>
        Package.Read(path);

    /// <summary>一支工具的這一版要解到哪一個資料夾</summary>
    /// <param name="toolNo">工具代碼</param>
    /// <param name="version">版本</param>
    public string QueryHome(string toolNo, string version) =>
        Package.Home(toolNo, version);

    /// <summary>這個行程現在有沒有載著這個資料夾底下的檔</summary>
    /// <param name="folder">那一個資料夾</param>
    public bool QueryLoaded(string folder) =>
        Package.Loaded(folder);

    /// <summary>這台平台是給哪一版 .NET 編的：net10 或 net6</summary>
    public string QueryRuntime() =>
        Device.Runtime();

    /// <summary>這台電腦的名字與用戶端版本：狀態列用</summary>
    public (string Host, string Client) QueryDevice() =>
        (Device.Host(), Device.Client());

    /// <summary>這台電腦要開某一支工具的申請碼</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    public string QueryAsk(string toolNo) =>
        ToolKey.Ask(toolNo);

    /// <summary>驗一串工具金鑰：驗到的事實</summary>
    /// <param name="code">貼進來或存著的那一串</param>
    public ToolKey.KeyCheck QueryKey(string code) =>
        ToolKey.Check(code);

    /// <summary>組件檔在不在</summary>
    /// <param name="entry">組件檔的完整路徑</param>
    public bool QueryEntry(string entry) =>
        Loader.Exists(entry);

    /// <summary>載一支工具的組件、建立它的畫面，交給它保險箱與資料庫連線；型別找不到是 null</summary>
    /// <param name="toolNo">工具代碼</param>
    /// <param name="entry">組件檔的完整路徑</param>
    /// <param name="type">畫面的型別全名</param>
    public object? QueryScreen(string toolNo, string entry, string type) =>
        Loader.Create(toolNo, entry, type, App.Connection);

    /// <summary>現在登入 Windows 的 網域\帳號</summary>
    public string QueryAccount() =>
        Device.Account();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>catalog 唯一的寫入：流水號是 0 的新增一列；不是 0 的整列換掉（建立的時刻不動）。工具目錄只新增，每一列都是新發生的一件事</summary>
    /// <param name="rows">要寫進去的每一件</param>
    public void InsertCatalogList(IReadOnlyList<catalog> rows)
    {
        Db.catalogs.AddRange(rows.Where(row => row.id == 0));

        rows.Where(row => row.id != 0).ToList().ForEach(row => Db.Entry(Db.catalogs.Update(row).Entity).Property(one => one.created_at).IsModified = false);

        Db.SaveChanges();
    }

    /// <summary>套件落地：每一個套件檔解到它那一版的資料夾，其他版本的資料夾除了留著的與載著的都刪掉</summary>
    /// <param name="packages">每一個要解開的套件：套件檔、解到哪裡、資料庫目前登錄的那一版在哪裡</param>
    public void InsertPackageList(IReadOnlyList<(string Path, string Home, string Keep)> packages) =>
        packages.ToList().ForEach(one => Package.Extract(one.Path, one.Home, one.Keep));

    /// <summary>移除工具的檔案：每一支工具的資料夾（每一版一層）整個刪掉；這個行程載著的就留著</summary>
    /// <param name="homes">每一支要刪的工具裝著的那一版的資料夾</param>
    public void DeleteToolList(IReadOnlyList<string> homes) =>
        homes.ToList().ForEach(Package.Delete);

    #endregion

    /// <summary>交給 vw_catalog 的那一份（catalog.ask）：有名字的型別，不用匿名型別（混淆後匿名型別的建構子參數沒有名字，序列化會被擋下來）</summary>
    public class AskItem
    {
        /// <summary>搜尋框或指令面板打的字</summary>
        public string word { get; set; } = string.Empty;

        /// <summary>工具目錄選中的那一支；沒選是空字串</summary>
        public string pick { get; set; } = string.Empty;
    }
}
