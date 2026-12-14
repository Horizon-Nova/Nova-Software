namespace HelixStudio.Contract;

/// <summary>工具要叫平台打開日誌</summary>
/// <remarks>
/// 工具的畫面實作這個介面，平台建立畫面之後把動作塞進來；沒實作就是不需要。
/// 呼叫它，平台就換到日誌這一頁：傳 true 只看這支工具的（日誌的搜尋框帶上這支工具的名稱），傳 false 看全部。
/// 例：工具頂端「動作沒做完」那一條的「看日誌」按鈕。
/// </remarks>
public interface ILogs
{
    /// <summary>打開日誌；true 只看這支工具的，false 看全部</summary>
    Action<bool> OpenLog { get; set; }
}
