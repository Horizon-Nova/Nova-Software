using HelixStudio.Logic;
using HelixStudio.Store;

namespace HelixStudio.Service;

/// <summary>工具目錄這個主題的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 的結果原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼，那些在 Logic；不碰資料庫也不碰畫面。</remarks>
public class CatalogService
{
    private readonly CatalogLogic logic = new(new CatalogStore());

    #region 外框

    /// <summary>平台的外框：側欄、現在那一頁、蓋著的那一層、頂端的錯誤與匯入結果、狀態列</summary>
    /// <param name="ask">畫面現在要看的</param>
    public CatalogLogic.ShellView LoadShell(CatalogLogic.ShellAsk ask) =>
        logic.Shell(ask);

    /// <summary>只換頂端那幾條（讀不到資料、出錯了、關掉一條）：外框其他的沿用現在那一份，不讀資料庫</summary>
    /// <param name="now">現在綁著的外框</param>
    /// <param name="ask">頂端要掛的錯誤與匯入結果</param>
    public CatalogLogic.ShellView LoadMarked(CatalogLogic.ShellView now, CatalogLogic.ShellAsk ask) =>
        logic.Marked(now, ask);

    /// <summary>平台啟動：要在背景啟動的每一支工具</summary>
    public List<string> LoadAutostarts() =>
        logic.Autostarts();

    #endregion

    #region 開工具

    /// <summary>啟用工具那一層</summary>
    /// <param name="toolNo">要啟用的那一支</param>
    /// <param name="code">金鑰框裡貼的字</param>
    /// <param name="copied">申請碼真的寫進剪貼簿了</param>
    /// <param name="stuck">剪貼簿寫不進去，申請碼已選取</param>
    /// <param name="answer">上一次啟用的結果</param>
    public CatalogLogic.ActivationView LoadActivation(string toolNo, string code, bool copied, bool stuck, CatalogLogic.Answer? answer) =>
        logic.Activation(toolNo, code, copied, stuck, answer);

    /// <summary>工具區掛上一支工具</summary>
    /// <param name="started">它這一次啟動的結果</param>
    /// <param name="screen">它建立過的那一份畫面</param>
    public CatalogLogic.HostView LoadHost(CatalogLogic.StartView started, object? screen) =>
        logic.Host(started, screen);

    #endregion

    #region 工具目錄

    /// <summary>打開工具目錄、打字搜尋、選一支</summary>
    /// <param name="keyword">搜尋框打的字</param>
    /// <param name="picked">選中的工具代碼</param>
    /// <param name="zoom">放大來看的那一張截圖；沒有放大是空字串</param>
    public CatalogLogic.CatalogView LoadCatalog(string keyword, string picked, string zoom) =>
        logic.Catalog(keyword, picked, zoom);

    /// <summary>打開指令面板、打字、按上下鍵</summary>
    /// <param name="query">指令面板打的字</param>
    /// <param name="at">上下鍵停在第幾列</param>
    /// <param name="step">這一次按的是下（1）、上（-1）或沒有按（0）</param>
    public CatalogLogic.PaletteView LoadPalette(string query, int at, int step) =>
        logic.Palette(query, at, step);

    #endregion

    #region 開工具

    /// <summary>開一支工具</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="term">從指令面板開時記下的字</param>
    public CatalogLogic.OpenView LoadOpened(string toolNo, string term) =>
        logic.Open(toolNo, term);

    /// <summary>啟用一支工具</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="code">貼上的工具金鑰</param>
    /// <param name="startId">這一次啟用在日誌裡開始那一筆的流水號；沒寫進去是 0</param>
    public CatalogLogic.ActivatedView LoadActivated(string toolNo, string code, int startId) =>
        logic.Activate(toolNo, code, startId);

    /// <summary>啟動一支工具：建立它的畫面</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="built">已經建立過畫面的每一支組件檔</param>
    public CatalogLogic.StartView LoadStarted(string toolNo, IReadOnlyCollection<string> built) =>
        logic.Start(toolNo, built);

    #endregion

    #region 基本 CRUD 操作

    /// <summary>匯入工具套件</summary>
    /// <param name="paths">挑的每一個套件檔</param>
    /// <param name="startId">這一次匯入在日誌裡開始那一筆的流水號；沒寫進去是 0</param>
    public CatalogLogic.ImportView LoadImported(IReadOnlyList<string> paths, int startId) =>
        logic.Import(paths, startId);

    /// <summary>在移除的確認框打字</summary>
    /// <param name="toolNo">要移除的那一支</param>
    /// <param name="typed">確認框裡打的字</param>
    public CatalogLogic.RemoveView LoadConfirm(string toolNo, string typed) =>
        logic.Confirm(toolNo, typed);

    /// <summary>移除一支工具</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="typed">確認框裡打的字</param>
    /// <param name="startId">這一次移除在日誌裡開始那一筆的流水號；沒寫進去是 0</param>
    public CatalogLogic.Answer LoadRemoved(string toolNo, string typed, int startId) =>
        logic.Remove(toolNo, typed, startId);

    /// <summary>切自動啟動</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="on">切成什麼</param>
    public CatalogLogic.AutostartView LoadAutostart(string toolNo, bool on) =>
        logic.Autostart(toolNo, on);

    #endregion
}
