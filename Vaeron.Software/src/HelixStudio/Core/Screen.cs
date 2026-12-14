using System.Runtime.InteropServices;

namespace HelixStudio.Core;

/// <summary>視窗與螢幕：最大化時視窗的框比工作區大一圈，量出超出多少（實際像素）</summary>
public static class Screen
{
    /// <summary>這個視窗的框超出它所在那一台螢幕工作區多少：左、上、右、下，實際像素</summary>
    /// <param name="handle">視窗代碼</param>
    public static (int Left, int Top, int Right, int Bottom) Overflow(IntPtr handle)
    {
        GetWindowRect(handle, out var window);

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };

        GetMonitorInfo(MonitorFromWindow(handle, Nearest), ref info);

        return (info.work.left - window.left, info.work.top - window.top, window.right - info.work.right, window.bottom - info.work.bottom);
    }

    #region 對照

    /// <summary>找螢幕時取離視窗最近的那一台</summary>
    private const int Nearest = 0x00000002;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);

    #endregion

    #region 模型

    /// <summary>一塊長方形</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    /// <summary>這一台螢幕</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect monitor;
        public Rect work;
        public int flags;
    }

    #endregion
}
