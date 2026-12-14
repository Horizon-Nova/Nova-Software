using System.Diagnostics;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace HelixStudio.Core;

/// <summary>工具金鑰與這台電腦：申請碼、驗簽章、比對機器識別，都是資料庫碰不到的那一步</summary>
/// <remarks>
/// 只回量到、驗到的事實，不決定配不配得上；配不上的原因由 Logic 照這些事實說。
/// 機器識別讀 WMI 與登錄檔，一個行程只量一次（機器在程式跑著的時候不會換）；讀出來是空值的那一項就是沒有這一筆，比對時只比兩邊都有的項目。
/// 簽章用 <see cref="Anchors.ToolKey"/> 那一把公鑰驗，簽的是 <see cref="Canonical"/> 那一段，發證程式 Licensing 算的要一樣。
/// </remarks>
public static class ToolKey
{
    #region 申請碼

    /// <summary>這台電腦要開某一支工具的申請碼：量到的每一項與要開的工具包成一段 Base64，交給賣方發工具金鑰</summary>
    /// <param name="toolNo">要開的那一支工具的代碼</param>
    public static string Ask(string toolNo) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new AskItem { Marks = [.. Measured.Value], Tool = toolNo })));

    #endregion

    #region 驗一把工具金鑰

    /// <summary>把一串工具金鑰攤開驗一次：看不看得懂、簽章對不對、是不是發給這台電腦、到期日、准哪幾支工具</summary>
    /// <param name="code">貼進來或存著的那一串</param>
    public static KeyCheck Check(string code)
    {
        // 攤開：空的或不是一段 Base64 就是沒貼或貼錯了
        var paper = new[] { code.Trim() }
            .Where(one => one.Length > 0 && Convert.TryFromBase64String(one, new byte[one.Length], out _))
            .Select(one => Read(Encoding.UTF8.GetString(Convert.FromBase64String(one))))
            .FirstOrDefault();

        // 簽章：用工具金鑰那一把公鑰驗
        using var rsa = RSA.Create();

        rsa.ImportSubjectPublicKeyInfo(Anchors.ToolKey(), out _);

        var sealedOk = paper is not null
            && Convert.TryFromBase64String(paper.Signature, new byte[paper.Signature.Length], out _)
            && rsa.VerifyHash(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(paper))), Convert.FromBase64String(paper.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // 這台電腦：只比兩邊都有的那幾種，每一種都要對得上
        var now = Measured.Value;
        var marks = paper?.Marks ?? [];
        var kinds = marks.Select(one => one.Kind).Intersect(now.Select(one => one.Kind)).ToList();
        var same = kinds.Count(kind => marks.Where(one => one.Kind == kind).Select(one => one.Value)
            .Intersect(now.Where(one => one.Kind == kind).Select(one => one.Value)).Any());

        return new KeyCheck
        {
            Readable = paper is not null,
            Sealed = sealedOk,
            ThisMachine = kinds.Count > 0 && same == kinds.Count,
            Expires = DateOnly.TryParseExact(paper?.Expires ?? string.Empty, "yyyy-MM-dd", out var until) ? until : null,
            ExpiresText = paper?.Expires ?? string.Empty,
            Tools = paper?.Tools ?? [],
        };
    }

    #endregion

    #region 對照

    /// <summary>一張工具金鑰攤成固定順序的一段文字：簽章簽的就是這一段，發證那一端算出來的要一樣</summary>
    /// <param name="paper">那一張工具金鑰</param>
    private static string Canonical(KeyItem paper) =>
        string.Join("\n",
            new[] { paper.Customer, paper.Issued, paper.Expires, string.Join(",", paper.Tools.OrderBy(one => one, StringComparer.Ordinal)) }
            .Concat(paper.Marks
                .OrderBy(one => one.Kind, StringComparer.Ordinal)
                .ThenBy(one => one.Value, StringComparer.Ordinal)
                .Select(one => $"{one.Kind}={one.Value}")));

    /// <summary>一段 JSON 攤成工具金鑰；不是那個形狀就是 null</summary>
    /// <param name="json">金鑰解開之後的那一段</param>
    private static KeyItem? Read(string json) =>
        new[] { json }
            .Where(one => one.TrimStart().StartsWith('{'))
            .Select(one => JsonSerializer.Deserialize<KeyItem>(one))
            .FirstOrDefault();

    /// <summary>這個行程量到的每一項識別值：第一次要用時才量，之後開工具、驗工具金鑰都用這一份</summary>
    /// <remarks>每一項各自去讀：WMI 用類別名稱取每一個物件，不組查詢字串；登錄檔讀 Windows 安裝的那一個編號；空值不出現在結果裡。</remarks>
    private static readonly Lazy<IReadOnlyList<MarkItem>> Measured = new(() =>
    {
        // 一個 WMI 類別某一個欄位的每一個值；網卡只看實體網卡
        static List<string> Wmi(string className, string field)
        {
            using var all = new ManagementClass(className);

            return [.. all.GetInstances().OfType<ManagementObject>()
                .Where(one => className != "Win32_NetworkAdapter" || one["PhysicalAdapter"] is true)
                .Select(one => $"{one[field]}".Trim())
                .Where(one => one.Length > 0)
                .Distinct()];
        }

        // Windows 安裝時給的那一個編號
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");

        return new[]
            {
                (Kind: "主機板序號", Values: Wmi("Win32_BaseBoard", "SerialNumber")),
                (Kind: "處理器", Values: Wmi("Win32_Processor", "ProcessorId")),
                (Kind: "BIOS 序號", Values: Wmi("Win32_BIOS", "SerialNumber")),
                (Kind: "機器 UUID", Values: Wmi("Win32_ComputerSystemProduct", "UUID")),
                (Kind: "硬碟序號", Values: Wmi("Win32_DiskDrive", "SerialNumber")),
                (Kind: "網卡", Values: Wmi("Win32_NetworkAdapter", "MACAddress")),
                (Kind: "Windows 安裝", Values: new List<string> { $"{key?.GetValue("MachineGuid")}".Trim() }),
            }
            .SelectMany(one => one.Values.Select(two => new MarkItem { Kind = one.Kind, Value = two }))
            .Where(one => one.Value.Length > 0)
            .OrderBy(one => one.Kind, StringComparer.Ordinal)
            .ThenBy(one => one.Value, StringComparer.Ordinal)
            .ToList();
    });

    #endregion

    #region 模型

    /// <summary>驗一把工具金鑰驗到的事實</summary>
    public class KeyCheck
    {
        /// <summary>看得懂：是一段 Base64 包著的工具金鑰</summary>
        public bool Readable { get; set; }

        /// <summary>簽章對得上：用工具金鑰的私鑰簽的，內容沒有被改過</summary>
        public bool Sealed { get; set; }

        /// <summary>發給這台電腦：兩邊都有的機器識別全部對得上</summary>
        public bool ThisMachine { get; set; }

        /// <summary>用到哪一天（當天仍可用）；沒有日期或看不懂是 null</summary>
        public DateOnly? Expires { get; set; }

        /// <summary>金鑰上寫的到期日原文</summary>
        public string ExpiresText { get; set; } = string.Empty;

        /// <summary>准開哪幾支工具</summary>
        public List<string> Tools { get; set; } = [];
    }

    /// <summary>申請碼的內容：這台電腦量到的每一項，與要開的那一支工具</summary>
    public class AskItem
    {
        /// <summary>機器身上量到的每一項</summary>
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

        /// <summary>到期日 yyyy-MM-dd；一定有，完全免費發的是 9999-01-01</summary>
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
        /// <summary>這是哪一種：主機板序號、網卡…</summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>讀到的值</summary>
        public string Value { get; set; } = string.Empty;
    }

    #endregion
}
