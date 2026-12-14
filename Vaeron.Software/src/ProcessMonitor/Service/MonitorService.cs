using ProcessMonitor.Logic;
using ProcessMonitor.Store;

namespace ProcessMonitor.Service;

/// <summary>軟體監控的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 的結果原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼、叫 Windows 做什麼，那些在 Logic；不碰資料庫也不碰畫面。</remarks>
public class MonitorService(string connection, Action changed)
{
    /// <summary>開始監控：讀發生過的事、開 ETW、讀事件檢視器、背景驗簽章；Windows 通知有事發生時叫 changed</summary>
    private readonly MonitorLogic logic = new(new MonitorStore(connection), changed);

    #region 監控台

    /// <summary>量一次（畫面顯示、做一個動作、Windows 通知有事發生時）</summary>
    public void LoadMeasured() =>
        logic.Measure();

    /// <summary>攤成監控台</summary>
    /// <param name="ask">畫面現在點的、看的、搜尋的</param>
    public MonitorLogic.BoardView LoadBoard(MonitorLogic.BoardAsk ask) =>
        logic.Board(ask);

    /// <summary>複製黑盒子</summary>
    /// <param name="key">哪一個軟體的；整台的是空字串</param>
    public string LoadCopied(string key) =>
        logic.Copy(key);

    /// <summary>黑盒子的搜尋改了、點位址或元件到黑盒子：複製鈕回到「複製」</summary>
    public void LoadUncopied() =>
        logic.Uncopy();

    /// <summary>調了一張表的欄</summary>
    /// <param name="table">program、net</param>
    /// <param name="layout">共用表格交回來的版面</param>
    public MonitorLogic.Answer LoadLayout(string table, string layout) =>
        logic.Layout(table, layout);

    #endregion

    #region 專注與結束

    /// <summary>打開專注對話框：照這一支上次調過的帶出來</summary>
    /// <param name="key">要專注的那一個軟體</param>
    public MonitorLogic.FocusDraft LoadDraft(string key) =>
        logic.Draft(key);

    /// <summary>打開排除項目的清單：那一刻排好的順序</summary>
    /// <param name="draft">對話框上現在的</param>
    public List<string> LoadOrder(MonitorLogic.FocusDraft draft) =>
        logic.Order(draft);

    /// <summary>專注一個軟體</summary>
    /// <param name="draft">對話框上的（或照上次的）</param>
    public MonitorLogic.Answer LoadFocused(MonitorLogic.FocusDraft draft) =>
        logic.Focus(draft);

    /// <summary>取消一個軟體的專注，別的專注照舊</summary>
    /// <param name="key">那一個軟體</param>
    public MonitorLogic.Answer LoadUnfocused(string key) =>
        logic.Unfocus(key);

    /// <summary>按住 1 秒結束一個軟體</summary>
    /// <param name="key">那一個軟體</param>
    public MonitorLogic.Answer LoadEnded(string key) =>
        logic.End(key);

    #endregion

    #region 它是誰

    /// <summary>停用或啟用一個開機自動執行</summary>
    /// <param name="location">在哪裡</param>
    /// <param name="enable">true 是啟用，false 是停用</param>
    public MonitorLogic.Answer LoadStartup(string location, bool enable) =>
        logic.Startup(location, enable);

    /// <summary>在檔案總管開啟所在資料夾</summary>
    /// <param name="path">軟體的完整路徑</param>
    public MonitorLogic.Answer LoadRevealed(string path) =>
        logic.Reveal(path);

    #endregion

    #region 平台

    /// <summary>以系統管理員重新開啟</summary>
    public MonitorLogic.Answer LoadElevated() =>
        logic.Elevate();

    /// <summary>右下角的提醒按叉叉</summary>
    /// <param name="key">沒有回應的那一個</param>
    public void LoadDismissed(string key) =>
        logic.Dismiss(key);

    /// <summary>按掉做不到的那一條</summary>
    public void LoadDropped() =>
        logic.Drop();

    /// <summary>HelixStudio 關掉</summary>
    public void LoadStopped() =>
        logic.Stop();

    #endregion
}
