using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;
using ProcessMonitor.Core;
using ProcessMonitor.Logic;

namespace ProcessMonitor.Store;

/// <summary>軟體監控唯一碰資料庫的型別</summary>
/// <remarks>讀走 vw_monitor 一支，寫才碰 monitor；每一次呼叫現查，先後照 vw_monitor 的 type、sort。
/// 量到的每一個軟體與專注對話框上選的在同一個交易裡用 set_config('monitor.ask', …, true) 交進去，現在專注誰、誰讓給它、誰沒有回應、每一個軟體的狀態都是 vw_monitor 算的，這裡不篩。連線字串由平台交給畫面（IData），畫面再交給這裡。</remarks>
public class MonitorStore(string connection)
{
    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = Database.Open(connection);

    #region 統一的查詢來源

    /// <summary>軟體監控讀得到的每一列，照 type、sort 排</summary>
    private IQueryable<vw_monitor> ValidRows() =>
        Db.vw_monitors.AsNoTracking().OrderBy(row => row.type).ThenBy(row => row.sort);

    #endregion

    #region 專用查詢方法

    /// <summary>單一：路徑（不分大小寫）或表名是 key 的那幾列（專注、上次專注與它的排除項目、版面），與優先順序的六階；沒有交量到的軟體</summary>
    /// <param name="key">軟體的路徑，或表名（program、net）</param>
    public List<vw_monitor> QueryItem(string key) =>
        [.. ValidRows().Where(row => row.row_key == key.ToLowerInvariant() || row.type == "level")];

    /// <summary>列表：把量到的每一個軟體與對話框上選的交給 vw_monitor，讀回它算好的每一列</summary>
    /// <param name="ask">量到的每一個軟體、這台電腦的事實、對話框上選的</param>
    public List<vw_monitor> QueryItems(MonitorLogic.AskItem ask)
    {
        var asked = JsonSerializer.Serialize(ask);

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config('monitor.ask', {asked}, true)");

        var rows = ValidRows().ToList();

        scope.Commit();

        return rows;
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>monitor 唯一的寫入：流水號是 0 的新增一列，寫進去拿得到流水號；不是 0 的整列換掉（建立的時刻不動）。發生過的事只新增</summary>
    /// <remarks>寫入方法照資料表開，不照功能開；專注、排除、改動、改回去、沒有回應、恢復、停止、版面都呼叫這一支。</remarks>
    /// <param name="rows">要寫進去的每一列</param>
    public void InsertMonitorList(IReadOnlyList<monitor> rows)
    {
        Db.monitors.AddRange(rows.Where(row => row.id == 0));

        rows.Where(row => row.id != 0).ToList().ForEach(row => Db.Entry(Db.monitors.Update(row).Entity).Property(one => one.created_at).IsModified = false);

        Db.SaveChanges();
    }

    #endregion
}
