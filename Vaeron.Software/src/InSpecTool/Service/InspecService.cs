using HelixStudio.Contract;
using InSpecTool.Logic;
using InSpecTool.Store;

namespace InSpecTool.Service;

/// <summary>InSpecTool 的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 交回的那一份 Model 原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼，那些在 Logic；不碰資料庫、檔案，也不碰畫面。</remarks>
/// <param name="connection">平台塞給這支工具的資料庫連線</param>
/// <param name="archive">平台塞給這支工具的封存</param>
public class InspecService(string connection, IArchiveReader archive)
{
    private readonly InspecLogic logic = new(new InspecStore(connection), archive);

    #region 量測

    /// <summary>量測頁顯示出來：照 vw_inspec 擺一次</summary>
    /// <param name="typed">畫面上現在的那一份；第一次打開是 null</param>
    public InspecLogic.MeasureModel LoadMeasure(InspecLogic.MeasureModel? typed) =>
        logic.Measure(typed);

    /// <summary>照 vw_inspec 再擺一次（歸檔視窗歸檔了、關掉了）</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadPage(InspecLogic.MeasureModel typed) =>
        logic.Page(typed);

    /// <summary>條碼停手後解析、或改了一個欄位離開那一格</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="barcode">條碼框裡的字；改了欄位是 null</param>
    public InspecLogic.MeasureModel LoadFilled(InspecLogic.MeasureModel typed, string? barcode) =>
        logic.Fill(typed, barcode);

    /// <summary>清除條碼與每一個欄位</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadCleared(InspecLogic.MeasureModel typed) =>
        logic.Clear(typed);

    /// <summary>開始重新查找：清單寫查找中</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadScanning(InspecLogic.MeasureModel typed) =>
        logic.Scanning(typed);

    /// <summary>重新查找：掃一次搜尋資料夾，再照欄位現在的值找</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public Task<InspecLogic.MeasureModel> LoadScanned(InspecLogic.MeasureModel typed) =>
        logic.Scan(typed);

    /// <summary>最近執行那張表的工具列換了搜尋或日子、按了重試</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="keyword">搜尋框的字</param>
    /// <param name="from">開始日期框的字（原樣）</param>
    /// <param name="to">結束日期框的字（原樣）</param>
    public InspecLogic.MeasureModel LoadSearched(InspecLogic.MeasureModel typed, string keyword, string from, string to) =>
        logic.Search(typed, keyword, from, to);

    /// <summary>拖完中間的分隔、調了最近執行那張表：記下來</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="key">leftWidth／recentLayout</param>
    /// <param name="number">新的數字；不是數字是 null</param>
    /// <param name="value">新的文字；不是文字是 null</param>
    public InspecLogic.MeasureModel LoadRemembered(InspecLogic.MeasureModel typed, string key, decimal? number, string? value) =>
        logic.Remember(typed, key, number, value);

    /// <summary>開始執行：左邊不能改</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadRunning(InspecLogic.MeasureModel typed) =>
        logic.Running(typed);

    /// <summary>執行量測：InSpec 跑完讀回結果才歸檔</summary>
    /// <param name="typed">按下執行那一刻畫面上的那一份</param>
    /// <param name="program">選的那一支量測程式</param>
    /// <param name="confirm">「先確認再填」時問操作員：欄位名稱、提示文字、條碼帶出來的值 → 確認後的值；按了停止是 null</param>
    public Task<InspecLogic.MeasureModel> LoadRun(InspecLogic.MeasureModel typed, InspecLogic.ProgramItem program, Func<string, string, string, string?> confirm) =>
        logic.Run(typed, program, confirm);

    /// <summary>停止：不歸檔，關掉 InSpec</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadStopped(InspecLogic.MeasureModel typed) =>
        logic.Stop(typed);

    /// <summary>InSpec 問到先確認再填的欄位、在確認視窗裡打字：確認視窗蓋上來</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="name">欄位名稱</param>
    /// <param name="prompt">InSpec 的提示文字</param>
    /// <param name="value">條碼帶出來的值，或打的字</param>
    public InspecLogic.MeasureModel LoadAsking(InspecLogic.MeasureModel typed, string name, string prompt, string value) =>
        logic.Asking(typed, name, prompt, value);

    /// <summary>確認填入：值是空的不送</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadConfirmed(InspecLogic.MeasureModel typed) =>
        logic.Confirm(typed);

    /// <summary>確認填入了：確認視窗拿掉</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadAsked(InspecLogic.MeasureModel typed) =>
        logic.Asked(typed);

    /// <summary>關掉這次的結果</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadClosed(InspecLogic.MeasureModel typed) =>
        logic.Close(typed);

    /// <summary>InSpec 寫入了：每一筆記下來，再照 vw_inspec 擺一次</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadReceived(InspecLogic.MeasureModel typed) =>
        logic.Receive(typed, null);

    #endregion

    #region 歸檔視窗

    /// <summary>等著歸檔的第一筆</summary>
    /// <param name="typed">歸檔視窗上現在的那一份；剛打開是 null</param>
    public InspecLogic.ManualModel LoadPending(InspecLogic.ManualModel? typed) =>
        logic.Pending(typed);

    /// <summary>打著料號：路徑跟著換，不記下來</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadPart(InspecLogic.ManualModel typed) =>
        logic.Part(typed);

    /// <summary>自己改了路徑</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadWhere(InspecLogic.ManualModel typed) =>
        logic.Where(typed);

    /// <summary>選了檔：路徑與料號照它帶出來，不記下來</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    /// <param name="file">選的檔</param>
    public InspecLogic.ManualModel LoadPicked(InspecLogic.ManualModel typed, string file) =>
        logic.Pick(typed, file);

    /// <summary>歸檔到路徑：寫不成留在這一筆、帶著原因，寫成了換下一筆</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadExported(InspecLogic.ManualModel typed) =>
        logic.Export(typed);

    /// <summary>複製了內容</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadCopied(InspecLogic.ManualModel typed) =>
        logic.Copied(typed);

    /// <summary>不歸檔這一筆，換下一筆</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadSkipped(InspecLogic.ManualModel typed) =>
        logic.Skip(typed);

    #endregion

    #region 設定

    /// <summary>設定這一節：每一項設定與欄位結構</summary>
    public InspecLogic.SetupModel LoadSetup() =>
        logic.Setup();

    /// <summary>平台設定的搜尋字換了：只留搜到的那幾項，記下搜到幾項</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="query">平台交來的搜尋字；空字串是不篩</param>
    /// <param name="words">畫面上每一項與每一群寫死的字，照設定代碼或群組代碼</param>
    public InspecLogic.SetupModel LoadFound(InspecLogic.SetupModel typed, string query, IReadOnlyDictionary<string, string> words) =>
        logic.Find(typed, query, words);

    #endregion

    #region 基本 CRUD 操作

    /// <summary>改一項設定</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="key">哪一項</param>
    /// <param name="picked">從選資料夾視窗選的路徑；沒有選是 null</param>
    public InspecLogic.SetupModel LoadChanged(InspecLogic.SetupModel typed, string key, string? picked = null) =>
        logic.Change(typed, key, picked);

    /// <summary>新增一個欄位：最下面多一列</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public InspecLogic.SetupModel LoadAdded(InspecLogic.SetupModel typed) =>
        logic.Add(typed);

    /// <summary>改了一個欄位：當場寫下來</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="row">改了的那一列</param>
    public InspecLogic.SetupModel LoadSaved(InspecLogic.SetupModel typed, InspecLogic.RowItem row) =>
        logic.Save(typed, row);

    /// <summary>上移或下移一個欄位</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="id">那一欄的編號</param>
    /// <param name="up">上移；false 是下移</param>
    public InspecLogic.SetupModel LoadMoved(InspecLogic.SetupModel typed, int id, bool up) =>
        logic.Move(typed, id, up);

    /// <summary>移除一個欄位</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="id">那一欄的編號</param>
    public InspecLogic.SetupModel LoadDropped(InspecLogic.SetupModel typed, int id) =>
        logic.Drop(typed, id);

    /// <summary>鎖定之前：還沒存的存起來</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public InspecLogic.SetupModel LoadFlushed(InspecLogic.SetupModel typed) =>
        logic.Flush(typed);

    #endregion
}
