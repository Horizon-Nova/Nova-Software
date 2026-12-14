using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HelixStudio.Contract;

namespace HelixStudio.Core;

/// <summary>保險箱的一格：用 Windows 的 DPAPI，範圍是 CurrentUser，密文只有這台機器的這個帳號解得開，金鑰由 Windows 保管</summary>
/// <remarks>平台自己用前綴空的那一格；交給工具的那一格前綴是 tool:{工具代碼}:，一支工具讀不到另一支的。</remarks>
public class Vault : ISecrets
{
    /// <summary>這一格每一個名字前面加什麼</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>把一個秘密加密之後寫進保險箱</summary>
    /// <param name="name">這個秘密叫什麼</param>
    /// <param name="plain">要鎖起來的明文</param>
    public void Keep(string name, string plain)
    {
        // 保險箱現在有的，加上這一個
        var safe = Enumerable
            .Repeat(Safe, 1)
            .Where(File.Exists)
            .Select(one => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(one)))
            .OfType<Dictionary<string, string>>()
            .SelectMany(one => one)
            .ToDictionary(one => one.Key, one => one.Value);

        safe[Prefix + name] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, Scope));

        Directory.CreateDirectory(Path.GetDirectoryName(Safe)!);
        File.WriteAllText(Safe, JsonSerializer.Serialize(safe));
    }

    /// <summary>把一個秘密解開；沒有這一筆就是空字串</summary>
    /// <param name="name">這個秘密叫什麼</param>
    public string Secret(string name) =>
        Enumerable
            .Repeat(Safe, 1)
            .Where(File.Exists)
            .Select(one => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(one)))
            .OfType<Dictionary<string, string>>()
            .SelectMany(one => one)
            .Where(one => one.Key == Prefix + name)
            .Select(one => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(one.Value), null, Scope)))
            .DefaultIfEmpty(string.Empty)
            .First();

    /// <summary>把一個秘密從保險箱拿掉；沒有這一筆就什麼都不做</summary>
    /// <param name="name">這個秘密叫什麼</param>
    public void Forget(string name)
    {
        // 保險箱現在有的，少掉這一個
        var safe = Enumerable
            .Repeat(Safe, 1)
            .Where(File.Exists)
            .Select(one => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(one)))
            .OfType<Dictionary<string, string>>()
            .SelectMany(one => one)
            .Where(one => one.Key != Prefix + name)
            .ToDictionary(one => one.Key, one => one.Value);

        Enumerable.Repeat(Safe, 1).Where(File.Exists).ToList().ForEach(one => File.WriteAllText(one, JsonSerializer.Serialize(safe)));
    }

#if DEBUG
    /// <summary>Debug 版讀開發資料庫的連線：src\HelixStudio\appsettings.json 建置時嵌進來（DevConnection），不碰這台電腦上正式安裝的那一份（設定檔與保險箱）</summary>
    /// <remarks>Release 版編不進這一段，讀的仍是下面那一支。</remarks>
    public static string Connection() =>
        $"{JsonNode.Parse(new StreamReader(typeof(Vault).Assembly.GetManifestResourceStream("DevConnection")!).ReadToEnd())?["ConnectionStrings"]?[Database]}";
#else
    /// <summary>平台啟動時讀一次這台電腦的資料庫連線：安裝檔寫的設定檔裡有明文就搬進保險箱並拿掉明文，否則從保險箱拿；沒有就是空字串</summary>
    public static string Connection()
    {
        // 平台自己那一格保險箱：名字不加前綴
        var vault = new Vault();

        // 安裝檔寫的設定檔裡還有這一筆明文（第一次安裝，或資訊部換了新的）：以它為準
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HelixStudio", "appsettings.json");
        var settings = Enumerable
            .Repeat(file, 1)
            .Where(File.Exists)
            .Select(one => JsonNode.Parse(File.ReadAllText(one)))
            .OfType<JsonNode>()
            .ToList();
        var given = settings
            .Select(one => $"{one["ConnectionStrings"]?[Database]}")
            .Where(one => one.Length > 0)
            .ToList();

        // 鎖進保險箱，再把設定檔裡的明文拿掉
        given.ForEach(one =>
        {
            vault.Keep(Database, one);

            settings.ForEach(two => two["ConnectionStrings"]!.AsObject().Remove(Database));

            File.WriteAllText(file, settings.First().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        });

        return given.Concat([vault.Secret(Database)]).First();
    }
#endif

    #region 對照

    /// <summary>平台資料庫的連線在設定檔與保險箱裡叫什麼</summary>
    private const string Database = "HelixStudio";

    /// <summary>保險箱在哪裡</summary>
    private static string Safe { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HelixStudio", "secrets.bin");

    /// <summary>只有這台機器的這個帳號解得開；規範不允許 LocalMachine</summary>
    private const DataProtectionScope Scope = DataProtectionScope.CurrentUser;

    #endregion
}
