using System.Diagnostics;
using System.Threading.Channels;

namespace InSpecTool.Core;

/// <summary>交給 InSpec 跑一次：用 iscmd 開跑，InSpec 有對話框出現就交出來，iscmd 或 InSpec 結束就收；都是 Windows 送來的通知，不輪詢</summary>
/// <remarks>只包 Windows 給的東西，不判斷對話框要填什麼；那些在 InspecLogic.Run。
/// iscmd /run 不加 /nowait：它結束就是 InSpec 跑完；InSpec 在跑完之前就不見了（按了停止、被關掉或當掉），iscmd 會一直等，收的時候結束它。
/// 對話框的通知（WinEvent）由開跑的那一條執行緒（畫面）收，同一個對話框只交出一次，只交 InSpec 那一個行程的標準對話框（#32770）。</remarks>
public sealed class Dialogs : IDisposable
{
    /// <summary>InSpec 出現的每一個對話框，照出現的先後；iscmd 或 InSpec 結束時寫完</summary>
    public ChannelReader<IntPtr> Shown => channel.Reader;

    /// <summary>iscmd 結束（InSpec 跑完）；InSpec 在那之前就不見、或沒有開跑是 false</summary>
    public bool Finished { get; private set; }

    /// <summary>iscmd 的回傳代碼；沒有跑完是 null</summary>
    public int? ExitCode { get; private set; }

    /// <summary>交出對話框的那一條通道</summary>
    private readonly Channel<IntPtr> channel = Channel.CreateUnbounded<IntPtr>();

    /// <summary>已經交出過的對話框</summary>
    private readonly HashSet<IntPtr> handled = [];

    /// <summary>Windows 有視窗出現時叫的那一支（留著，不被回收）</summary>
    private readonly Native.WinEventProc proc;

    /// <summary>對話框出現、開始的兩個通知</summary>
    private readonly List<IntPtr> hooks = [];

    /// <summary>開跑的 iscmd；沒有開跑是 null</summary>
    private readonly Process? go;

    /// <summary>iscmd、InSpec 誰先結束算誰：兩邊的結束通知從不同的執行緒來，一次只收一個</summary>
    private readonly object gate = new();

    /// <summary>收過了</summary>
    private bool closed;

    /// <summary>開跑：聽 InSpec 的對話框、開 iscmd；不開跑（等 InSpec 開起來的時候按了停止）就直接收</summary>
    /// <param name="inspec">這一次在用的那一支 InSpec</param>
    /// <param name="start">iscmd 要跑的那一份；不開跑是 null</param>
    public Dialogs(Process inspec, ProcessStartInfo? start)
    {
        proc = Seen;
        hooks.AddRange(new[] { Native.ObjectShow, Native.DialogStart }
            .Where(_ => start is not null)
            .Select(kind => Native.SetWinEventHook(kind, kind, IntPtr.Zero, proc, (uint)inspec.Id, 0, 0)));

        go = start is null ? null : new Process { StartInfo = start, EnableRaisingEvents = true };
        if (go is not null) go.Exited += (_, _) => Close(true);
        inspec.EnableRaisingEvents = true;
        inspec.Exited += (_, _) => Close(false);
        go?.Start();

        if (start is null || inspec.HasExited) Close(false);
    }

    /// <summary>收：還沒跑完的 iscmd 結束它，不再聽對話框</summary>
    public void Dispose()
    {
        if (go is not null && !Finished && !go.HasExited) go.Kill();

        hooks.Where(one => one != IntPtr.Zero).ToList().ForEach(one => Native.UnhookWinEvent(one));
        GC.KeepAlive(proc);
    }

    /// <summary>有視窗出現：InSpec 的標準對話框、還沒交出過的，交出來</summary>
    private void Seen(IntPtr hook, uint kind, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || Native.ClassOf(hwnd) != "#32770" || !handled.Add(hwnd)) return;

        channel.Writer.TryWrite(hwnd);
    }

    /// <summary>iscmd 或 InSpec 結束了：先結束的那一個算數，對話框的通道寫完</summary>
    /// <param name="finished">iscmd 結束（InSpec 跑完）</param>
    private void Close(bool finished)
    {
        lock (gate)
        {
            if (closed) return;

            closed = true;
            Finished = finished;
            ExitCode = finished ? go!.ExitCode : null;
            channel.Writer.TryComplete();
        }
    }
}
