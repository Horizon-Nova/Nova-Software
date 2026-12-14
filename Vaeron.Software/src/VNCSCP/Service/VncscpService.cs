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

    /// <summary>要一次主畫面：搜得到的機台、本機與機台上的資料夾、終端機、符合搜尋與日期的紀錄、跟著正在跑的那一件走的值，畫面上打的照原樣帶回</summary>
    /// <param name="shown">畫面上現在的那一份；第一次打開是 null</param>
    public VncscpLogic.Board LoadBoard(VncscpLogic.Board? shown) =>
        logic.Main(shown);

    /// <summary>勾或取消一台、按全選：看得到的那幾台的勾（表格已經寫回）</summary>
    /// <param name="shown">看得到的每一台</param>
    public VncscpLogic.Answer LoadChecked(IReadOnlyList<VncscpLogic.MachineRow> shown) =>
        logic.Check(shown);

    /// <summary>改勾上次的</summary>
    public VncscpLogic.Answer LoadCheckedLast() =>
        logic.CheckLast();

    #endregion

    #region 本機的資料夾

    /// <summary>打開這一頁、本機的資料夾有變動：照現在的資料夾再讀一次</summary>
    /// <param name="changed">本機的資料夾有變動時叫它（在系統的執行緒上）</param>
    public VncscpLogic.Answer LoadScanned(Action changed) =>
        logic.Scan("again", string.Empty, changed);

    /// <summary>瀏覽…：換一個本機的資料夾</summary>
    /// <param name="folder">選的資料夾；按了取消是空字串</param>
    /// <param name="changed">本機的資料夾有變動時叫它（在系統的執行緒上）</param>
    public VncscpLogic.Answer LoadFolderPicked(string folder, Action changed) =>
        logic.Scan("folder", folder, changed);

    /// <summary>勾或取消本機的一項、按全選（表格已經寫回）</summary>
    /// <param name="shown">本機清單上的每一項</param>
    public VncscpLogic.Answer LoadLocalChecked(IReadOnlyList<VncscpLogic.EntryRow> shown) =>
        logic.CheckLocal(shown);

    /// <summary>離開這一頁：不再看本機的資料夾</summary>
    public VncscpLogic.Answer LoadLeft() =>
        logic.Leave();

    #endregion

    #region 機台上的資料夾

    /// <summary>點一台機台、再試一次：連過去列出它遠端路徑裡的東西</summary>
    /// <param name="id">那一台的編號</param>
    /// <param name="changed">開始連線、開始讀取時叫一次</param>
    public Task<VncscpLogic.Answer> LoadViewed(int id, Action changed) =>
        logic.Browse(id, null, false, changed);

    /// <summary>位置的一段、清單上的資料夾或磁碟：走進去（列得出的話那一台的遠端路徑跟著換）</summary>
    /// <param name="dir">要看的資料夾</param>
    /// <param name="changed">開始連線、開始讀取時叫一次</param>
    public Task<VncscpLogic.Answer> LoadWalked(string dir, Action changed) =>
        logic.Browse(0, dir, true, changed);

    /// <summary>看機台上的這個資料夾（紀錄裡可能的原因旁邊）、同一個資料夾再列一次：只看，遠端路徑不動</summary>
    /// <param name="id">那一台的編號；0 是正在看的那一台</param>
    /// <param name="dir">要看的資料夾</param>
    /// <param name="changed">開始連線、開始讀取時叫一次</param>
    public Task<VncscpLogic.Answer> LoadLooked(int id, string dir, Action changed) =>
        logic.Browse(id, dir, false, changed);

    /// <summary>勾或取消機台上的一項、按全選（表格已經寫回）</summary>
    /// <param name="shown">機台上的資料夾清單上的每一項</param>
    public VncscpLogic.Answer LoadRemoteChecked(IReadOnlyList<VncscpLogic.EntryRow> shown) =>
        logic.CheckRemote(shown);

    /// <summary>新增資料夾</summary>
    /// <param name="name">打的名稱</param>
    /// <param name="changed">開始連線、開始讀取時叫一次</param>
    public Task<VncscpLogic.Answer> LoadMadeDir(string name, Action changed) =>
        logic.MakeDir(name, changed);

    #endregion

    #region 上傳與下載

    /// <summary>上傳到勾選的機台</summary>
    /// <param name="changed">開始時與每一台結束時叫一次</param>
    public Task<VncscpLogic.Answer> LoadUploaded(Action changed) =>
        logic.Upload(changed);

    /// <summary>從勾選的機台下載</summary>
    /// <param name="mode">本機已有同名的檔時怎麼辦：over 蓋掉、skip 略過；還沒選是空字串</param>
    /// <param name="changed">開始時、每一台列完與結束時叫一次</param>
    public Task<VncscpLogic.Answer> LoadDownloaded(string mode, Action changed) =>
        logic.Download(mode, changed);

    /// <summary>取消一台（表格的取消、右鍵的取消）</summary>
    /// <param name="id">那一台的編號；-1 是沒有對著哪一台</param>
    public VncscpLogic.Answer LoadCancelled(int id) =>
        logic.Cancel(id);

    /// <summary>全部取消</summary>
    public VncscpLogic.Answer LoadCancelledAll() =>
        logic.Cancel(0);

    #endregion

    #region 終端機

    /// <summary>終端機按了 Enter：那一行交給那一台執行</summary>
    /// <param name="id">哪一台</param>
    /// <param name="line">打的那一行，照原樣</param>
    /// <param name="changed">那一行接上去時叫一次</param>
    public Task<VncscpLogic.Answer> LoadCommanded(int id, string line, Action changed) =>
        logic.Command(id, line, changed);

    /// <summary>終端機按了 Ctrl＋C：中斷正在跑的那一行</summary>
    /// <param name="id">哪一台</param>
    public VncscpLogic.Answer LoadBroken(int id) =>
        logic.Break(id);

    #endregion

    #region 基本 CRUD 操作

    /// <summary>加入一台</summary>
    /// <param name="data">新增機台那一列打的字</param>
    public VncscpLogic.Answer LoadAdded(VncscpLogic.MachineInput data) =>
        logic.Add(data);

    /// <summary>機台那一列的一格改完（Enter 或離開那一格）</summary>
    /// <param name="id">那一台的編號</param>
    /// <param name="field">哪一格：name、ip、port、secret、path</param>
    /// <param name="value">打的字</param>
    public VncscpLogic.Answer LoadCellEdited(int id, string field, string value) =>
        logic.EditCell(id, field, value);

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

    #endregion
}
