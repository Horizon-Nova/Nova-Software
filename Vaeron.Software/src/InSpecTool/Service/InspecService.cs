using HelixStudio.Contract;
using InSpecTool.Logic;
using InSpecTool.Store;

namespace InSpecTool.Service;

/// <summary>InSpecTool 的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 交回的那一份 Model 或 Answer 原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼，那些在 Logic；不碰資料庫、檔案，也不碰畫面。</remarks>
/// <param name="connection">平台塞給這支工具的資料庫連線</param>
/// <param name="archive">平台塞給這支工具的封存</param>
public class InspecService(string connection, IArchiveReader archive)
{
    private readonly InspecLogic logic = new(new InspecStore(connection), archive);

    #region 量測

    /// <summary>量測頁打開：沒有收尾的那幾次記下來，InSpec 寫入的檔所在的資料夾建起來</summary>
    public InspecLogic.Answer LoadOpen() =>
        logic.Open();

    /// <summary>照 vw_inspec 擺一次量測頁</summary>
    /// <param name="typed">畫面上現在的那一份；第一次打開是 null</param>
    /// <param name="how">左邊每一格與條碼怎麼來：空字串照畫面、barcode 照條碼、fields 條碼跟著欄位、scan 剛掃完</param>
    /// <param name="barcode">條碼框換成的字；null 照畫面上的</param>
    /// <param name="recent">重讀最近執行</param>
    /// <param name="ran">跑完的那一次；不是跑完是 null</param>
    public InspecLogic.MeasureModel LoadPage(InspecLogic.MeasureModel? typed, string how, string? barcode, bool recent, InspecLogic.Answer? ran) =>
        logic.Page(typed, how, barcode, recent, ran);

    /// <summary>開始重新查找：清單寫查找中</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadScanning(InspecLogic.MeasureModel typed) =>
        logic.Scanning(typed);

    /// <summary>重新查找：在背景掃搜尋資料夾，記下掃到的</summary>
    public Task<InspecLogic.Answer> LoadScan() =>
        logic.Scan();

    /// <summary>最近執行換了搜尋或日子</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="keyword">搜尋框的字</param>
    /// <param name="from">開始日期框的字</param>
    /// <param name="to">結束日期框的字</param>
    public InspecLogic.MeasureModel LoadSearched(InspecLogic.MeasureModel typed, string keyword, string from, string to) =>
        logic.Search(typed, keyword, from, to);

    /// <summary>記下左欄寬或最近執行那張表的版面</summary>
    /// <param name="key">leftWidth／recentLayout</param>
    /// <param name="number">新的數字；不是數字是 null</param>
    /// <param name="value">新的文字；不是文字是 null</param>
    public InspecLogic.Answer LoadRemember(string key, decimal? number, string? value) =>
        logic.Remember(key, number, value);

    /// <summary>開始執行：左邊不能改</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadRunning(InspecLogic.MeasureModel typed) =>
        logic.Running(typed);

    /// <summary>確認視窗蓋上來（或在裡面打字）</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="name">欄位名稱</param>
    /// <param name="prompt">InSpec 的提示文字</param>
    /// <param name="value">條碼帶出來的值，或打的字</param>
    public InspecLogic.MeasureModel LoadAsking(InspecLogic.MeasureModel typed, string name, string prompt, string value) =>
        logic.Asking(typed, name, prompt, value);

    /// <summary>確認填入</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadConfirmed(InspecLogic.MeasureModel typed) =>
        logic.Confirm(typed);

    /// <summary>確認視窗拿掉</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadAsked(InspecLogic.MeasureModel typed) =>
        logic.Asked(typed);

    /// <summary>執行量測</summary>
    /// <param name="typed">按下執行那一刻畫面上的那一份</param>
    /// <param name="program">選的那一支量測程式</param>
    /// <param name="confirm">「先確認再填」時問操作員；按了停止是 null</param>
    public Task<InspecLogic.Answer> LoadRun(InspecLogic.MeasureModel typed, InspecLogic.ProgramItem program, Func<string, string, string, string?> confirm) =>
        logic.Run(typed, program, confirm);

    /// <summary>停止：關掉這一次的 InSpec、不歸檔</summary>
    public InspecLogic.Answer LoadStop() =>
        logic.Stop();

    /// <summary>關掉這次的結果</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.MeasureModel LoadClosed(InspecLogic.MeasureModel typed) =>
        logic.Close(typed);

    /// <summary>勾了或取消結果左下角的勾選框：記下下次跑完要不要顯示結果</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.Answer LoadDisplay(InspecLogic.MeasureModel typed) =>
        logic.Display(typed);

    /// <summary>InSpec 寫入了：每一筆記下來</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public InspecLogic.Answer LoadReceive(InspecLogic.MeasureModel typed) =>
        logic.Receive(typed);

    /// <summary>InSpec 寫入的檔收不下來：原因蓋在整頁上</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="answer">收下那一步交回的</param>
    public InspecLogic.MeasureModel LoadRefused(InspecLogic.MeasureModel typed, InspecLogic.Answer answer) =>
        logic.Refused(typed, answer);

    #endregion

    #region 歸檔視窗

    /// <summary>等著歸檔的第一筆</summary>
    /// <param name="typed">歸檔視窗上現在的那一份；剛打開是 null</param>
    public InspecLogic.ManualModel LoadPending(InspecLogic.ManualModel? typed) =>
        logic.Pending(typed);

    /// <summary>歸檔視窗打著料號</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadPart(InspecLogic.ManualModel typed) =>
        logic.Part(typed);

    /// <summary>歸檔視窗自己改了路徑</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadWhere(InspecLogic.ManualModel typed) =>
        logic.Where(typed);

    /// <summary>歸檔視窗選了檔</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    /// <param name="file">選的檔</param>
    public InspecLogic.ManualModel LoadPicked(InspecLogic.ManualModel typed, string file) =>
        logic.Pick(typed, file);

    /// <summary>歸檔到路徑</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.Answer LoadExport(InspecLogic.ManualModel typed) =>
        logic.Export(typed);

    /// <summary>按下歸檔之後的歸檔視窗</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    /// <param name="answer">歸檔交回的</param>
    public InspecLogic.ManualModel LoadExported(InspecLogic.ManualModel typed, InspecLogic.Answer answer) =>
        logic.Exported(typed, answer);

    /// <summary>複製內容</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.ManualModel LoadCopied(InspecLogic.ManualModel typed) =>
        logic.Copied(typed);

    /// <summary>不歸檔</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public InspecLogic.Answer LoadSkip(InspecLogic.ManualModel typed) =>
        logic.Skip(typed);

    #endregion

    #region 設定

    /// <summary>照 vw_inspec 擺一次設定這一節</summary>
    /// <param name="typed">設定這一節現在的那一份；剛顯示出來是 null</param>
    /// <param name="answer">剛剛存的那一個動作交回的；沒有是 null</param>
    /// <param name="keep">欄位結構留著畫面上那幾列</param>
    public InspecLogic.SetupModel LoadSetup(InspecLogic.SetupModel? typed, InspecLogic.Answer? answer, bool keep) =>
        logic.Setup(typed, answer, keep);

    /// <summary>平台設定的搜尋字換了</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="query">搜尋字</param>
    /// <param name="words">畫面上每一項與每一群寫死的字</param>
    public InspecLogic.SetupModel LoadFound(InspecLogic.SetupModel typed, string query, IReadOnlyDictionary<string, string> words) =>
        logic.Find(typed, query, words);

    /// <summary>改一項設定</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="key">哪一項</param>
    /// <param name="picked">從選資料夾視窗選的路徑；沒有選是 null</param>
    public InspecLogic.Answer LoadChange(InspecLogic.SetupModel typed, string key, string? picked = null) =>
        logic.Change(typed, key, picked);

    /// <summary>新增一個欄位</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public InspecLogic.SetupModel LoadAdded(InspecLogic.SetupModel typed) =>
        logic.Add(typed);

    /// <summary>改了一個欄位</summary>
    /// <param name="row">改了的那一列</param>
    public InspecLogic.Answer LoadSave(InspecLogic.RowItem row) =>
        logic.Save(row);

    /// <summary>上移或下移一個欄位</summary>
    /// <param name="id">那一欄的編號</param>
    /// <param name="up">上移；false 是下移</param>
    public InspecLogic.Answer LoadMove(int id, bool up) =>
        logic.Move(id, up);

    /// <summary>移除一個欄位</summary>
    /// <param name="id">那一欄的編號</param>
    public InspecLogic.Answer LoadDrop(int id) =>
        logic.Drop(id);

    /// <summary>鎖定之前存下還沒存的</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public InspecLogic.Answer LoadFlush(InspecLogic.SetupModel typed) =>
        logic.Flush(typed);

    #endregion
}
