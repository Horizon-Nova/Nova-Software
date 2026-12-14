using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelixStudio.Licensing;

/// <summary>發工具金鑰：把客戶送來的申請碼變成一把綁那台機器、一定帶到期日的工具金鑰</summary>
/// <remarks>進平台不用授權；只有開工具與解開工具設定要工具金鑰。工具金鑰與套件用不同的金鑰：套件私鑰外流不等於可以發工具金鑰，反過來也一樣。</remarks>
public static class Licencer
{
    #region 產生一組發證金鑰

    /// <summary>產生一組發證金鑰：私鑰留著發證，公鑰貼進平台（src\HelixStudio\Core\Anchors.cs）</summary>
    /// <param name="folder">兩個檔案要放到哪一個資料夾</param>
    /// <param name="name">哪一種：toolkey（工具金鑰）</param>
    public static string Key(string folder, string name)
    {
        using var rsa = RSA.Create(Bits);

        var secret = Path.Combine(folder, $"{name}.pem");
        var open = Path.Combine(folder, $"{name}-public.txt");

        Directory.CreateDirectory(folder);
        File.WriteAllText(secret, rsa.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(open, Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()));

        return $"發證私鑰寫到 {secret}{Environment.NewLine}"
             + $"發證公鑰寫到 {open}{Environment.NewLine}{Environment.NewLine}"
             + Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
    }

    #endregion

    #region 看一張申請碼裡面是什麼

    /// <summary>把客戶送來的申請碼攤開來看：要開哪一支工具、那台機器量到的每一項</summary>
    /// <param name="code">申請碼</param>
    public static string Read(string code)
    {
        var ask = Ask(code);

        return $"要開的工具　{Empty(ask.Tool, "—")}{Environment.NewLine}"
             + $"這台機器讀得到 {ask.Marks.Count} 項："
             + string.Concat(ask.Marks.Select(one => $"{Environment.NewLine}  {one.Kind}　{one.Value}"));
    }

    #endregion

    #region 發一把工具金鑰

    /// <summary>照申請碼發一把綁那台機器的工具金鑰</summary>
    /// <param name="code">客戶送來的申請碼</param>
    /// <param name="secret">工具金鑰的發證私鑰（PEM）</param>
    /// <param name="customer">發給誰</param>
    /// <param name="tools">准開哪幾支工具，逗號隔開</param>
    /// <param name="until">到期日 yyyy-MM-dd，一定要給；完全免費發 9999-01-01</param>
    public static string Issue(string code, string secret, string customer, string tools, string until)
    {
        // 到期日一定要有、要看得懂：平台不收沒有到期日或看不懂到期日的金鑰，發出去客戶一貼就被擋
        if (!DateOnly.TryParseExact(until, "yyyy-MM-dd", out _))
        {
            return $"到期日「{until}」看不懂，要寫成 yyyy-MM-dd，例如 2027-12-31；完全免費發 9999-01-01。這一把沒有發。";
        }

        // 工具清單不能是空的：一支都不准的金鑰開不了任何工具
        var list = tools.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        if (list.Count == 0)
        {
            return "工具清單是空的，要寫工具 manifest.json 的 tool_no，逗號隔開。這一把沒有發。";
        }

        // 申請碼裡那台機器量到的每一項，原樣抄進金鑰
        var ask = Ask(code);

        // 申請碼要開的那一支不在工具清單裡：發出去那台電腦一貼，要開的工具還是開不了
        if (ask.Tool.Length > 0 && !list.Contains(ask.Tool))
        {
            return $"這個申請碼要開的是 {ask.Tool}，工具清單裡卻沒有它（寫的是 {string.Join(",", list)}）。把工具清單改成 {ask.Tool} 再發一次。這一把沒有發。";
        }

        var paper = new KeyItem
        {
            Customer = customer,
            Issued = DateTime.Now.ToString("yyyy-MM-dd"),
            Expires = until,
            Tools = list,
            Marks = ask.Marks,
        };

        // 簽這一把：客戶、日期、工具清單、機器資訊，任何一項改過簽章就對不上
        using var rsa = RSA.Create();

        rsa.ImportFromPem(File.ReadAllText(secret));

        paper.Signature = Convert.ToBase64String(rsa.SignHash(
            SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(paper))),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        // 工具金鑰就是整把壓成一段文字
        var key = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(paper)));

        return $"客戶　　{customer}{Environment.NewLine}"
             + $"發證日　{paper.Issued}{Environment.NewLine}"
             + $"到期日　{until}{Environment.NewLine}"
             + $"准開　　{string.Join("、", paper.Tools)}{Environment.NewLine}"
             + $"綁定　　{paper.Marks.Count} 項機器資訊{Environment.NewLine}{Environment.NewLine}"
             + $"把下面這一整段給客戶：{Environment.NewLine}{key}";
    }

    #endregion

    #region 對照

    /// <summary>怎麼用</summary>
    public const string Usage = """
        dotnet run --project tools/Licensing -- toolkey-key  [資料夾]                                       產生一組發工具金鑰的金鑰
        dotnet run --project tools/Licensing -- toolkey-read <申請碼>                                       看申請碼來自哪台電腦、要開哪一支工具
        dotnet run --project tools/Licensing -- toolkey      <申請碼> <工具私鑰> <客戶> <工具清單> <到期日>   發一把工具金鑰（到期日 yyyy-MM-dd，完全免費發 9999-01-01）
        """;

    /// <summary>金鑰幾位元</summary>
    private const int Bits = 2048;

    /// <summary>空字串就改寫成另一句話</summary>
    /// <param name="value">原來的值</param>
    /// <param name="instead">空的時候寫什麼</param>
    private static string Empty(string value, string instead) =>
        new[] { value }.Where(one => one.Length > 0).DefaultIfEmpty(instead).First();

    /// <summary>把申請碼還原成那台機器量到的每一項與要開的工具</summary>
    /// <param name="code">申請碼</param>
    private static AskItem Ask(string code) =>
        JsonSerializer.Deserialize<AskItem>(
            Encoding.UTF8.GetString(Convert.FromBase64String(code.Trim()))) ?? new AskItem();

    /// <summary>把一把工具金鑰攤成固定順序的一段文字，平台 Core\ToolKey 算出來的要一樣</summary>
    /// <param name="paper">那一把工具金鑰</param>
    public static string Canonical(KeyItem paper) =>
        string.Join("\n",
            new[]
            {
                paper.Customer,
                paper.Issued,
                paper.Expires,
                string.Join(",", paper.Tools.OrderBy(one => one, StringComparer.Ordinal)),
            }
            .Concat(paper.Marks
                .OrderBy(one => one.Kind, StringComparer.Ordinal)
                .ThenBy(one => one.Value, StringComparer.Ordinal)
                .Select(one => $"{one.Kind}={one.Value}")));

    #endregion

    #region 模型

    /// <summary>客戶送來的申請碼裡面是什麼</summary>
    public class AskItem
    {
        /// <summary>那台機器量到的每一項</summary>
        public List<MarkItem> Marks { get; set; } = [];

        /// <summary>要開的那一支工具的代碼</summary>
        public string Tool { get; set; } = string.Empty;
    }

    /// <summary>一把工具金鑰</summary>
    public class KeyItem
    {
        /// <summary>發給誰</summary>
        public string Customer { get; set; } = string.Empty;

        /// <summary>發證日 yyyy-MM-dd</summary>
        public string Issued { get; set; } = string.Empty;

        /// <summary>到期日 yyyy-MM-dd；一定有，完全免費是 9999-01-01</summary>
        public string Expires { get; set; } = string.Empty;

        /// <summary>准開哪幾支工具</summary>
        public List<string> Tools { get; set; } = [];

        /// <summary>發證當時那台機器量到的每一項</summary>
        public List<MarkItem> Marks { get; set; } = [];

        /// <summary>這一把的簽章</summary>
        public string Signature { get; set; } = string.Empty;
    }

    /// <summary>機器身上的一項識別值</summary>
    public class MarkItem
    {
        /// <summary>這是哪一種</summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>讀到的值</summary>
        public string Value { get; set; } = string.Empty;
    }

    #endregion
}
