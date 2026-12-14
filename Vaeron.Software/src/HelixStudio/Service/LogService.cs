using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Store;

namespace HelixStudio.Service;

/// <summary>日誌這個主題的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 的結果原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼，那些在 Logic；不碰資料庫也不碰畫面。</remarks>
public class LogService
{
    private readonly LogLogic logic = new(new LogStore());

    #region 日誌

    /// <summary>打開日誌、搜尋、改日期範圍、排序、選一筆、複製</summary>
    /// <param name="query">搜尋框打的字</param>
    /// <param name="from">開始日期框裡的字</param>
    /// <param name="to">結束日期框裡的字</param>
    /// <param name="picked">選中那一筆</param>
    /// <param name="copied">選中那一筆剛被複製</param>
    /// <param name="layout">表格上次調過的版面</param>
    /// <param name="exported">上一次匯出的結果那一句</param>
    public LogLogic.LogView LoadLog(string query, string from, string to, string picked, bool copied, string layout, LogLogic.Answer? exported) =>
        logic.Log(query, from, to, picked, copied, layout, exported);

    /// <summary>匯出畫面上篩出的每一筆，寫成一張表</summary>
    /// <param name="view">畫面現在那一份</param>
    /// <param name="columns">表的每一欄，照畫面上的順序</param>
    /// <param name="path">另存新檔選的位置</param>
    public LogLogic.Answer LoadExported(LogLogic.LogView view, List<LogLogic.ExportColumn> columns, string path) =>
        logic.Export(view, columns, path);

    #endregion

    #region 基本 CRUD 操作

    /// <summary>使用者的一個動作開始：記一筆，回它的流水號</summary>
    /// <param name="toolNo">哪一支工具</param>
    /// <param name="action">這個動作叫什麼</param>
    /// <param name="method">由哪一支方法處理</param>
    /// <param name="input">這一次用了什麼值</param>
    public int LoadStarted(string toolNo, string action, string method, IReadOnlyList<(string Name, string Value)> input) =>
        logic.Start(toolNo, action, method, input);

    /// <summary>那個動作做完：記一筆成功或失敗</summary>
    /// <param name="startId">開始那一筆的流水號</param>
    /// <param name="toolNo">哪一支工具</param>
    /// <param name="action">這個動作叫什麼</param>
    /// <param name="method">由哪一支方法處理</param>
    /// <param name="input">這一次用了什麼值</param>
    /// <param name="ok">做成了</param>
    /// <param name="reason">沒做成的原因</param>
    public LogLogic.Answer LoadFinished(int startId, string toolNo, string action, string method, IReadOnlyList<(string Name, string Value)> input, bool ok, string reason) =>
        logic.Finish(startId, toolNo, action, method, input, ok, reason);

    /// <summary>一個錯誤：記一筆</summary>
    /// <param name="error">那一個錯誤</param>
    /// <param name="run">在哪一個動作裡出的錯；沒人接住的錯誤是 null</param>
    public LogLogic.Answer LoadFailed(Exception error, LogLogic.ActionRun? run) =>
        logic.Fail(error, run);

    /// <summary>畫面沒有回應：記一筆</summary>
    /// <param name="stall">卡住那一刻的狀況</param>
    public LogLogic.Answer LoadHung(Core.Watchdog.Stall stall) =>
        logic.Hang(stall);

    #endregion
}
