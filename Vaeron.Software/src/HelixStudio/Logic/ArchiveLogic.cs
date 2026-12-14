using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using HelixStudio.Contract;
using HelixStudio.Store;
using Models.HelixStudio;

namespace HelixStudio.Logic;

/// <summary>封存這個主題的邏輯：平台開起來時封存過完的月份、畫面讀已封存的紀錄、換封存資料夾；查、做、寫回依序寫在裡面</summary>
/// <remarks>
/// 查與寫交給 ArchiveStore，自己不碰資料庫與檔案。該封存哪幾個月、檔名、檔裡放什麼、日期範圍涵蓋到哪幾個檔、哪幾個月讀不到與那一句怎麼寫，都是 vw_archive 算好的；
/// 這裡只照它寫檔、讀檔、搬檔，做完把結果寫回去（寫進一列 month，帶著 vw_archive 給的 row_ids，資料庫就請每個主題把寫進檔的那幾列移掉）。
/// 現在的樣子還要用的列由每個主題自己的 {主題}_archive_rows() 先不交出來，等它們不再要用，之後開 HelixStudio 時寫進那個月的下一個檔。
/// 寫檔、讀檔、搬檔出的錯照實帶回去（faults），由接住結果的那一層記進日誌。
/// </remarks>
public class ArchiveLogic(ArchiveStore store)
{
    #region 封存

    /// <summary>平台開起來：該封存的月份（過完、紀錄還留在資料庫的）；沒有就是零筆</summary>
    public List<string> Due()
    {
        // 封存資料夾，與該封存的月份（只看資料庫裡還留著的紀錄，不看封存資料夾裡有什麼）
        var folder = store.QueryShelf();

        return [.. store.QueryItems(new AskItem { folder = folder }, true)
            .Where(row => row.type == "due")
            .Select(row => $"{row.month_text}")];
    }

    /// <summary>平台開起來時封存：該封存的每一個月，照 vw_archive 的檔名與內容寫成一個檔，寫好才記下那個月封存好了與寫進檔的每一列（資料庫隨即請每個主題把那幾列移掉）；寫不成就停在那個月，紀錄還留在資料庫，下次開再封存</summary>
    public Answer Archive()
    {
        // 封存資料夾與該封存的每一個月
        var folder = store.QueryShelf();
        var ask = new AskItem { folder = folder };
        var due = store.QueryItems(ask, true).Where(row => row.type == "due").ToList();
        var account = store.QueryAccount();
        var done = new List<string>();
        var errors = new List<Exception>();

        // 沒有封存資料夾（設定還沒補上）就不做
        var faults = new[]
            {
                (Fault: folder.Length == 0, Text: "還沒有設定封存資料夾"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 一個月一個月寫：寫好那個月的檔，才寫回那個月封存好了；寫不成（資料夾連不到、沒有權限、寫好的檔讀不回來）停在那個月，錯誤原文帶回去記進日誌
        try
        {
            // 每一個月寫之前再查一次那個月：檔的內容與寫進去的每一列的流水號是同一次查的；那個月已經沒有該封存的列（例：另一台剛封存過）就跳過
            foreach (var row in due.Where(_ => faults.Count == 0).SelectMany(month => store.QueryItem(ask, month.month).Where(one => one.type == "due")))
            {
                var bytes = store.InsertFile($"{row.path}", $"{row.content}");
                var now = DateTime.UtcNow;

                store.InsertArchiveList([new archive
                {
                    type = "month",
                    month = row.month,
                    file_name = row.file_name,
                    records = row.records,
                    row_ids = row.row_ids,
                    bytes = bytes,
                    account = account,
                    created_at = now,
                    updated_at = now,
                }]);

                done.Add($"{row.month_text}");
            }
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException)
        {
            errors.Add(error);
            faults.Add($"{error.Message}（{string.Join("、", done.DefaultIfEmpty("沒有一個月"))}封存好了，其他的紀錄還在資料庫，下次開 HelixStudio 再封存）");
        }

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one, faults = errors })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"已封存 {string.Join("、", done)}" })
            .First();
    }

    /// <summary>畫面讀紀錄（日誌、工具的紀錄）：日期範圍涵蓋到的封存月份，讀得到的檔讀出那一個主題的每一列；讀不到的月份那一句、資料夾讀不到時最上面那一條、選日期裡不能點的每一個月照 vw_archive 寫的帶回去；讀不開的檔各自的錯誤帶回去記進日誌</summary>
    /// <param name="table">哪一個主題</param>
    /// <param name="from">開始日期；不限是 null</param>
    /// <param name="to">結束日期（含那一天）；不限是 null</param>
    public ReadView Read(string table, DateOnly? from, DateOnly? to)
    {
        // 封存資料夾，與它現在的樣子
        var folder = store.QueryShelf();
        var seen = store.QueryFolder(folder);

        // 交給 vw_archive 算：涵蓋到哪幾個檔、哪幾個月讀不到
        var rows = store.QueryItems(new AskItem
        {
            folder = folder,
            reachable = seen.Reachable,
            files = [.. seen.Files.Select(one => new FileItem { name = one.Name, bytes = one.Bytes })],
            from = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        }, false);
        var total = rows.Where(row => row.type == "total").DefaultIfEmpty(new vw_archive { lost_text = string.Empty, unreachable = false, down_text = string.Empty }).First();

        // 讀得到的那幾個檔（vw_archive 標好涵蓋到、在資料夾裡的）裡這一個主題的每一列
        var value = store.QueryRows([.. rows.Where(row => row.type == "file" && row.covered == true && row.present == true).Select(row => $"{row.path}")], table);

        return new ReadView
        {
            read = new ArchiveRead
            {
                Name = $"archive.{table}",
                Value = value.Rows,
                Lost = $"{total.lost_text}",
                Unreachable = total.unreachable == true,
                Down = $"{total.down_text}",
                Gone = [.. rows.Where(row => row.type == "gone").Select(row => new ArchiveMonth { Month = $"{row.month_text}", Reason = $"{row.reason_text}" })],
            },
            faults = value.Faults,
        };
    }

    /// <summary>設定頁「開啟資料夾」：現在的封存資料夾</summary>
    public string Folder() =>
        store.QueryShelf();

    #endregion

    #region 基本 CRUD 操作

    /// <summary>換封存資料夾：現在的資料夾裡每一個封存檔搬到新的資料夾；新資料夾已經有同名的檔、或搬到一半失敗就整批搬回來，回原因（設定不改）與搬到一半失敗的那一個錯誤</summary>
    /// <param name="target">新的封存資料夾</param>
    public Answer Move(string target)
    {
        // 現在的資料夾與裡面的封存檔
        var folder = store.QueryShelf();
        var seen = store.QueryFolder(folder);
        var rows = store.QueryItems(new AskItem { folder = folder, reachable = seen.Reachable, files = [.. seen.Files.Select(one => new FileItem { name = one.Name, bytes = one.Bytes })] }, false);
        var paths = rows.Where(row => row.type == "file" && row.present == true).Select(row => $"{row.path}").ToList();

        // 搬不成的原因
        var faults = new[]
            {
                (Fault: string.IsNullOrWhiteSpace(target), Text: "沒有選新的資料夾"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 搬：搬不成整批搬回來，原因與錯誤帶回去
        var moved = new[] { target }.Where(_ => faults.Count == 0).Select(one => store.InsertFolder(paths, one)).ToList();

        faults.AddRange(moved.Where(one => one.Reason.Length > 0).Select(one => one.Reason));

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one, faults = [.. moved.Select(two => two.Fault).OfType<Exception>()] })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"已搬 {paths.Count} 個封存檔" })
            .First();
    }

    #endregion

    #region 模型

    /// <summary>交給 vw_archive 的：封存資料夾、連不連得到、裡面每一個封存檔、畫面的日期範圍；屬性名照 vw_archive 讀的 JSON</summary>
    public class AskItem
    {
        /// <summary>封存資料夾：設定的 archiveDir 現在的值；長度照 setting.path</summary>
        [StringLength(32767)]
        public string folder { get; set; } = string.Empty;

        /// <summary>封存資料夾連得到</summary>
        public bool reachable { get; set; }

        /// <summary>資料夾裡的每一個封存檔</summary>
        public List<FileItem> files { get; set; } = [];

        /// <summary>開始日期 YYYY-MM-DD；不限是 null</summary>
        [StringLength(10)]
        public string? from { get; set; }

        /// <summary>結束日期 YYYY-MM-DD；不限是 null</summary>
        [StringLength(10)]
        public string? to { get; set; }
    }

    /// <summary>資料夾裡的一個封存檔</summary>
    public class FileItem
    {
        /// <summary>檔名；長度照 archive.file_name</summary>
        [StringLength(255)]
        public string name { get; set; } = string.Empty;

        /// <summary>多大（位元組）</summary>
        public long bytes { get; set; }
    }

    /// <summary>回給畫面的那一句：寫入動作都回這個形狀</summary>
    public class Answer
    {
        /// <summary>success／error／warning／info</summary>
        [StringLength(7)]
        public string kind { get; set; } = string.Empty;

        /// <summary>提示寫什麼</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>寫檔、搬檔出的錯（整條呼叫堆疊）：接住結果的那一層記進日誌；沒有是零筆</summary>
        [JsonIgnore]
        public List<Exception> faults { get; set; } = [];
    }

    /// <summary>讀已封存的紀錄：交給畫面的那一份，與讀不開的那幾個檔各自的錯誤（接住的那一層記進日誌）</summary>
    public class ReadView
    {
        /// <summary>交給畫面與資料庫的那一份</summary>
        public ArchiveRead read { get; set; } = new();

        /// <summary>讀不開的那幾個檔各自的錯誤；沒有是零筆</summary>
        public List<Exception> faults { get; set; } = [];
    }

    #endregion
}
