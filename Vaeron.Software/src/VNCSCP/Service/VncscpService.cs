using HelixStudio.Contract;
using VNCSCP.Logic;
using VNCSCP.Store;

namespace VNCSCP.Service;

/// <summary>VNCSCP 的傳遞：畫面收到的值換成 Logic 收的形狀交過去，Logic 的結果原樣交回畫面</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼、連哪一台，那些在 Logic；不碰資料庫也不碰畫面。連線字串、保險箱與封存是平台塞給畫面的。</remarks>
public class VncscpService(string connection, ISecrets secrets, IArchiveReader archive)
{
    private readonly VncscpLogic logic = new(new VncscpStore(connection), secrets, archive);

    #region 主畫面

    /// <summary>要一次主畫面：來源、搜得到的機台、符合搜尋與日期的紀錄、跟著正在跑的那一件走的值，畫面上打的照原樣帶回</summary>
    /// <param name="shown">畫面上現在的那一份；第一次打開是 null</param>
    public VncscpLogic.Board LoadBoard(VncscpLogic.Board? shown) =>
        logic.Main(shown);

    /// <summary>勾或取消一台、按全選：看得到的那幾台的勾（表格已經寫回）</summary>
    /// <param name="shown">看得到的每一台</param>
    public VncscpLogic.Answer LoadChecked(IReadOnlyList<VncscpLogic.MachineRow> shown) =>
        logic.Check(shown);

    /// <summary>改勾上次送的</summary>
    public VncscpLogic.Answer LoadCheckedLast() =>
        logic.CheckLast();

    #endregion

    #region 來源

    /// <summary>打開這一頁、來源資料夾有變動、送之前：照現在的來源再讀一次</summary>
    /// <param name="changed">來源資料夾有變動時叫它（在系統的執行緒上）</param>
    public VncscpLogic.Answer LoadScanned(Action changed) =>
        logic.Scan("again", [], changed);

    /// <summary>選資料夾：讀它（含子資料夾）</summary>
    /// <param name="folders">選的資料夾；按了取消是空的</param>
    /// <param name="changed">來源資料夾有變動時叫它（在系統的執行緒上）</param>
    public VncscpLogic.Answer LoadFolderPicked(IReadOnlyList<string> folders, Action changed) =>
        logic.Scan("folder", folders, changed);

    /// <summary>選檔案：只讀挑的那幾個</summary>
    /// <param name="paths">挑的每一個檔的完整路徑；按了取消是空的</param>
    /// <param name="changed">來源資料夾有變動時叫它（挑檔案時不看）</param>
    public VncscpLogic.Answer LoadFilesPicked(IReadOnlyList<string> paths, Action changed) =>
        logic.Scan("files", paths, changed);

    /// <summary>離開這一頁：不再看來源資料夾</summary>
    public VncscpLogic.Answer LoadLeft() =>
        logic.Leave();

    #endregion

    #region 送出與測試

    /// <summary>送到勾選的機台</summary>
    /// <param name="changed">開始時與每一台結束時叫一次</param>
    public Task<VncscpLogic.Answer> LoadSent(Action changed) =>
        logic.Send(changed);

    /// <summary>測試連線</summary>
    /// <param name="changed">開始時與每一台結束時叫一次</param>
    public Task<VncscpLogic.Answer> LoadTested(Action changed) =>
        logic.Test(changed);

    /// <summary>取消一台（表格的取消、右鍵的取消）</summary>
    /// <param name="row">那一台</param>
    public VncscpLogic.Answer LoadCancelled(object? row) =>
        logic.Cancel(row is VncscpLogic.MachineRow one ? one.id : -1);

    /// <summary>全部取消</summary>
    public VncscpLogic.Answer LoadCancelledAll() =>
        logic.Cancel(0);

    #endregion

    #region 機台上的資料夾

    /// <summary>瀏覽一台機台上的資料夾（瀏覽…、分頁、位置、清單上的資料夾、重新整理、看機台上的這個資料夾）</summary>
    /// <param name="id">那一台的編號；0 是正在看的那一台（還沒看過是第一台勾選的）</param>
    /// <param name="dir">要看的資料夾；null 是從那一台現在的遠端路徑開始</param>
    /// <param name="changed">開始連線、開始讀取時叫一次</param>
    public Task<VncscpLogic.Answer> LoadBrowsed(int id, string? dir, Action changed) =>
        logic.Browse(id, dir, changed);

    /// <summary>新增資料夾</summary>
    /// <param name="name">打的名稱</param>
    /// <param name="changed">開始讀取時叫一次</param>
    public Task<VncscpLogic.Answer> LoadMadeDir(string name, Action changed) =>
        logic.MakeDir(name, changed);

    /// <summary>設成遠端路徑：正在看的資料夾</summary>
    public VncscpLogic.Answer LoadUsedHere() =>
        logic.UseHere();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>加入一台</summary>
    /// <param name="data">新增機台那一列打的字</param>
    public VncscpLogic.Answer LoadAdded(VncscpLogic.MachineInput data) =>
        logic.Add(data);

    /// <summary>編輯一台：帶出它現在的名稱、IP、Port、VNC 密碼</summary>
    /// <param name="id">那一台的編號</param>
    public VncscpLogic.Answer LoadEditing(int id) =>
        logic.Edit(id);

    /// <summary>存編輯的那一台</summary>
    /// <param name="id">那一台的編號</param>
    /// <param name="data">新增機台那一列打的字</param>
    public VncscpLogic.Answer LoadSaved(int id, VncscpLogic.MachineInput data) =>
        logic.Save(id, data);

    /// <summary>要移除一台：先問</summary>
    /// <param name="id">那一台的編號</param>
    public VncscpLogic.Answer LoadRemoving(int id) =>
        logic.AskRemove(id);

    /// <summary>移除一台</summary>
    /// <param name="id">那一台的編號</param>
    public VncscpLogic.Answer LoadRemoved(int id) =>
        logic.Remove(id);

    /// <summary>新增機台那一列打字：打的是填錯的那一格，那一格的錯就拿掉；剛加入的那一句換回說明</summary>
    /// <param name="shown">那一列底下現在的結果；還沒按加入是 null</param>
    /// <param name="field">打字的那一格</param>
    public VncscpLogic.Answer? LoadTyped(VncscpLogic.Answer? shown, string field) =>
        logic.Typed(shown, field);

    /// <summary>改一台的遠端路徑：表格裡那一格打完字（Enter 或離開）</summary>
    /// <param name="row">那一台</param>
    /// <param name="path">打的字</param>
    public VncscpLogic.Answer LoadPathChanged(object? row, string? path) =>
        logic.ChangePath(row is VncscpLogic.MachineRow one ? one.id : 0, $"{path}");

    #endregion
}
