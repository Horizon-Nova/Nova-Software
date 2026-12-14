using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace HelixStudio.Core;

/// <summary>這台電腦與這一份程式：名字、帳號、版本、開機自動啟動、螢幕不休眠、套件庫的預設位置，都是資料庫碰不到的那一步</summary>
public static class Device
{
    #region 讀

    /// <summary>這台電腦的名字</summary>
    public static string Host() =>
        Environment.MachineName;

    /// <summary>現在登入 Windows 的 網域\帳號</summary>
    public static string Account() =>
        WindowsIdentity.GetCurrent().Name;

    /// <summary>用戶端版本：執行中的這支程式自己的檔案版本</summary>
    public static string Client() =>
        $"{FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion}";

    /// <summary>這台平台是給哪一版 .NET 編的：net10 或 net6；套件要給同一版</summary>
    public static string Runtime() =>
        $"net{Environment.Version.Major}";

    /// <summary>套件庫資料夾的預設位置：這台電腦這個帳號的 LocalAppData 底下</summary>
    public static string Library() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelixStudio", "library");

    /// <summary>封存資料夾的預設位置：這台電腦的 ProgramData 底下（每個帳號共用同一份紀錄）</summary>
    public static string Shelf() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HelixStudio", "封存");

    /// <summary>這台電腦的 Windows：版本名稱（照系統語言，例：Windows 11 專業版）、功能更新（例：24H2）、組建（例：26100.2314）</summary>
    /// <remarks>名稱照 WMI 的 Caption（登錄檔的 ProductName 在 Win11 仍寫 Windows 10）；Win7 沒有功能更新，寫 Service Pack。讀不到的那一段不寫。</remarks>
    public static string Windows()
    {
        // 版本名稱：系統語言的 Caption，去掉前面的 Microsoft
        using var search = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem");
        var caption = search.Get().OfType<ManagementObject>().Select(one => $"{one["Caption"]}".Trim()).FirstOrDefault() ?? string.Empty;
        var name = caption.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) ? caption["Microsoft ".Length..] : caption;

        // 功能更新與組建：登錄檔
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var display = $"{key?.GetValue("DisplayVersion") ?? key?.GetValue("CSDVersion")}";
        var build = $"{key?.GetValue("CurrentBuild")}";
        var update = $"{key?.GetValue("UBR")}";
        var number = string.Join(".", new[] { build, update }.Where(one => one.Length > 0));

        return string.Join(" ", new[] { name, display }.Where(one => one.Length > 0)) + (number.Length > 0 ? $"（{number}）" : string.Empty);
    }

    /// <summary>這台電腦的資料庫照哪一版的結構建的：安裝檔建表時寫在 ProgramData\HelixStudio\db\{版本}\database.txt；開發電腦沒有這個檔是破折號。
    /// 那個資料夾放著資料庫的密碼，只有系統管理員讀得到：平台不是用系統管理員開的時候讀不進去，也是破折號（不讓匯出日誌整個做不成）</summary>
    public static string Schema()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HelixStudio", "db");
        var skip = new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

        return new[] { root }
            .Where(Directory.Exists)
            .SelectMany(one => Directory.GetFiles(one, "database.txt", skip))
            .Select(one => File.ReadAllText(one).Trim())
            .Where(one => one.Length > 0)
            .DefaultIfEmpty("—")
            .First();
    }

    #endregion

    #region 寫

    /// <summary>照設定擺好這台電腦：開機時自動啟動（登錄檔 Run 那一項）、使用中保持螢幕不休眠</summary>
    /// <remarks>螢幕不休眠的要求掛在呼叫的那一條執行緒上，所以要在畫面執行緒呼叫。</remarks>
    /// <param name="boot">開機時自動啟動</param>
    /// <param name="awake">使用中保持螢幕不休眠</param>
    public static void Apply(bool boot, bool awake)
    {
        // 使用中保持螢幕不休眠；關掉就把那個要求收回來
        SetThreadExecutionState(Continuous | (awake ? Display : 0));

        // 開機時自動啟動：登錄檔那一項跟著設定走
        using var key = Registry.CurrentUser.OpenSubKey(Run, true);

        new[] { boot }.Where(one => one).ToList().ForEach(_ => key?.SetValue(Me, Environment.ProcessPath ?? string.Empty));
        new[] { boot }.Where(one => !one).ToList().ForEach(_ => key?.DeleteValue(Me, false));
    }

    #endregion

    #region 對照

    /// <summary>開機自動啟動寫在登錄檔的哪裡</summary>
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>登錄檔裡那一項叫什麼</summary>
    private const string Me = "HelixStudio";

    /// <summary>一直維持這個狀態</summary>
    private const uint Continuous = 0x80000000;

    /// <summary>留著螢幕不休眠</summary>
    private const uint Display = 0x00000002;

    /// <summary>告訴 Windows 這條執行緒要不要讓螢幕休眠</summary>
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    #endregion
}
