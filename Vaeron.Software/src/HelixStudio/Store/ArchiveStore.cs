using System.Text.Json;
using HelixStudio.Core;
using HelixStudio.Logic;
using Microsoft.EntityFrameworkCore;
using Models.HelixStudio;

namespace HelixStudio.Store;

/// <summary>封存這個主題唯一碰資料庫與封存資料夾的型別</summary>
/// <remarks>
/// 讀走 vw_archive 一支，寫才碰 archive；每一次呼叫現查，先後照 vw_archive。
/// 封存資料夾在哪裡、裡面有哪些檔、日期範圍，資料庫看不到：查之前在同一個交易裡用 set_config('archive.ask', …, true) 交進去，由 vw_archive 算。檔的讀寫交給 Core.Shelf，這裡只轉手。
/// </remarks>
public class ArchiveStore
{
    /// <summary>平台的資料庫</summary>
    private HelixStudioDbContext Db { get; } = Database.Open();

    #region 統一的查詢來源

    /// <summary>封存讀得到的每一列：整份、該封存的月份、每一個封存檔</summary>
    private IQueryable<vw_archive> ValidRows() =>
        Db.vw_archives.AsNoTracking().OrderByDescending(row => row.type).ThenBy(row => row.sort);

    #endregion

    #region 專用查詢方法

    /// <summary>單一：整份那一列（封存資料夾、讀不到的月份、已封存那一行）與某一個該封存的月份（含檔的內容與寫進去的每一列的流水號）</summary>
    /// <param name="ask">交給資料庫的：資料夾連不連得到、裡面的檔、日期範圍</param>
    /// <param name="month">那一個月；只要整份那一列是 null</param>
    public List<vw_archive> QueryItem(ArchiveLogic.AskItem ask, DateOnly? month) =>
        Asked(ask, () => [.. ValidRows().Where(row => row.type == "total" || (row.type == "due" && row.month == month))]);

    /// <summary>列表：整份那一列、每一個封存檔、讀不到檔的每一個月，要的話連該封存的每一個月（不帶內容）</summary>
    /// <param name="ask">交給資料庫的：資料夾連不連得到、裡面的檔、日期範圍</param>
    /// <param name="due">連該封存的月份一起要（平台開起來封存時）；讀封存、搬資料夾時不要，資料庫就不去算</param>
    public List<vw_archive> QueryItems(ArchiveLogic.AskItem ask, bool due) =>
        Asked(ask, () => [.. ValidRows()
            .Where(row => row.type == "total" || row.type == "file" || row.type == "gone" || (due && row.type == "due"))
            .Select(row => new vw_archive
            {
                type = row.type,
                folder = row.folder,
                month = row.month,
                month_text = row.month_text,
                file_name = row.file_name,
                path = row.path,
                records = row.records,
                present = row.present,
                covered = row.covered,
                lost_text = row.lost_text,
                unreachable = row.unreachable,
                archived_text = row.archived_text,
                down_text = row.down_text,
                reason_text = row.reason_text,
                sort = row.sort,
            })]);

    /// <summary>封存資料夾：設定的 archiveDir 現在的值，照設定的 vw_setting 讀（不讀 setting 表）</summary>
    public string QueryShelf() =>
        Db.vw_settings.AsNoTracking()
            .Where(row => row.type == "setting" && row.setting_key == "archiveDir")
            .Select(row => row.path)
            .FirstOrDefault() ?? string.Empty;

    /// <summary>封存資料夾連不連得到、裡面每一個封存檔</summary>
    /// <param name="folder">封存資料夾</param>
    public (bool Reachable, List<(string Name, long Bytes)> Files) QueryFolder(string folder) =>
        Shelf.List(folder);

    /// <summary>幾個封存檔裡某一個主題的每一列（JSON 陣列），與讀不開的那幾個檔各自的錯誤（剛好被刪掉、壞掉）</summary>
    /// <param name="paths">每一個封存檔的完整路徑</param>
    /// <param name="table">哪一個主題</param>
    public (string Rows, List<Exception> Faults) QueryRows(IReadOnlyList<string> paths, string table) =>
        Shelf.Rows(paths, table);

    /// <summary>現在登入 Windows 的 網域\帳號</summary>
    public string QueryAccount() =>
        Device.Account();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>archive 唯一的寫入：流水號是 0 的新增一列；不是 0 的整列換掉（建立的時刻不動）。封存只新增；寫進一列 month 的那一刻，資料庫照它的 row_ids 請每個主題移掉寫進檔的那幾列</summary>
    /// <param name="rows">要寫進去的每一件</param>
    public void InsertArchiveList(IReadOnlyList<archive> rows)
    {
        Db.archives.AddRange(rows.Where(row => row.id == 0));

        rows.Where(row => row.id != 0).ToList().ForEach(row => Db.Entry(Db.archives.Update(row).Entity).Property(one => one.created_at).IsModified = false);

        Db.SaveChanges();
    }

    /// <summary>寫一個月的封存檔；回寫好的檔有多大</summary>
    /// <param name="path">檔的完整路徑</param>
    /// <param name="content">檔的內容</param>
    public long InsertFile(string path, string content) =>
        Shelf.Write(path, content);

    /// <summary>封存檔放進新資料夾（從舊資料夾搬過去）；搬不成回原因與那一個錯誤（已經搬過去的搬回來）</summary>
    /// <param name="paths">每一個封存檔的完整路徑</param>
    /// <param name="folder">新的封存資料夾</param>
    public (string Reason, Exception? Fault) InsertFolder(IReadOnlyList<string> paths, string folder) =>
        Shelf.Move(paths, folder);

    #endregion

    #region 交給資料庫

    /// <summary>在同一個交易裡把資料夾的樣子與日期範圍交給資料庫，再查</summary>
    /// <param name="ask">交給資料庫的</param>
    /// <param name="query">那一次查詢</param>
    private List<vw_archive> Asked(ArchiveLogic.AskItem ask, Func<List<vw_archive>> query)
    {
        var json = JsonSerializer.Serialize(ask);

        using var scope = Db.Database.BeginTransaction();

        Db.Database.ExecuteSql($"SELECT set_config('archive.ask', {json}, true)");

        var rows = query();

        scope.Commit();

        return rows;
    }

    #endregion
}
