using System.Text.Json;
using HelixStudio.Core;
using HelixStudio.Logic;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace HelixStudio.Store;

/// <summary>設定這個主題唯一碰資料庫、登錄檔與 Windows 的型別</summary>
/// <remarks>讀走 vw_setting 一支，寫才碰 setting；每一次呼叫現查，先後照 vw_setting 的 sort。搜到哪幾項、選中哪一節、左邊列哪幾列都是 vw_setting 算的：
/// 畫面上的狀態在同一個交易裡用 set_config('setting.ask', …, true) 交進去，這裡不篩。開機自動啟動、螢幕不休眠、工具設定畫面的載入、工具金鑰、封存資料夾交給 Core 的那幾支，這裡只轉手。</remarks>
public class SettingsStore
{
    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = Database.Open();

    #region 統一的查詢來源

    /// <summary>設定讀得到的每一列：左邊、每一節、每一項設定、選項、有設定畫面的工具、使用紀錄、整份的狀態</summary>
    private IQueryable<vw_setting> ValidRows() =>
        Db.vw_settings.AsNoTracking().OrderBy(row => row.sort).ThenBy(row => row.type);

    #endregion

    #region 專用查詢方法

    /// <summary>單一：每一項設定、每一個選項、跟建議值不一樣的每一項、還沒有建議值的資料夾、每一張表格的版面、整份的狀態，與代碼完全相同的那一支有設定畫面的工具（沒打字、沒選）</summary>
    /// <param name="toolNo">那一支工具的代碼；空字串就只有設定</param>
    public List<vw_setting> QueryItem(string toolNo) =>
        [.. ValidRows().Where(row => row.type == "setting" || row.type == "option" || row.type == "moved" || row.type == "blank" || row.type == "layout" || row.type == "state" || (row.type == "tool" && row.tool_no == toolNo))];

    /// <summary>列表：照畫面上的狀態（打的字、選中的節、收起的分類、工具自己的設定畫面搜到幾項）由 vw_setting 篩好、算好的每一列</summary>
    /// <remarks>「已封存」那一行要看封存資料夾裡有哪些檔：資料夾的樣子在同一個交易裡交給資料庫（set_config('archive.ask', …)），vw_setting 照 vw_archive 寫好。</remarks>
    /// <param name="ask">畫面上的狀態</param>
    /// <param name="shelf">封存資料夾的樣子</param>
    public List<vw_setting> QueryItems(SettingsLogic.AskItem ask, ArchiveLogic.AskItem shelf)
    {
        var asked = JsonSerializer.Serialize(ask);
        var shelved = JsonSerializer.Serialize(shelf);

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config('setting.ask', {asked}, true)");
        Db.Database.ExecuteSql($"SELECT set_config('archive.ask', {shelved}, true)");

        var rows = ValidRows().ToList();

        scope.Commit();

        return rows;
    }

    /// <summary>封存資料夾連不連得到、裡面每一個封存檔</summary>
    /// <param name="folder">封存資料夾</param>
    public (bool Reachable, List<(string Name, long Bytes)> Files) QueryFolder(string folder) =>
        Shelf.List(folder);

    /// <summary>把這一次的搜尋字交給工具的設定畫面，回它搜到幾項；畫面沒有跟著篩或沒有畫面是 null</summary>
    /// <param name="screen">看工具時那支工具自己的設定畫面；沒有是 null</param>
    /// <param name="word">這一次的搜尋字；空字串是不篩</param>
    public int? QueryFound(object? screen, string word) =>
        Loader.Find(screen, word);

    /// <summary>封存資料夾的預設位置：這台電腦的</summary>
    public string QueryShelf() =>
        Device.Shelf();

    /// <summary>套件庫資料夾的預設位置：這台電腦這個帳號的</summary>
    public string QueryLibrary() =>
        Device.Library();

    /// <summary>用戶端版本：關於本軟體那一列</summary>
    public string QueryClient() =>
        Device.Client();

    /// <summary>驗一串工具金鑰：驗到的事實</summary>
    /// <param name="code">貼進來的那一串</param>
    public ToolKey.KeyCheck QueryKey(string code) =>
        ToolKey.Check(code);

    /// <summary>載一支工具的組件、建立它的設定畫面，交給它保險箱與資料庫連線；組件檔不在或型別找不到是 null</summary>
    /// <param name="toolNo">工具代碼</param>
    /// <param name="entry">組件檔的完整路徑</param>
    /// <param name="type">設定畫面的型別全名</param>
    public object? QueryScreen(string toolNo, string entry, string type) =>
        Loader.Create(toolNo, entry, type, App.Connection);

    /// <summary>現在登入 Windows 的 網域\帳號</summary>
    public string QueryAccount() =>
        Device.Account();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>setting 唯一的寫入：流水號是 0 的新增一列；不是 0 的整列換掉（建立的時刻不動）。設定只新增，每一列都是新發生的一件事（建議值、改值、解鎖、鎖回、調過表格的版面）</summary>
    /// <param name="rows">要寫進去的每一件</param>
    public void InsertSettingList(IReadOnlyList<setting> rows)
    {
        Db.settings.AddRange(rows.Where(row => row.id == 0));

        rows.Where(row => row.id != 0).ToList().ForEach(row => Db.Entry(Db.settings.Update(row).Entity).Property(one => one.created_at).IsModified = false);

        Db.SaveChanges();
    }

    /// <summary>照設定擺好這台電腦：開機時自動啟動、使用中保持螢幕不休眠</summary>
    /// <param name="boot">開機時自動啟動</param>
    /// <param name="awake">使用中保持螢幕不休眠</param>
    public void InsertDevice(bool boot, bool awake) =>
        Device.Apply(boot, awake);

    #endregion
}
