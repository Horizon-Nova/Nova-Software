using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace HelixStudio.Core;

/// <summary>封存資料夾裡的檔：列出、寫、讀、搬，都是資料庫碰不到的那一步</summary>
/// <remarks>一個月一個檔：vw_archive 組好的 JSON（{"表名": [整列, …]}）原樣用 gzip 壓縮寫進去。哪幾個檔、叫什麼、放哪裡都是 vw_archive 算的，這裡照著做。</remarks>
public static class Shelf
{
    #region 讀

    /// <summary>封存資料夾連不連得到、裡面每一個封存檔的檔名與大小</summary>
    /// <param name="folder">封存資料夾</param>
    public static (bool Reachable, List<(string Name, long Bytes)> Files) List(string folder)
    {
        var reachable = folder.Length > 0 && Directory.Exists(folder);

        return (reachable, [.. new[] { folder }
            .Where(_ => reachable)
            .SelectMany(one => new DirectoryInfo(one).GetFiles(Pattern))
            .Select(one => (one.Name, one.Length))]);
    }

    /// <summary>讀出幾個封存檔裡某一個主題的每一列，接成一個 JSON 陣列；讀不開的檔（剛好被刪掉、壞掉）略過，各自的錯誤照實交回去記進日誌</summary>
    /// <param name="paths">每一個封存檔的完整路徑</param>
    /// <param name="table">哪一個主題</param>
    public static (string Rows, List<Exception> Faults) Rows(IReadOnlyList<string> paths, string table)
    {
        var faults = new List<Exception>();

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();

            foreach (var path in paths)
            {
                var (document, fault) = Opened(path);

                using (document)
                {
                    new[] { fault }.OfType<Exception>().ToList().ForEach(faults.Add);

                    new[] { document }
                        .OfType<JsonDocument>()
                        .Where(one => one.RootElement.ValueKind == JsonValueKind.Object && one.RootElement.TryGetProperty(table, out var rows) && rows.ValueKind == JsonValueKind.Array)
                        .SelectMany(one => one.RootElement.GetProperty(table).EnumerateArray())
                        .ToList()
                        .ForEach(one => one.WriteTo(writer));
                }
            }

            writer.WriteEndArray();
        }

        return (Encoding.UTF8.GetString(buffer.ToArray()), faults);
    }

    #endregion

    #region 寫

    /// <summary>寫一個月的封存檔：先寫到同一個資料夾的暫存檔、寫進磁碟，再換成正式的檔名；回寫好的檔有多大</summary>
    /// <remarks>寫到一半失敗（磁碟滿、沒有權限、資料夾連不到）就丟出去，正式的檔名不會留下寫一半的檔，資料庫裡的紀錄也還在。</remarks>
    /// <param name="path">檔的完整路徑</param>
    /// <param name="content">檔的內容（JSON）</param>
    public static long Write(string path, string content)
    {
        var folder = Path.GetDirectoryName(path)!;
        var temp = path + ".tmp";

        Directory.CreateDirectory(folder);

        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var zip = new GZipStream(file, CompressionLevel.Optimal, true))
            {
                var bytes = Encoding.UTF8.GetBytes(content);

                zip.Write(bytes, 0, bytes.Length);
            }

            file.Flush(true);
        }

        // 讀回來確定解得開，才換成正式的檔名；解不開就照原本的錯誤丟出去
        var (written, fault) = Opened(temp);

        written?.Dispose();

        if (fault is not null)
        {
            throw new InvalidDataException($"寫好的封存檔讀不回來：{temp}", fault);
        }

        File.Move(temp, path, true);

        return new FileInfo(path).Length;
    }

    /// <summary>換封存資料夾：每一個封存檔搬到新資料夾；新資料夾裡已經有同名的檔、或搬到一半失敗，就把已經搬過去的搬回來，回原因</summary>
    /// <param name="paths">舊資料夾裡每一個封存檔的完整路徑</param>
    /// <param name="folder">新的封存資料夾</param>
    /// <returns>搬不成的原因（都搬好是空字串），與搬到一半失敗的那一個錯誤（整條呼叫堆疊記進日誌；沒有是 null）</returns>
    public static (string Reason, Exception? Fault) Move(IReadOnlyList<string> paths, string folder)
    {
        var moved = new List<(string From, string To)>();
        var targets = paths.Select(one => (From: one, To: Path.Combine(folder, Path.GetFileName(one)))).ToList();
        var taken = targets.Where(one => File.Exists(one.To) && !string.Equals(Path.GetFullPath(one.From), Path.GetFullPath(one.To), StringComparison.OrdinalIgnoreCase)).Select(one => Path.GetFileName(one.To)).ToList();

        if (taken.Count > 0)
        {
            return ($"新的資料夾裡已經有 {string.Join("、", taken)}，沒有搬。", null);
        }

        try
        {
            Directory.CreateDirectory(folder);

            foreach (var one in targets.Where(one => !string.Equals(Path.GetFullPath(one.From), Path.GetFullPath(one.To), StringComparison.OrdinalIgnoreCase)))
            {
                File.Move(one.From, one.To);
                moved.Add(one);
            }

            return (string.Empty, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 搬回來：舊資料夾還是完整的一份；錯誤交回去記進日誌
            moved.ForEach(one => File.Move(one.To, one.From));

            return (error.Message, error);
        }
    }

    #endregion

    #region 對照

    /// <summary>封存檔的副檔名（檔名的月份由 vw_archive 認）</summary>
    private const string Pattern = "*.json.gz";

    /// <summary>打開一個封存檔、解成 JSON；不在、解不開、不是 JSON 時文件是 null，錯誤照實交回去</summary>
    /// <param name="path">檔的完整路徑</param>
    private static (JsonDocument? Document, Exception? Fault) Opened(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);

            return (JsonDocument.Parse(zip), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return (null, error);
        }
    }

    #endregion
}
