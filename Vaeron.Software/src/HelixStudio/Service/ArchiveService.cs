using HelixStudio.Contract;
using HelixStudio.Logic;
using HelixStudio.Store;

namespace HelixStudio.Service;

/// <summary>封存這個主題的傳遞：畫面與工具收到的值換成 Logic 收的形狀交過去，Logic 的結果原樣交回去</summary>
/// <remarks>只傳資料：不決定要查什麼、算什麼、寫什麼，那些在 Logic；不碰資料庫、檔案也不碰畫面。</remarks>
public class ArchiveService
{
    private readonly ArchiveLogic logic = new(new ArchiveStore());

    #region 封存

    /// <summary>平台開起來：該封存的月份</summary>
    public List<string> LoadDue() =>
        logic.Due();

    /// <summary>平台開起來時封存過完的月份</summary>
    public ArchiveLogic.Answer LoadArchived() =>
        logic.Archive();

    /// <summary>畫面讀紀錄：日期範圍涵蓋到的封存月份</summary>
    /// <param name="table">哪一張紀錄表</param>
    /// <param name="from">開始日期</param>
    /// <param name="to">結束日期</param>
    public ArchiveLogic.ReadView LoadRead(string table, DateOnly? from, DateOnly? to) =>
        logic.Read(table, from, to);

    /// <summary>現在的封存資料夾</summary>
    public string LoadFolder() =>
        logic.Folder();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>換封存資料夾：封存檔搬過去</summary>
    /// <param name="target">新的封存資料夾</param>
    public ArchiveLogic.Answer LoadMoved(string target) =>
        logic.Move(target);

    #endregion
}
