using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace ProcessMonitor.Store;

/// <summary>軟體監控唯一碰資料庫的型別</summary>
/// <remarks>讀走 vw_monitor 一支，寫才碰 monitor；每一次呼叫現查，先後 vw_monitor 已經排好。連線字串由平台交給畫面（IData），畫面再交給這裡。</remarks>
public class MonitorStore(string connection)
{
    #region 統一的查詢來源

    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = new(
        new DbContextOptionsBuilder<HelixStudioDbContext>()
            .UseNpgsql(connection)
            .Options);

    /// <summary>軟體監控讀得到的每一列：現在專注的那一個、還沒改回去的改動、沒有回應的、每一張表的版面</summary>
    private IQueryable<vw_monitor> ValidRows() =>
        Db.vw_monitors.AsNoTracking();

    #endregion

    #region 專用查詢方法

    /// <summary>單一：路徑完全相同（不分大小寫）的那一個軟體的改動與沒有回應，與現在專注的那一個</summary>
    /// <param name="exePath">那一個軟體的路徑</param>
    public List<vw_monitor> QueryItem(string exePath) =>
        [.. ValidRows().Where(row => row.type == "focus" || row.exe_path!.ToLower() == exePath.ToLower())];

    /// <summary>列表：每一列</summary>
    public List<vw_monitor> QueryItems() =>
        [.. ValidRows()];

    #endregion

    #region 基本 CRUD 操作

    /// <summary>monitor 唯一的寫入：只新增（發生過的事不改）</summary>
    /// <remarks>寫入方法照資料表開，不照功能開；專注、改動、改回去、沒有回應、恢復、停止、版面都呼叫這一支。</remarks>
    /// <param name="rows">要寫進去的每一列</param>
    public void InsertMonitorList(IReadOnlyList<monitor> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        Db.monitors.AddRange(rows);
        Db.SaveChanges();
    }

    #endregion
}
