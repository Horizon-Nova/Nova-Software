using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HelixStudio.Core;

/// <summary>畫面執行緒的看門狗：畫面卡住（沒有回應）不是例外，平台接不到，日誌裡就什麼都沒有；它在畫面一直忙、一直沒空下來超過 5 秒時，把那一刻 HelixStudio 自己的狀況交出去記一筆</summary>
/// <remarks>
/// 不定時問：畫面執行緒每開始忙一段（Dispatcher 從空著到有事做）通知它一次，它就等「空下來」那一件事；5 秒內空下來就再等下一段，沒空下來就是卡住了，記一筆，等它恢復，同一段只記一次。
/// 5 秒照 Windows 的「沒有回應」：視窗 5 秒沒處理訊息，Windows 就把它標成沒有回應。
/// 交出去的是：卡了幾秒、這段時間 HelixStudio 的 CPU、私人記憶體、控制代碼、執行緒、GDI 與 USER 物件，畫面執行緒正在做的那一件（哪一支方法）與這段時間做了幾件。
/// </remarks>
public static class Watchdog
{
    /// <summary>畫面一直忙多久算卡住：照 Windows 判定視窗沒有回應的 5 秒</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>畫面執行緒開始忙一段</summary>
    private static readonly AutoResetEvent Busy = new(false);

    /// <summary>畫面執行緒空下來了</summary>
    private static readonly ManualResetEvent Idle = new(true);

    /// <summary>正在忙（畫面執行緒寫，看門狗讀）</summary>
    private static volatile bool working;

    /// <summary>這一段從哪一刻開始忙、那時用掉多少 CPU 時間</summary>
    private static long since;

    private static TimeSpan cpuSince;

    /// <summary>空下來過幾次：看門狗醒來時比一比，中間空下來過（事件一閃而過沒等到）就不算卡住</summary>
    private static long idled;

    /// <summary>這一段做了幾件</summary>
    private static int count;

    /// <summary>畫面執行緒正在做的那一件</summary>
    private static DispatcherOperation? current;

    /// <summary>開始看：掛上畫面執行緒的 Dispatcher，另開一條背景執行緒等它；卡住時叫 stalled（在看門狗的執行緒上）</summary>
    /// <param name="ui">畫面執行緒的 Dispatcher</param>
    /// <param name="stalled">卡住了：交出那一刻的狀況</param>
    public static void Start(Dispatcher ui, Action<Stall> stalled)
    {
        // 畫面執行緒：開始做一件時記下是哪一件；從空著變成忙時通知看門狗；空下來時告訴它
        ui.Hooks.OperationStarted += (_, e) =>
        {
            current = e.Operation;
            Interlocked.Increment(ref count);

            if (!working)
            {
                working = true;
                Interlocked.Exchange(ref since, Stopwatch.GetTimestamp());
                cpuSince = Cpu();
                Interlocked.Exchange(ref count, 1);
                Idle.Reset();
                Busy.Set();
            }
        };
        ui.Hooks.DispatcherInactive += (_, _) =>
        {
            working = false;
            Interlocked.Increment(ref idled);
            Idle.Set();
        };

        // 看門狗：等開始忙，再等空下來；5 秒沒空下來就記一筆，等它恢復
        new Thread(() =>
        {
            while (true)
            {
                Busy.WaitOne();
                var seen = Interlocked.Read(ref idled);

                if (Idle.WaitOne(Limit) || Interlocked.Read(ref idled) != seen)
                {
                    continue;
                }

                stalled(Read());
                Idle.WaitOne();
            }
        }) { IsBackground = true, Name = "HelixStudio.Watchdog" }.Start();
    }

    /// <summary>卡住那一刻 HelixStudio 自己的狀況</summary>
    private static Stall Read()
    {
        using var self = Process.GetCurrentProcess();
        var seconds = (Stopwatch.GetTimestamp() - Interlocked.Read(ref since)) / (double)Stopwatch.Frequency;
        var operation = current;

        return new Stall
        {
            Seconds = seconds,
            Cpu = (Cpu() - cpuSince).TotalSeconds / Math.Max(seconds, 0.001) / Environment.ProcessorCount * 100,
            PrivateBytes = self.PrivateMemorySize64,
            Handles = self.HandleCount,
            Threads = self.Threads.Count,
            Gdi = (int)GetGuiResources(self.Handle, 0),
            User = (int)GetGuiResources(self.Handle, 1),
            Operations = Volatile.Read(ref count),
            Method = Name(operation),
            Priority = $"{operation?.Priority}",
        };
    }

    /// <summary>HelixStudio 到現在用掉的 CPU 時間</summary>
    private static TimeSpan Cpu()
    {
        GetProcessTimes(GetCurrentProcess(), out _, out _, out var kernel, out var user);
        return TimeSpan.FromTicks(kernel + user);
    }

    /// <summary>一件事是哪一支方法（型別.方法）：WPF 沒有公開，照它自己記效能紀錄用的那一個名字讀；讀不到是空字串</summary>
    /// <param name="operation">那一件</param>
    private static string Name(DispatcherOperation? operation)
    {
        var method = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(operation) as Delegate;

        return method is null ? string.Empty : $"{method.Method.DeclaringType?.FullName}.{method.Method.Name}";
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    #region 模型

    /// <summary>卡住那一刻 HelixStudio 自己的狀況</summary>
    public sealed class Stall
    {
        /// <summary>已經卡了幾秒</summary>
        public double Seconds { get; init; }

        /// <summary>這段時間 HelixStudio 用掉的 CPU（全部核心算 100%）</summary>
        public double Cpu { get; init; }

        /// <summary>私人記憶體（位元組）</summary>
        public long PrivateBytes { get; init; }

        /// <summary>控制代碼</summary>
        public int Handles { get; init; }

        /// <summary>執行緒</summary>
        public int Threads { get; init; }

        /// <summary>GDI 物件</summary>
        public int Gdi { get; init; }

        /// <summary>USER 物件</summary>
        public int User { get; init; }

        /// <summary>這段時間畫面執行緒做了幾件</summary>
        public int Operations { get; init; }

        /// <summary>畫面執行緒正在做的那一件是哪一支方法；讀不到是空字串</summary>
        public string Method { get; init; } = string.Empty;

        /// <summary>那一件的優先順序（WPF 的 DispatcherPriority）</summary>
        public string Priority { get; init; } = string.Empty;
    }

    #endregion
}
