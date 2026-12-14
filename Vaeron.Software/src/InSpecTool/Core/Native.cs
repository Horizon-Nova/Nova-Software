using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace InSpecTool.Core;

/// <summary>跟 InSpec 打交道用到的 Windows 呼叫：視窗事件、對話框的控制項、別的行程的文字，與安裝資訊</summary>
/// <remarks>只包 Windows 給的東西，不判斷要填什麼、填不填；那些在 InspecLogic。</remarks>
public static class Native
{
    /// <summary>有視窗出現時 Windows 叫的那一支</summary>
    public delegate void WinEventProc(IntPtr hook, uint kind, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr l);

    /// <summary>EVENT_OBJECT_SHOW：視窗顯示出來</summary>
    public const uint ObjectShow = 0x8002;

    /// <summary>EVENT_SYSTEM_DIALOGSTART：對話框出現</summary>
    public const uint DialogStart = 0x0010;

    [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32")] public static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32")] public static extern IntPtr GetDlgItem(IntPtr dialog, int id);

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, string l);

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, StringBuilder l);

    [DllImport("user32")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr l);

    /// <summary>視窗類別名稱</summary>
    /// <param name="hwnd">那一個視窗</param>
    public static string ClassOf(IntPtr hwnd)
    {
        var name = new StringBuilder(256);
        GetClassName(hwnd, name, 256);
        return name.ToString();
    }

    /// <summary>別的行程的控制項文字：用 WM_GETTEXT 讀</summary>
    /// <param name="hwnd">那一個控制項</param>
    public static string TextOf(IntPtr hwnd)
    {
        var length = (int)SendMessage(hwnd, 0x000E, IntPtr.Zero, IntPtr.Zero);
        var text = new StringBuilder(length + 1);
        SendMessage(hwnd, 0x000D, (IntPtr)(length + 1), text);
        return text.ToString();
    }

    /// <summary>一個對話框裡每一個靜態文字控制項（Static）上的字，照 Windows 列出的先後、去掉前後的空白，空的不算，以空格接起來；都沒有是空字串</summary>
    /// <param name="parent">那一個對話框</param>
    public static string Words(IntPtr parent)
    {
        var found = new List<string>();
        EnumChildWindows(parent, (hwnd, _) =>
        {
            if (ClassOf(hwnd) == "Static") found.Add(TextOf(hwnd).Trim());
            return true;
        }, IntPtr.Zero);
        return string.Join(" ", found.Where(one => one.Length > 0));
    }

    /// <summary>某個程式開著的主視窗標題列：照名稱找到的行程裡第一個有標題的；沒開著、都沒有標題是空字串</summary>
    /// <param name="name">行程名稱（不含 .exe）</param>
    public static string TitleOf(string name) =>
        Process.GetProcessesByName(name).Select(one => one.MainWindowTitle).FirstOrDefault(one => one.Length > 0) ?? string.Empty;

    /// <summary>InSpec 的提示對話框填一個值再按確定：打字型填輸入框 499、清單型選 1269、下拉型選 1297，有哪個用哪個；送標準確定（IDOK）</summary>
    /// <param name="dialog">提示對話框</param>
    /// <param name="value">要填的值</param>
    public static void Answer(IntPtr dialog, string value)
    {
        SendMessage(GetDlgItem(dialog, 499), 0x000C, IntPtr.Zero, value);
        SendMessage(GetDlgItem(dialog, 1269), 0x01A2, (IntPtr)(-1), value);
        SendMessage(GetDlgItem(dialog, 1297), 0x014D, (IntPtr)(-1), value);
        PostMessage(dialog, 0x0111, (IntPtr)1, GetDlgItem(dialog, 1));
    }

    /// <summary>某個軟體裝在哪裡：讀 Windows 的解除安裝資訊（32 與 64 位元兩邊），顯示名稱含這個字、資料夾裡有這個執行檔的第一個；找不到是空字串</summary>
    /// <param name="display">顯示名稱含的字</param>
    /// <param name="exe">資料夾裡要有的執行檔</param>
    public static string InstallFolder(string display, string exe) =>
        new[] { RegistryView.Registry32, RegistryView.Registry64 }
            .Select(view => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
            .Where(one => one is not null)
            .SelectMany(one => one!.GetSubKeyNames().Select(name => one.OpenSubKey(name)))
            .Where(one => $"{one?.GetValue("DisplayName")}".Contains(display, StringComparison.OrdinalIgnoreCase))
            .Select(one => $"{one!.GetValue("InstallLocation")}")
            .FirstOrDefault(one => one.Length > 0 && File.Exists(Path.Combine(one, exe))) ?? string.Empty;
}
