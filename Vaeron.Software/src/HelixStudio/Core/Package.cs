using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HelixStudio.Core;

/// <summary>工具套件檔與工具資料夾：讀套件、驗簽章、解開、刪掉，都是資料庫碰不到的那一步</summary>
/// <remarks>
/// 套件是一個 zip：根目錄一個 manifest.json，files/ 底下是工具的每一個檔案，signature.json 是對前面兩者的 RSA 簽章。
/// 驗章只用 <see cref="Anchors.Package"/> 那一把內建的公鑰，不連任何伺服器。這裡只回讀到、驗到的事實，能不能匯入由 Logic 說。
/// </remarks>
public static class Package
{
    #region 讀一個套件檔

    /// <summary>打開一個套件檔：多大、是不是 zip、有沒有說明檔與簽章、簽章對不對、說明檔寫了什麼、要載的組件在不在裡面</summary>
    /// <param name="path">挑的那一個檔案</param>
    public static PackageItem Read(string path)
    {
        // 這個檔案本身：多大、叫什麼
        var file = new FileInfo(path);
        var item = new PackageItem { Path = path, Name = file.Name, Bytes = file.Length };

        // 開頭四個位元組是 zip 的 PK 標記才當成 zip 打開；不到四個位元組讀不滿，比對不會過
        var head = new byte[ZipHead.Length];

        using (var reading = File.OpenRead(path))
        {
            reading.Read(head, 0, head.Length);
        }

        item.Zipped = head.SequenceEqual(ZipHead);

        using var zip = item.Zipped ? ZipFile.OpenRead(path) : null;

        // 說明檔與簽章檔
        var manifest = zip?.GetEntry(ManifestName);
        var signature = zip?.GetEntry(SignatureName);

        item.HasManifest = manifest is not null;
        item.HasSignature = signature is not null;
        item.Manifest = new[] { manifest }.OfType<ZipArchiveEntry>().Select(one => JsonSerializer.Deserialize<ManifestItem>(Bytes(one))).FirstOrDefault();

        // 套件現在的摘要值：每一筆的名字與內容接起來雜湊，名字或內容動過值就不一樣
        var entries = new[] { zip }.OfType<ZipArchive>().SelectMany(one => one.Entries)
            .Where(one => one.FullName != SignatureName)
            .OrderBy(one => one.FullName, StringComparer.Ordinal)
            .ToList();

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        entries.ForEach(one =>
        {
            digest.AppendData(Encoding.UTF8.GetBytes(one.FullName));
            digest.AppendData(Separator);
            digest.AppendData(Bytes(one));
        });

        var hash = digest.GetHashAndReset();

        // 用內建的公鑰驗簽章
        using var rsa = RSA.Create();

        rsa.ImportSubjectPublicKeyInfo(Anchors.Package(), out _);

        item.SignatureOk = new[] { signature }
            .OfType<ZipArchiveEntry>()
            .Select(one => JsonSerializer.Deserialize<SignatureItem>(Bytes(one)))
            .OfType<SignatureItem>()
            .Any(one => Convert.TryFromBase64String($"{one.signature}", new byte[$"{one.signature}".Length], out _)
                && rsa.VerifyHash(hash, Convert.FromBase64String($"{one.signature}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        // 說明檔指的那一支組件真的在套件裡
        item.EntryPacked = item.Manifest is { } declared && entries.Any(one => one.FullName == Files + declared.entry);

        return item;

        // 套件裡的一筆整個讀進記憶體
        static byte[] Bytes(ZipArchiveEntry entry)
        {
            using var reading = entry.Open();
            using var buffer = new MemoryStream();

            reading.CopyTo(buffer);

            return buffer.ToArray();
        }
    }

    #endregion

    #region 工具資料夾

    /// <summary>這一支工具的這一版要解到哪裡：一支工具一個資料夾，版本各自一層</summary>
    /// <param name="toolNo">工具代碼</param>
    /// <param name="version">版本</param>
    public static string Home(string toolNo, string version) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelixStudio", "tools", toolNo, version);

    /// <summary>這個行程現在有沒有載著這個資料夾底下的檔：載著的那一版 Windows 鎖著它的檔，換不掉也刪不掉</summary>
    /// <param name="folder">那一個資料夾</param>
    public static bool Loaded(string folder) =>
        Process.GetCurrentProcess().Modules.OfType<ProcessModule>()
            .Any(one => $"{one.FileName}".StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>把套件裡 files/ 底下的每一個檔案解到這一版的資料夾（先清掉這一版原本的檔），其他版本的資料夾除了留著的那一版與這個行程載著的都刪掉</summary>
    /// <param name="path">套件檔</param>
    /// <param name="home">這一版要解到哪裡</param>
    /// <param name="keep">資料庫目前登錄的那一版裝在哪裡；登錄沒換成功時工具還能用，所以留著</param>
    public static void Extract(string path, string home, string keep)
    {
        // 這一版還在就先清掉
        Directory.CreateDirectory(home);
        Directory.EnumerateFiles(home).ToList().ForEach(File.Delete);

        // 解出 files/ 底下的每一個檔案
        using var zip = ZipFile.OpenRead(path);

        zip.Entries
            .Where(entry => entry.FullName.StartsWith(Files, StringComparison.Ordinal))
            .Where(entry => entry.Length > 0)
            .ToList()
            .ForEach(entry =>
            {
                var into = Path.Combine(home, entry.FullName[Files.Length..].Replace('/', Path.DirectorySeparatorChar));

                Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                entry.ExtractToFile(into, true);
            });

        // 其他版本：留著的那一版與這個行程載著的不動，其餘刪掉
        Directory.EnumerateDirectories(Path.GetDirectoryName(home)!)
            .Where(folder => !string.Equals(folder, home, StringComparison.OrdinalIgnoreCase))
            .Where(folder => !string.Equals(folder, keep, StringComparison.OrdinalIgnoreCase))
            .Where(folder => !Loaded(folder))
            .ToList()
            .ForEach(folder => Directory.Delete(folder, true));
    }

    /// <summary>把一支工具的資料夾（每一版一層）整個刪掉；這個行程載著它的檔就不動</summary>
    /// <param name="home">裝著的那一版的資料夾</param>
    public static void Delete(string home)
    {
        var folder = Path.GetDirectoryName(home) ?? string.Empty;

        new[] { folder }.Where(one => one.Length > 0 && Directory.Exists(one) && !Loaded(one)).ToList().ForEach(one => Directory.Delete(one, true));
    }

    #endregion

    #region 對照

    /// <summary>套件檔的副檔名</summary>
    public const string Extension = ".stpkg";

    /// <summary>說明檔在套件裡叫什麼</summary>
    private const string ManifestName = "manifest.json";

    /// <summary>簽章在套件裡叫什麼</summary>
    private const string SignatureName = "signature.json";

    /// <summary>工具的檔案放在套件裡的哪一層</summary>
    private const string Files = "files/";

    /// <summary>名字與內容之間的分隔</summary>
    private static readonly byte[] Separator = [0];

    /// <summary>zip 檔開頭的四個位元組：PK</summary>
    private static readonly byte[] ZipHead = [0x50, 0x4B, 0x03, 0x04];

    #endregion

    #region 模型

    /// <summary>一個套件檔讀到、驗到的事實</summary>
    public class PackageItem
    {
        /// <summary>這個檔案在哪裡</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>檔名</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>幾位元組</summary>
        public long Bytes { get; set; }

        /// <summary>是 zip 格式</summary>
        public bool Zipped { get; set; }

        /// <summary>套件裡有 manifest.json</summary>
        public bool HasManifest { get; set; }

        /// <summary>套件裡有 signature.json</summary>
        public bool HasSignature { get; set; }

        /// <summary>簽章用內建的公鑰驗得過</summary>
        public bool SignatureOk { get; set; }

        /// <summary>說明檔寫了什麼；沒有或是空的就是 null</summary>
        public ManifestItem? Manifest { get; set; }

        /// <summary>說明檔指的那一支組件在套件的 files/ 底下</summary>
        public bool EntryPacked { get; set; }
    }

    /// <summary>套件的說明檔</summary>
    public class ManifestItem
    {
        /// <summary>工具代碼</summary>
        public string? tool_no { get; set; }

        /// <summary>工具名稱</summary>
        public string? name { get; set; }

        /// <summary>版本</summary>
        public string? version { get; set; }

        /// <summary>給哪一版平台：net10（Win10～11）或 net6（Win7）；沒寫就是 net10</summary>
        public string? runtime { get; set; }

        /// <summary>維護團隊</summary>
        public string? vendor { get; set; }

        /// <summary>分類</summary>
        public string? cat { get; set; }

        /// <summary>圖示名稱</summary>
        public string? icon { get; set; }

        /// <summary>說明</summary>
        public string? description { get; set; }

        /// <summary>開起來要載入的組件檔名</summary>
        public string? entry { get; set; }

        /// <summary>組件裡那個畫面的型別全名</summary>
        [JsonPropertyName("class")]
        public string? _class { get; set; }

        /// <summary>組件裡設定畫面的型別全名；沒有就是這支工具沒有設定</summary>
        public string? settings { get; set; }

        /// <summary>這支工具會做的事；沒帶是 null</summary>
        public List<string>? capabilities { get; set; }

        /// <summary>會用到的權限；沒帶是 null</summary>
        public List<string>? permissions { get; set; }

        /// <summary>版本與更新說明；沒帶是 null</summary>
        public List<JsonElement>? changelog { get; set; }

        /// <summary>操作說明，一步一個元素：text 這一步做什麼、image 截圖在套件裡的相對路徑；沒帶是 null</summary>
        public List<JsonElement>? guide { get; set; }
    }

    /// <summary>套件的簽章</summary>
    public class SignatureItem
    {
        /// <summary>用哪一種演算法</summary>
        public string? alg { get; set; }

        /// <summary>被簽的那個摘要值</summary>
        public string? digest { get; set; }

        /// <summary>簽章本身</summary>
        public string? signature { get; set; }
    }

    #endregion
}
