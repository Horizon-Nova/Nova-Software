using HelixStudio.Logic;
using HelixStudio.Store;

namespace HelixStudio.Service;

/// <summary>設定這個主題的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 的結果原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼，那些在 Logic；不碰資料庫也不碰畫面。</remarks>
public class SettingsService
{
    private readonly SettingsLogic logic = new(new SettingsStore());

    #region 設定

    /// <summary>打開設定、搜尋、選一節、展開收起、改一項、解鎖與鎖回</summary>
    /// <param name="query">搜尋設定打的字</param>
    /// <param name="section">選中的那一節</param>
    /// <param name="shut">收起來的那幾個分類</param>
    /// <param name="screen">看工具時那支工具自己的設定畫面</param>
    /// <param name="answer">上一次解鎖的結果</param>
    /// <param name="moved">上一次換封存資料夾的結果</param>
    public SettingsLogic.SettingsView LoadSettings(string query, string section, IReadOnlyCollection<string> shut, object? screen, SettingsLogic.Answer? answer, SettingsLogic.Answer? moved) =>
        logic.Settings(query, section, shut, screen, answer, moved);

    /// <summary>點「工具」底下的一支：那支工具的設定畫面</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    public List<object> LoadScreen(string toolNo) =>
        logic.Screen(toolNo);

    /// <summary>打開有共用表格的那一頁：那一張表最後一次調過的版面</summary>
    /// <param name="table">哪一張表</param>
    public string LoadLayout(string table) =>
        logic.Layout(table);

    /// <summary>平台啟動、改過設定：照現在的設定擺好這台電腦</summary>
    public SettingsLogic.SetupView LoadApplied() =>
        logic.Apply();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>平台啟動：補上這台電腦的套件庫資料夾建議值</summary>
    public SettingsLogic.Answer LoadFilled() =>
        logic.Fill();

    /// <summary>切一個開關、選一個選項、選一個資料夾</summary>
    /// <param name="key">哪一項</param>
    /// <param name="on">開關切成什麼</param>
    /// <param name="number">選了哪一個數字</param>
    /// <param name="path">選了哪一個資料夾</param>
    /// <param name="startId">是在哪一個動作裡改的（換封存資料夾）：那個動作開始那一筆的流水號；不在動作裡是 0</param>
    public SettingsLogic.Answer LoadChanged(string key, bool? on, int? number, string? path, int startId) =>
        logic.Change(key, on, number, path, startId);

    /// <summary>回復建議值（一項）</summary>
    /// <param name="key">哪一項</param>
    /// <param name="startId">是在哪一個動作裡改的（換封存資料夾）：那個動作開始那一筆的流水號；不在動作裡是 0</param>
    public SettingsLogic.Answer LoadRestored(string key, int startId) =>
        logic.Restore(key, startId);

    /// <summary>全部回復建議值</summary>
    /// <param name="startId">這一次在日誌裡開始那一筆的流水號；沒寫進去是 0</param>
    public SettingsLogic.Answer LoadReverted(int startId) =>
        logic.RevertAll(startId);

    /// <summary>輸入工具金鑰解開一支工具的設定</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="code">貼進來的工具金鑰</param>
    /// <param name="startId">這一次解鎖在日誌裡開始那一筆的流水號；沒寫進去是 0</param>
    public SettingsLogic.Answer LoadUnlocked(string toolNo, string code, int startId) =>
        logic.Unlock(toolNo, code, startId);

    /// <summary>調了表格的版面</summary>
    /// <param name="table">哪一張表</param>
    /// <param name="layout">共用表格交出來的版面 JSON</param>
    public SettingsLogic.Answer LoadArranged(string table, string layout) =>
        logic.Arrange(table, layout);

    /// <summary>鎖回一支工具的設定</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    public SettingsLogic.Answer LoadLocked(string toolNo) =>
        logic.Lock(toolNo);

    #endregion
}
