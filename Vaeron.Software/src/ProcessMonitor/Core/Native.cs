using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ProcessMonitor.Core;

/// <summary>問 Windows、叫 Windows 做的每一件事，寫成有型別的呼叫</summary>
/// <remarks>
/// 這裡只有 Windows 的規矩：結構怎麼排、旗標是什麼、碼代表什麼、紀錄怎麼拆。要問什麼、什麼時候做、做完寫什麼回資料庫在 MonitorLogic。
/// 做不到不丟例外，照 Windows 回的原因回字串（空字串是做到了）。x64、x86 共用，指標大小照 IntPtr.Size。
/// </remarks>
internal static class Native
{
    #region 程式

    /// <summary>這一份 HelixStudio 有沒有系統管理員權限</summary>
    public static bool Admin() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>這台電腦上每一個程序這一刻的值（pid 0 是閒置，不是程式）；讀不到路徑的路徑是空字串</summary>
    public static List<ProcessFact> Processes()
    {
        var found = new List<ProcessFact>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0)
                {
                    continue;
                }

                // 執行緒與控制代碼是 GetProcesses 那一刻的快照，程序之後結束也讀得到
                var one = new ProcessFact { Pid = p.Id, Name = p.ProcessName, Threads = p.Threads.Count, Handles = p.HandleCount };
                var handle = OpenProcess(QueryLimited, false, p.Id);
                if (handle != IntPtr.Zero)
                {
                    one.Readable = true;
                    var length = 1024u;
                    var path = new StringBuilder((int)length);
                    one.Path = QueryFullProcessImageNameW(handle, 0, path, ref length) ? path.ToString() : string.Empty;
                    if (GetProcessTimes(handle, out var create, out _, out var kernel, out var user))
                    {
                        one.CpuTime = kernel + user;
                        one.Start = create > 0 ? DateTime.FromFileTime(create) : null;
                    }

                    if (GetProcessIoCounters(handle, out var io))
                    {
                        one.IoBytes = io.ReadBytes + io.WriteBytes;
                        one.WriteBytes = io.WriteBytes;
                    }

                    if (GetProcessMemoryInfo(handle, out var memory, (uint)Marshal.SizeOf<MemoryCounters>()))
                    {
                        one.PrivateBytes = (long)memory.PrivateUsage;
                    }

                    one.Priority = (int)GetPriorityClass(handle);
                    IsProcessCritical(handle, out var critical);
                    one.Critical = critical;
                    CloseHandle(handle);
                }

                ProcessIdToSessionId(p.Id, out var session);
                one.Session = (int)session;
                found.Add(one);
            }
        }

        return found;
    }

    /// <summary>一個程序的完整路徑；讀不到是空字串</summary>
    /// <param name="pid">程序編號</param>
    public static string ImagePath(int pid)
    {
        var handle = OpenProcess(QueryLimited, false, pid);
        var length = 1024u;
        var path = new StringBuilder((int)length);
        var read = handle != IntPtr.Zero && QueryFullProcessImageNameW(handle, 0, path, ref length);
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return read ? path.ToString() : string.Empty;
    }

    /// <summary>一個程序啟動時的命令列（例：cmd.exe 跑的那一支 .bat 的路徑只在這裡）；讀不到是空字串</summary>
    /// <param name="pid">程序編號</param>
    public static string CommandLine(int pid)
    {
        var handle = OpenProcess(QueryLimited, false, pid);
        var buffer = Marshal.AllocHGlobal(65536);
        try
        {
            // ProcessCommandLineInformation：回來的是一個 UNICODE_STRING，字接在它後面
            var read = handle != IntPtr.Zero && NtQueryInformationProcess(handle, 60, buffer, 65536, out _) == 0;
            var length = read ? Marshal.ReadInt16(buffer) : (short)0;
            return length > 0 ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size), length / 2) : string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            _ = handle != IntPtr.Zero && CloseHandle(handle);
        }
    }

    /// <summary>一個檔案自己寫的說明與版本；沒有是空字串</summary>
    /// <param name="path">檔案的完整路徑</param>
    public static FileFact File(string path)
    {
        var version = System.IO.File.Exists(path) ? FileVersionInfo.GetVersionInfo(path) : null;
        return new FileFact
        {
            Description = (version?.FileDescription ?? string.Empty).Trim(),
            Version = (version?.ProductVersion ?? version?.FileVersion ?? string.Empty).Trim(),
        };
    }

    /// <summary>改一個程序的優先順序類別</summary>
    /// <param name="pid">程序編號</param>
    /// <param name="priority">Windows 的優先順序類別值</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string SetPriority(int pid, int priority)
    {
        var handle = OpenProcess(SetInformation | QueryLimited, false, pid);
        var done = handle != IntPtr.Zero && SetPriorityClass(handle, (uint)priority);
        var why = done ? string.Empty : new Win32Exception(Marshal.GetLastWin32Error()).Message;
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return why;
    }

    /// <summary>結束一個程序（結束代碼 1）</summary>
    /// <param name="pid">程序編號</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string Terminate(int pid)
    {
        var handle = OpenProcess(TerminateRight, false, pid);
        var done = handle != IntPtr.Zero && TerminateProcess(handle, 1);
        var why = done ? string.Empty : new Win32Exception(Marshal.GetLastWin32Error()).Message;
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return why;
    }

    /// <summary>一個程序沒在用的記憶體還給系統（清空它的工作集，要用時 Windows 再分頁進來）</summary>
    /// <param name="pid">程序編號</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string Trim(int pid)
    {
        var handle = OpenProcess(SetQuota | QueryLimited, false, pid);
        var done = handle != IntPtr.Zero && EmptyWorkingSet(handle);
        var why = done ? string.Empty : new Win32Exception(Marshal.GetLastWin32Error()).Message;
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return why;
    }

    /// <summary>每一個程序結束時的結束代碼：看著的程序各開一個代碼，結束了才讀得到它的結束代碼</summary>
    /// <remarks>代碼開著，Windows 就不會把同一個編號給別的程序，所以讀到的一定是它的。</remarks>
    /// <param name="ended">看著的程序結束了：結束的那一刻 Windows 通知（等它的代碼變成有信號）</param>
    public sealed class Exits(Action ended) : IDisposable
    {
        private readonly Dictionary<int, IntPtr> held = [];

        /// <summary>每一個看著的程序：等它結束的登記</summary>
        private readonly Dictionary<int, RegisteredWaitHandle> waits = [];

        /// <summary>開始看這幾個程序；看過的不再開；開得到代碼的，結束時請 Windows 通知</summary>
        /// <param name="pids">程序編號</param>
        public void Watch(IEnumerable<int> pids)
        {
            foreach (var pid in pids.Where(one => !held.ContainsKey(one)))
            {
                var handle = OpenProcess(QueryLimited | Synchronize, false, pid);
                held[pid] = handle;
                _ = handle != IntPtr.Zero && waits.TryAdd(pid, ThreadPool.RegisterWaitForSingleObject(new ProcessHandle(handle), (_, _) => ended(), null, Timeout.Infinite, true));
            }
        }

        /// <summary>看著的程序裡已經結束的：它的結束代碼（開不了代碼的是 null）；讀完就不再看</summary>
        public Dictionary<int, int?> Collect()
        {
            var gone = new Dictionary<int, int?>();
            foreach (var (pid, handle) in held.ToList())
            {
                var ended = handle == IntPtr.Zero || WaitForSingleObject(handle, 0) == 0;
                if (!ended)
                {
                    continue;
                }

                gone[pid] = handle != IntPtr.Zero && GetExitCodeProcess(handle, out var code) ? (int)code : null;

                // 等執行緒集區真的不再等這個代碼（它通知放掉了），才關代碼：先關的話，集區會去等一個已經關掉、甚至被別人拿去用的代碼
                if (waits.Remove(pid, out var wait))
                {
                    using var released = new ManualResetEvent(false);
                    _ = wait.Unregister(released) && released.WaitOne();
                }

                _ = handle != IntPtr.Zero && CloseHandle(handle);
                held.Remove(pid);
            }

            // 開不了代碼的只在它不在了才算結束
            var alive = Process.GetProcesses().Select(one => { using (one) { return one.Id; } }).ToHashSet();
            return gone.Where(one => one.Value is not null || !alive.Contains(one.Key)).ToDictionary(one => one.Key, one => one.Value);
        }

        /// <summary>放掉每一個代碼：集區不再等了才關</summary>
        public void Dispose()
        {
            waits.Values.ToList().ForEach(one =>
            {
                using var released = new ManualResetEvent(false);
                _ = one.Unregister(released) && released.WaitOne();
            });
            waits.Clear();
            held.Values.Where(one => one != IntPtr.Zero).ToList().ForEach(one => CloseHandle(one));
            held.Clear();
        }
    }

    /// <summary>給執行緒集區等的程序代碼：只包住，不另外開一個事件（ManualResetEvent 會先開一個自己的代碼，換掉之後那一個要等 GC 才關）；代碼由 Exits 關</summary>
    private sealed class ProcessHandle : WaitHandle
    {
        public ProcessHandle(IntPtr handle)
        {
            SafeWaitHandle = new SafeWaitHandle(handle, false);
        }
    }

    #endregion

    #region 視窗

    /// <summary>看得到的頂層視窗裡，Windows 判定沒有回應的那幾個程序（5 秒沒處理訊息）；Ghost 是 dwm 替卡住的視窗畫的替身，不是 dwm 卡住</summary>
    public static HashSet<int> HungPids()
    {
        var hung = new HashSet<int>();
        EnumWindows((window, _) =>
        {
            var kind = new StringBuilder(16);
            if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && IsHungAppWindow(window) && GetClassNameW(window, kind, kind.Capacity) > 0 && kind.ToString() != "Ghost")
            {
                GetWindowThreadProcessId(window, out var pid);
                hung.Add(pid);
            }

            return true;
        }, IntPtr.Zero);
        return hung;
    }

    /// <summary>使用者正在看的那一個：最前面的視窗是哪一個程序的</summary>
    public static int ForegroundPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid;
    }

    /// <summary>Windows 現在不要被打擾：忙碌（2）、全螢幕的遊戲或影片（3）、簡報模式（4）、安靜時段（6）</summary>
    public static bool Quiet() =>
        SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4 or 6;

    /// <summary>工作列上那一格一直閃，直到視窗被叫到前面</summary>
    /// <param name="window">視窗的代碼</param>
    public static void Flash(IntPtr window)
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = 0x3 | 0xC, Count = 0, Timeout = 0 };
        FlashWindowEx(ref info);
    }

    /// <summary>在檔案總管打開它所在的資料夾，選著它</summary>
    /// <param name="path">檔案的完整路徑</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string Reveal(string path)
    {
        try
        {
            using var shown = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return string.Empty;
        }
        catch (Win32Exception fault)
        {
            return fault.Message;
        }
    }

    #endregion

    #region GPU

    /// <summary>每一個程序的 GPU %：PDH 的 GPU 引擎計數器，開一次、每次收一次；同一個程序同一類引擎加總、取最大的那一類（和工作管理員一樣）</summary>
    public sealed class Gpu : IDisposable
    {
        private readonly IntPtr query;

        private readonly IntPtr counter;

        /// <summary>打開計數器，先收一次（第二次收才有值）</summary>
        public Gpu()
        {
            PdhOpenQueryW(null, IntPtr.Zero, out query);
            PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter);
            PdhCollectQueryData(query);
        }

        /// <summary>收一次：每一個程序的 GPU %</summary>
        public Dictionary<int, double> Read()
        {
            var engines = new Dictionary<int, Dictionary<string, double>>();
            PdhCollectQueryData(query);
            var size = 0u;
            PdhGetFormattedCounterArrayW(counter, 0x200 | 0x8000, ref size, out _, IntPtr.Zero);
            var items = GC.AllocateArray<byte>((int)Math.Max(size, 1), pinned: true);
            var at = Marshal.UnsafeAddrOfPinnedArrayElement(items, 0);
            var count = 0u;
            var read = size > 0 && PdhGetFormattedCounterArrayW(counter, 0x200 | 0x8000, ref size, out count, at) == 0;

            // PDH_FMT_COUNTERVALUE_ITEM_W：名稱指標、狀態、double；x64、x86 都是 24 個位元組，值在 16；名稱是 pid_1234_..._engtype_3D
            for (var i = 0; read && i < count; i++)
            {
                var item = at + (i * 24);
                var parts = (Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? string.Empty).Split('_');
                var pidAt = Array.IndexOf(parts, "pid");
                var typeAt = Array.IndexOf(parts, "engtype");
                if (pidAt >= 0 && typeAt >= 0 && int.TryParse(parts[pidAt + 1], out var pid))
                {
                    var type = string.Join("_", parts.Skip(typeAt + 1));
                    var one = engines.TryGetValue(pid, out var held) ? held : engines[pid] = [];
                    one[type] = one.GetValueOrDefault(type) + BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                }
            }

            // 釘住的陣列只是不會被搬動；程式後面只用它的位址、不再用到陣列本身時，GC 一樣會把它收掉，Windows 寫進去、我們讀出來的那一塊就變成別人的（2026-11-18 VM 實測：簽章那一條執行緒在 WinVerifyTrust 裡 0xc0000005，整個 HelixStudio 結束）
            GC.KeepAlive(items);
            return engines.ToDictionary(one => one.Key, one => one.Value.Values.Max());
        }

        /// <summary>關掉查詢</summary>
        public void Dispose() =>
            PdhCloseQuery(query);
    }

    #endregion

    #region 連線與埠

    /// <summary>這台電腦上全部的 TCP 連線、聽著的 TCP 埠與 UDP（IPv4、IPv6），帶擁有的程序</summary>
    public static List<SocketFact> Sockets()
    {
        var found = new List<SocketFact>();
        foreach (var (family, tcp) in new[] { (2, true), (23, true), (2, false), (23, false) })
        {
            // 先問要多大、再拿；表在兩次之間變大就再問一次
            var size = 0;
            _ = tcp ? GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0) : GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, 1, 0);
            for (var tries = 0; tries < 4; tries++)
            {
                size += 4096;
                var buffer = GC.AllocateArray<byte>(size, pinned: true);
                var table = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
                var asked = tcp ? GetExtendedTcpTable(table, ref size, false, family, 5, 0) : GetExtendedUdpTable(table, ref size, false, family, 1, 0);
                if (asked != 0)
                {
                    continue;
                }

                // 一列多寬、程序、位址與埠在哪：TCP_TABLE_OWNER_PID_ALL、UDP_TABLE_OWNER_PID；埠是網路位元組順序，在 DWORD 的前兩個位元組
                var width = (tcp, family) switch { (true, 2) => 24, (true, _) => 56, (false, 2) => 12, _ => 28 };
                for (var i = 0; i < Marshal.ReadInt32(table); i++)
                {
                    var row = table + 4 + (i * width);
                    found.Add((tcp, family) switch
                    {
                        (true, 2) => new SocketFact { Pid = Marshal.ReadInt32(row, 20), Protocol = "TCP", Local = Address(row, 4, 8, false), Remote = Address(row, 12, 16, false), Listening = Marshal.ReadInt32(row) == 2 },
                        (true, _) => new SocketFact { Pid = Marshal.ReadInt32(row, 52), Protocol = "TCP", Local = Address(row, 0, 20, true), Remote = Address(row, 24, 44, true), Listening = Marshal.ReadInt32(row, 48) == 2 },
                        (false, 2) => new SocketFact { Pid = Marshal.ReadInt32(row, 8), Protocol = "UDP", Local = Address(row, 0, 4, false), Remote = string.Empty, Listening = true },
                        _ => new SocketFact { Pid = Marshal.ReadInt32(row, 24), Protocol = "UDP", Local = Address(row, 0, 20, true), Remote = string.Empty, Listening = true },
                    });
                }

                // 表讀完之前陣列不能被收掉（見 Gpu.Read）
                GC.KeepAlive(buffer);
                break;
            }
        }

        return found;
    }

    /// <summary>表裡的一個位址與埠：IPv4 是 a.b.c.d:埠，IPv6 是 [位址]:埠</summary>
    private static string Address(IntPtr row, int addressAt, int portAt, bool v6)
    {
        var port = (Marshal.ReadByte(row, portAt) << 8) | Marshal.ReadByte(row, portAt + 1);
        return v6
            ? $"[{new IPAddress(Enumerable.Range(0, 16).Select(b => Marshal.ReadByte(row, addressAt + b)).ToArray())}]:{port}"
            : $"{new IPAddress((uint)Marshal.ReadInt32(row, addressAt))}:{port}";
    }

    #endregion

    #region 元件

    /// <summary>一個程序載入的每一個模組（32、64 位元的都列）的完整路徑</summary>
    /// <param name="pid">程序編號</param>
    /// <returns>模組路徑，與讀不到的原因（讀得到是空字串）</returns>
    public static (List<string> Paths, string Fault) Modules(int pid)
    {
        var handle = OpenProcess(QueryInformation | VmRead, false, pid);
        var why = handle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        var listed = new IntPtr[1024];
        var needed = 0u;
        var got = why == 0 && EnumProcessModulesEx(handle, listed, (uint)(listed.Length * IntPtr.Size), out needed, 3);
        why = why == 0 && !got ? Marshal.GetLastWin32Error() : why;

        // 模組比備好的多：照它要的大小再拿一次
        if (got && needed > listed.Length * IntPtr.Size)
        {
            listed = new IntPtr[(needed / IntPtr.Size) + 64];
            got = EnumProcessModulesEx(handle, listed, (uint)(listed.Length * IntPtr.Size), out needed, 3);
            why = got ? 0 : Marshal.GetLastWin32Error();
        }

        var paths = listed
            .Take(got ? (int)Math.Min(needed / IntPtr.Size, listed.Length) : 0)
            .Select(module =>
            {
                var name = new StringBuilder(1024);
                GetModuleFileNameExW(handle, module, name, (uint)name.Capacity);
                return name.ToString();
            })
            .Where(one => one.Length > 0)
            .ToList();
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return (paths, why == 0 ? string.Empty : new Win32Exception(why).Message);
    }

    #endregion

    #region 簽章

    /// <summary>一個檔案的數位簽章：先看檔案內嵌的，沒有再找系統目錄簽章（Windows 自己的檔大多簽在目錄裡）；不查撤銷、不跳任何視窗</summary>
    /// <param name="path">檔案的完整路徑</param>
    public static SignerFact Signer(string path)
    {
        // 交給 Windows 的結構都放在釘住的陣列裡（不會被搬動，也不用自己放掉）
        var fileName = GC.AllocateArray<char>(path.Length + 1, pinned: true);
        path.CopyTo(fileName);
        var file = Marshal.UnsafeAddrOfPinnedArrayElement(fileName, 0);

        // WINTRUST_FILE_INFO：cbStruct、路徑、檔案代碼、已知主體
        var p = IntPtr.Size;
        var fileInfo = GC.AllocateArray<byte>(p * 4, pinned: true);
        var fileAt = Marshal.UnsafeAddrOfPinnedArrayElement(fileInfo, 0);
        Marshal.WriteInt32(fileAt, p * 4);
        Marshal.WriteIntPtr(fileAt, p, file);

        // 檔案內嵌的簽章；0x800B0100 是沒有簽章，才去找系統目錄
        var embedded = Verify(1, fileAt);
        GC.KeepAlive(fileInfo);
        if (embedded.Code != unchecked((int)0x800B0100))
        {
            GC.KeepAlive(fileName);
            return embedded.Code == 0
                ? new SignerFact { Signed = true, Name = embedded.Name }
                : new SignerFact { Fault = new Win32Exception(embedded.Code).Message };
        }

        // 系統目錄：算這個檔的雜湊，找收著它的目錄檔；開不了檔、算不出雜湊、找不到目錄檔都是沒有簽章
        using var handle = CreateFileW(path, 0x80000000, 0x7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var raw = handle.IsInvalid ? IntPtr.Zero : handle.DangerousGetHandle();
        var admin = IntPtr.Zero;
        var acquired = raw != IntPtr.Zero && CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0);
        var hashSize = 0u;
        _ = acquired && CryptCATAdminCalcHashFromFileHandle2(admin, raw, ref hashSize, null, 0);
        var hash = new byte[hashSize];
        var hashed = hash.Length > 0 && CryptCATAdminCalcHashFromFileHandle2(admin, raw, ref hashSize, hash, 0);
        var catalog = hashed ? CryptCATAdminEnumCatalogFromHash(admin, hash, hashSize, 0, IntPtr.Zero) : IntPtr.Zero;

        // CATALOG_INFO：cbStruct ＋ 260 個字的目錄檔路徑
        var catInfo = GC.AllocateArray<byte>(4 + (260 * 2), pinned: true);
        var catInfoAt = Marshal.UnsafeAddrOfPinnedArrayElement(catInfo, 0);
        Marshal.WriteInt32(catInfoAt, catInfo.Length);
        _ = catalog != IntPtr.Zero && CryptCATCatalogInfoFromContext(catalog, catInfoAt, 0);
        var catPath = Pinned($"{Marshal.PtrToStringUni(catInfoAt + 4)}\0");
        var memberTag = Pinned($"{Convert.ToHexString(hash)}\0");
        var hashCopy = GC.AllocateArray<byte>(Math.Max(1, hash.Length), pinned: true);
        hash.CopyTo(hashCopy, 0);

        // WINTRUST_CATALOG_INFO
        var info = GC.AllocateArray<byte>(8 + (p * 6) + 8 + (p * 2), pinned: true);
        var infoAt = Marshal.UnsafeAddrOfPinnedArrayElement(info, 0);
        var place = 8;
        foreach (var value in new[] { Marshal.UnsafeAddrOfPinnedArrayElement(catPath, 0), Marshal.UnsafeAddrOfPinnedArrayElement(memberTag, 0), file, raw, Marshal.UnsafeAddrOfPinnedArrayElement(hashCopy, 0) })
        {
            place = (place + p - 1) / p * p;
            Marshal.WriteIntPtr(infoAt, place, value);
            place += p;
        }

        Marshal.WriteInt32(infoAt, place, hash.Length);
        place += 4;
        foreach (var value in new[] { IntPtr.Zero, admin })
        {
            place = (place + p - 1) / p * p;
            Marshal.WriteIntPtr(infoAt, place, value);
            place += p;
        }

        Marshal.WriteInt32(infoAt, (place + p - 1) / p * p);
        var listed = catalog != IntPtr.Zero ? Verify(2, infoAt) : (Code: 0, Name: string.Empty);

        // Windows 讀完這幾塊之前，陣列都不能被收掉（見 Gpu.Read）
        GC.KeepAlive(fileName);
        GC.KeepAlive(catInfo);
        GC.KeepAlive(catPath);
        GC.KeepAlive(memberTag);
        GC.KeepAlive(hashCopy);
        GC.KeepAlive(info);

        // 放掉目錄檔與目錄的代碼
        _ = catalog != IntPtr.Zero && CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
        _ = acquired && CryptCATAdminReleaseContext(admin, 0);

        return catalog == IntPtr.Zero ? new SignerFact()
            : listed.Code == 0 ? new SignerFact { Signed = true, Name = listed.Name }
            : new SignerFact { Fault = new Win32Exception(listed.Code).Message };
    }

    /// <summary>驗一次（內嵌或系統目錄）：WINTRUST_DATA 照 x64／x86 的對齊寫，驗過就從簽章鏈拿簽章者，再關掉這一次驗證留下的狀態</summary>
    private static (int Code, string Name) Verify(uint choice, IntPtr info)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var p = IntPtr.Size;
        var data = GC.AllocateArray<byte>(p == 8 ? 88 : 52, pinned: true);
        var dataAt = Marshal.UnsafeAddrOfPinnedArrayElement(data, 0);

        // cbStruct、pPolicyCallbackData、pSIPClientData、dwUIChoice（2 不跳視窗）、fdwRevocationChecks、dwUnionChoice、聯集的指標、dwStateAction、hWVTStateData、pwszURLReference、dwProvFlags
        var at = 0;
        var actionAt = 0;
        var stateAt = 0;
        foreach (var (kind, value) in new (char Kind, long Value)[] { ('i', data.Length), ('p', 0), ('p', 0), ('i', 2), ('i', 0), ('i', choice), ('p', info.ToInt64()), ('a', 1), ('s', 0), ('p', 0), ('i', 0x10 | 0x1000) })
        {
            at = kind is 'p' or 's' ? (at + p - 1) / p * p : at;
            actionAt = kind == 'a' ? at : actionAt;
            stateAt = kind == 's' ? at : stateAt;
            _ = kind is 'p' or 's' ? WriteIntPtr(dataAt, at, new IntPtr(value)) : WriteInt32(dataAt, at, (int)value);
            at += kind is 'p' or 's' ? p : 4;
        }

        var code = WinVerifyTrust(new IntPtr(-1), ref action, dataAt);
        var signer = code == 0 ? WTHelperGetProvSignerFromChain(WTHelperProvDataFromStateData(Marshal.ReadIntPtr(dataAt, stateAt)), 0, false, 0) : IntPtr.Zero;
        var chain = signer == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(signer, 16);
        var cert = chain == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(chain, p);
        var name = cert == IntPtr.Zero ? string.Empty : new X509Certificate2(cert).GetNameInfo(X509NameType.SimpleName, false);

        // WTD_STATEACTION_CLOSE
        Marshal.WriteInt32(dataAt, actionAt, 2);
        WinVerifyTrust(new IntPtr(-1), ref action, dataAt);

        // 關掉這一次驗證之前，WINTRUST_DATA 那一塊都不能被收掉（見 Gpu.Read）
        GC.KeepAlive(data);
        return (code, name);
    }

    private static bool WriteIntPtr(IntPtr at, int offset, IntPtr value)
    {
        Marshal.WriteIntPtr(at, offset, value);
        return true;
    }

    private static bool WriteInt32(IntPtr at, int offset, int value)
    {
        Marshal.WriteInt32(at, offset, value);
        return true;
    }

    private static char[] Pinned(string text)
    {
        var pinned = GC.AllocateArray<char>(text.Length, pinned: true);
        text.CopyTo(pinned);
        return pinned;
    }

    #endregion

    #region 防火牆

    /// <summary>Windows 防火牆對一支軟體加上（或拿掉）不准連出、連入的兩條封鎖規則；同名的先拿掉（拿到沒有為止），要擋再加</summary>
    /// <param name="path">軟體的完整路徑</param>
    /// <param name="block">true 是擋，false 是拿掉</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string Firewall(string path, bool block)
    {
        var policy = (INetFwPolicy2)Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
        var codes = new List<int>();
        var gotRules = policy.GetRules(out var rules);
        codes.Add(gotRules);
        foreach (var (direction, word) in new[] { (2, "連出"), (1, "連入") }.Where(_ => gotRules == 0))
        {
            var name = $"HelixStudio 軟體監控 · {word} · {path}";
            for (var tries = 0; tries < 8 && rules.Item(name, out _) == 0; tries++)
            {
                codes.Add(rules.Remove(name));
            }

            if (block)
            {
                var rule = (INetFwRule)Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule")!)!;
                codes.Add(rule.PutName(name));
                codes.Add(rule.PutApplicationName(path));
                codes.Add(rule.PutAction(0));
                codes.Add(rule.PutDirection(direction));
                codes.Add(rule.PutEnabled(-1));
                codes.Add(rule.PutProfiles(0x7FFFFFFF));
                codes.Add(rules.Add(rule));
            }
        }

        return codes.Where(one => one != 0).Select(one => Marshal.GetExceptionForHR(one)?.Message ?? $"0x{one:x8}").FirstOrDefault() ?? string.Empty;
    }

    #endregion

    #region 開機自動執行

    /// <summary>這台電腦上每一個開機自動執行（跟工作管理員「啟動應用程式」同一套）：登錄檔 Run（含 32 位元那一份）、啟動資料夾、開機或登入觸發的排程工作；停用了的也列（照工作管理員記在 StartupApproved 的、排程工作的 Enabled）</summary>
    public static List<StartupFact> Startups()
    {
        var found = new List<StartupFact>();

        // 登錄檔 Run：停用記在 Explorer\StartupApproved\Run（32 位元那一份記在 Run32），值的第一個位元組是單數就是停用
        foreach (var (root, rootName, rootWord) in new[] { (Registry.LocalMachine, "HKLM", "HKEY_LOCAL_MACHINE"), (Registry.CurrentUser, "HKCU", "HKEY_CURRENT_USER") })
        {
            foreach (var (sub, approved) in new[] { (@"Software\Microsoft\Windows\CurrentVersion\Run", "Run"), (@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32") })
            {
                using var key = root.OpenSubKey(sub);
                using var states = root.OpenSubKey($@"{ApprovedKey}\{approved}");
                found.AddRange((key?.GetValueNames() ?? []).Select(name => new StartupFact
                {
                    Path = Target($"{key!.GetValue(name)}"),
                    Source = "run",
                    Location = $@"{rootName}\{sub}\{name}",
                    Where = $@"{rootWord}\{sub}",
                    Disabled = states?.GetValue(name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1,
                    Admin = root == Registry.LocalMachine,
                }));
            }
        }

        // 啟動資料夾：捷徑照它指到的檔案；停用記在 StartupApproved\StartupFolder（使用者的在 HKCU、給所有使用者的在 HKLM），值名稱是檔名
        var shell = Type.GetTypeFromProgID("WScript.Shell") is { } shellType ? Activator.CreateInstance(shellType) : null;
        foreach (var (folder, root) in new[] { (Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser), (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine) })
        {
            using var states = root.OpenSubKey($@"{ApprovedKey}\StartupFolder");
            found.AddRange((Directory.Exists(folder) ? Directory.GetFiles(folder) : []).Where(file => !file.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)).Select(file => new StartupFact
            {
                Path = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && shell is not null ? $"{((dynamic)shell).CreateShortcut(file).TargetPath}" : file,
                Source = "folder",
                Location = file,
                Where = folder,
                Disabled = states?.GetValue(Path.GetFileName(file)) is byte[] { Length: > 0 } state && (state[0] & 1) == 1,
                Admin = root == Registry.LocalMachine,
            }));
        }

        // 排程工作：有開機（BootTrigger）或登入（LogonTrigger）觸發、執行（Exec）程式的；讀不到的資料夾（沒有權限）跳過；不是以這個使用者執行的要系統管理員權限才改得了
        var me = WindowsIdentity.GetCurrent();
        var scheduler = (ITaskService)Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        var folders = new Stack<ITaskFolder>();
        if (scheduler.Connect(null, null, null, null) == 0 && scheduler.GetFolder("\\", out var top) == 0)
        {
            folders.Push(top);
        }

        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            var subCount = 0;
            var subs = folder.GetFolders(0, out var subList) == 0 && subList.GetCount(out subCount) == 0;
            for (var i = 1; subs && i <= subCount; i++)
            {
                _ = subList.GetItem(i, out var sub) == 0 && Push(folders, sub);
            }

            // 隱藏的工作也算（TASK_ENUM_HIDDEN＝1）
            var taskCount = 0;
            var tasks = folder.GetTasks(1, out var taskList) == 0 && taskList.GetCount(out taskCount) == 0;
            for (var i = 1; tasks && i <= taskCount; i++)
            {
                if (taskList.GetItem(i, out var task) != 0 || task.GetPath(out var taskPath) != 0 || task.GetXml(out var xml) != 0)
                {
                    continue;
                }

                var definition = XDocument.Parse(xml).Descendants().ToList();
                var atStart = definition.Any(one => one.Name.LocalName is "BootTrigger" or "LogonTrigger");
                var user = definition.FirstOrDefault(one => one.Name.LocalName == "UserId")?.Value ?? string.Empty;
                var mine = user.Length > 0 && (user.Equals(me.Name, StringComparison.OrdinalIgnoreCase) || user.Equals(me.User?.Value, StringComparison.OrdinalIgnoreCase) || user.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase));
                var disabled = definition.Any(one => one.Name.LocalName == "Enabled" && one.Parent?.Name.LocalName == "Settings" && one.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase));
                found.AddRange(definition
                    .Where(one => atStart && one.Name.LocalName == "Exec")
                    .Select(one => new StartupFact
                    {
                        Path = Target($"{one.Elements().FirstOrDefault(two => two.Name.LocalName == "Command")?.Value}"),
                        Source = "task",
                        Location = taskPath,
                        Where = taskPath,
                        Disabled = disabled,
                        Admin = !mine,
                    }));
            }
        }

        return [.. found.Where(one => one.Path.Length > 0).DistinctBy(one => (one.Path.ToLowerInvariant(), one.Source, one.Location))];
    }

    /// <summary>停用或啟用一個開機自動執行（跟工作管理員一樣，不刪掉）：登錄檔、啟動資料夾寫 StartupApproved；排程工作改 Enabled</summary>
    /// <param name="startup">那一個開機自動執行</param>
    /// <param name="enable">true 是啟用，false 是停用</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string SetStartup(StartupFact startup, bool enable)
    {
        try
        {
            // StartupApproved 的值：12 個位元組，第一個 2 是啟用、3 是停用，停用時後面 8 個是停用的時刻（FILETIME）
            var state = new byte[12];
            state[0] = (byte)(enable ? 2 : 3);
            BitConverter.GetBytes(enable ? 0L : DateTime.Now.ToFileTime()).CopyTo(state, 4);

            switch (startup.Source)
            {
                // HKLM\Software\...\Run\值名稱：最後一段是值名稱；32 位元那一份記在 Run32
                case "run":
                    var cut = startup.Location.LastIndexOf('\\');
                    var root = startup.Location.StartsWith("HKLM", StringComparison.Ordinal) ? Registry.LocalMachine : Registry.CurrentUser;
                    var list = startup.Location.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? "Run32" : "Run";
                    using (var key = root.CreateSubKey($@"{ApprovedKey}\{list}", writable: true))
                    {
                        key.SetValue(startup.Location[(cut + 1)..], state, RegistryValueKind.Binary);
                    }

                    return string.Empty;

                case "folder":
                    var common = startup.Where.Equals(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StringComparison.OrdinalIgnoreCase);
                    using (var key = (common ? Registry.LocalMachine : Registry.CurrentUser).CreateSubKey($@"{ApprovedKey}\StartupFolder", writable: true))
                    {
                        key.SetValue(Path.GetFileName(startup.Location), state, RegistryValueKind.Binary);
                    }

                    return string.Empty;

                case "task":
                    var scheduler = (ITaskService)Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                    var code = scheduler.Connect(null, null, null, null);
                    code = code == 0 && scheduler.GetFolder("\\", out var top) == 0 ? top.GetTask(startup.Location, out var task) is var got && got == 0 ? task.PutEnabled((short)(enable ? -1 : 0)) : got : code;
                    return code == 0 ? string.Empty : Marshal.GetExceptionForHR(code)?.Message ?? $"0x{code:x8}";

                default:
                    return string.Empty;
            }
        }
        catch (Exception fault) when (fault is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return fault.Message;
        }
    }

    /// <summary>工作管理員記停用、啟用的機碼（HKLM、HKCU 底下各一份）</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    private static bool Push(Stack<ITaskFolder> folders, ITaskFolder folder)
    {
        folders.Push(folder);
        return true;
    }

    /// <summary>一行命令列裡的程式路徑：引號裡的、或到 .exe 為止；環境變數與 \SystemRoot\、\??\、system32\ 展開</summary>
    private static string Target(string line)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        line = Environment.ExpandEnvironmentVariables(line.Trim());
        var path = line.StartsWith('"')
            ? line[1..].Split('"')[0]
            : line.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is var end and >= 0 ? line[..(end + 4)] : line.Split(' ')[0];
        path = path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase) ? Path.Combine(windows, path[12..]) : path;
        path = path.StartsWith(@"\??\") ? path[4..] : path;
        return path.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) ? Path.Combine(windows, path) : path;
    }

    #endregion

    #region 專注

    /// <summary>這台電腦每一顆核心（位元遮罩）</summary>
    public static long Cores()
    {
        GetProcessAffinityMask(GetCurrentProcess(), out _, out var system);
        return (long)system;
    }

    /// <summary>一個程序現在可以用哪幾顆核心；讀不到是 null</summary>
    /// <param name="pid">程序編號</param>
    public static long? Affinity(int pid)
    {
        var handle = OpenProcess(QueryLimited, false, pid);
        var mask = UIntPtr.Zero;
        var read = handle != IntPtr.Zero && GetProcessAffinityMask(handle, out mask, out _);
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return read ? (long)mask : null;
    }

    /// <summary>改一個程序可以用哪幾顆核心</summary>
    /// <param name="pid">程序編號</param>
    /// <param name="mask">位元遮罩</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string SetAffinity(int pid, long mask)
    {
        var handle = OpenProcess(SetInformation | QueryLimited, false, pid);
        var done = handle != IntPtr.Zero && SetProcessAffinityMask(handle, (UIntPtr)(ulong)mask);
        var why = done ? string.Empty : new Win32Exception(Marshal.GetLastWin32Error()).Message;
        _ = handle != IntPtr.Zero && CloseHandle(handle);
        return why;
    }

    /// <summary>其他軟體的 CPU 使用率上限：一個有名字的 Windows 工作物件，放進去的程序合起來不超過上限；HelixStudio 重開時用名字接回同一個</summary>
    /// <remarks>程序放進去就拿不出來（Windows 的規矩）；不限制時把上限關掉，程序留在裡面也不受影響。</remarks>
    public sealed class CpuCap : IDisposable
    {
        private readonly IntPtr job = CreateJobObjectW(IntPtr.Zero, "HelixStudio.ProcessMonitor.CpuCap");

        /// <summary>把一個程序放進來</summary>
        /// <param name="pid">程序編號</param>
        /// <returns>做不到的原因；做到是空字串</returns>
        public string Add(int pid)
        {
            var handle = OpenProcess(SetQuota | TerminateRight, false, pid);
            var done = job != IntPtr.Zero && handle != IntPtr.Zero && AssignProcessToJobObject(job, handle);
            var why = done ? string.Empty : new Win32Exception(Marshal.GetLastWin32Error()).Message;
            _ = handle != IntPtr.Zero && CloseHandle(handle);
            return why;
        }

        /// <summary>設上限：1～100 %，0 是不限制（JOBOBJECT_CPU_RATE_CONTROL_INFORMATION：ENABLE | HARD_CAP，單位是萬分之一）</summary>
        /// <param name="percent">上限 %；0 是不限制</param>
        /// <returns>做不到的原因；做到是空字串</returns>
        public string Rate(int percent)
        {
            var info = new int[] { percent > 0 ? 0x1 | 0x4 : 0, percent * 100 };
            var done = job != IntPtr.Zero && SetInformationJobObject(job, 15, info, 8);
            var error = Marshal.GetLastWin32Error();

            // 關掉上限時，從來沒開過上限的工作物件 Windows 回「參數錯誤」（87）：本來就沒有上限，算做到（2026-12-14 VM 實測）
            return done || (job != IntPtr.Zero && percent == 0 && error == 87) ? string.Empty : new Win32Exception(error).Message;
        }

        /// <summary>放掉工作物件的代碼（裡面的程序還在跑時它不會消失，上限照設的）</summary>
        public void Dispose()
        {
            _ = job != IntPtr.Zero && CloseHandle(job);
        }
    }

    /// <summary>請 Windows 重讀電腦的原則（QoS 原則改過之後一次）</summary>
    public static void RefreshQos() =>
        RefreshPolicyEx(true, 1);

    /// <summary>Windows QoS 原則對一支軟體加上（或拿掉）上傳頻寬上限：寫進 HKLM\SOFTWARE\Policies\Microsoft\Windows\QoS（跟群組原則「原則式 QoS」同一個位置）；改完叫 RefreshQos 一次</summary>
    /// <remarks>QoS 只管送出去的（上傳）；Throttle Rate 照群組原則的單位寫 KB/s（要在 VM 實測確認）。</remarks>
    /// <param name="path">軟體的完整路徑</param>
    /// <param name="mbps">上限 MB/s；null 是拿掉</param>
    /// <returns>做不到的原因；做到是空字串</returns>
    public static string Throttle(string path, double? mbps)
    {
        try
        {
            var name = $@"SOFTWARE\Policies\Microsoft\Windows\QoS\HelixStudio 軟體監控 {Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12]}";
            Registry.LocalMachine.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            if (mbps is double rate)
            {
                using var key = Registry.LocalMachine.CreateSubKey(name, writable: true);
                foreach (var (field, value) in new[]
                {
                    ("Version", "1.0"), ("Application Name", path), ("Protocol", "*"), ("Local Port", "*"), ("Local IP", "*"), ("Local IP Prefix Length", "*"),
                    ("Remote Port", "*"), ("Remote IP", "*"), ("Remote IP Prefix Length", "*"), ("DSCP Value", "-1"), ("Throttle Rate", $"{Math.Max(1, (long)Math.Round(rate * 1024))}"),
                })
                {
                    key.SetValue(field, value, RegistryValueKind.String);
                }
            }

            return string.Empty;
        }
        catch (Exception fault) when (fault is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return fault.Message;
        }
    }

    #endregion

    #region 以系統管理員重新開啟

    /// <summary>以系統管理員重新開啟 HelixStudio：提權的工作已經登記在工作排程器（操作員同意過一次）就叫它執行，不再跳 UAC；
    /// 還沒登記才走 UAC，並帶 --register-elevation，讓起來的那一份把工作登記起來。新的那一份等這一份（--after PID）關掉才接手</summary>
    /// <param name="taskName">平台登記在工作排程器的工作名稱</param>
    /// <returns>Windows 的錯誤碼：0 是叫起來了；1223 是操作員在 UAC 按否</returns>
    public static int Elevate(string taskName)
    {
        var service = (ITaskService)Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        var scheduled = service.Connect(null, null, null, null) == 0
            && service.GetFolder("\\", out var folder) == 0
            && folder.GetTask(taskName, out var task) == 0 && task is not null
            && task.Run($"{Environment.ProcessId}", out _) == 0;
        var info = new ShellExecuteInfo
        {
            Size = (uint)Marshal.SizeOf<ShellExecuteInfo>(),
            Mask = 0x100,
            Verb = "runas",
            File = Environment.ProcessPath,
            Parameters = $"--after {Environment.ProcessId} --register-elevation",
            Show = 1,
        };
        return scheduled || ShellExecuteExW(ref info) ? 0 : Marshal.GetLastWin32Error();
    }

    #endregion

    #region 事件檢視器

    /// <summary>事件檢視器裡跟軟體出事有關的每一筆（應用程式：Application Error 1000、Application Hang 1002、Windows Error Reporting 1001、.NET Runtime 1025、1026；系統：Display 4101），舊的在前</summary>
    /// <remarks>內容是 Windows 寫好的那一段原文，換行收成空白；Windows 自己留著，過去的也讀得到。</remarks>
    public static List<LogFact> Logs() =>
        [.. LogQueries().SelectMany(query =>
        {
            var read = new List<LogFact>();
            using var reader = new EventLogReader(query);
            for (var record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
            {
                using (record)
                {
                    read.Add(Log(record));
                }
            }

            return read;
        }).OrderBy(one => one.Time)];

    /// <summary>之後新寫進事件檢視器的每一筆：Windows 寫進去時叫一次</summary>
    /// <param name="written">新的那一筆</param>
    /// <returns>關掉它就不再收</returns>
    public static IDisposable WatchLogs(Action<LogFact> written)
    {
        var watchers = LogQueries().Select(query => new EventLogWatcher(query)).ToList();
        foreach (var watcher in watchers)
        {
            watcher.EventRecordWritten += (_, e) =>
            {
                using var record = e.EventRecord;
                _ = record is not null && Call(written, Log(record));
            };
            watcher.Enabled = true;
        }

        return new Watching(watchers);
    }

    private static bool Call(Action<LogFact> act, LogFact fact)
    {
        act(fact);
        return true;
    }

    /// <summary>要讀的兩份記錄與每一份裡的那幾種</summary>
    private static EventLogQuery[] LogQueries() =>
    [
        new("Application", PathType.LogName, "*[System[(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002) or (Provider[@Name='Windows Error Reporting'] and EventID=1001) or (Provider[@Name='.NET Runtime'] and (EventID=1025 or EventID=1026))]]"),
        new("System", PathType.LogName, "*[System[Provider[@Name='Display'] and EventID=4101]]"),
    ];

    /// <summary>一筆紀錄：來源是「提供者 事件編號」，內容是 Windows 寫好的原文；是哪一個軟體的照 Windows 記的檔名（Display 這種整台的沒有）</summary>
    private static LogFact Log(EventRecord record)
    {
        var values = record.Properties.Select(one => $"{one.Value}").ToList();
        var text = Regex.Replace(SafeDescription(record), @"\s*\r?\n\s*", " ").Trim();
        return new LogFact
        {
            Time = record.TimeCreated ?? DateTime.Now,
            Source = $"{record.ProviderName} {record.Id}",
            Content = text,
            Exe = (record.ProviderName, record.Id) switch
            {
                ("Application Error", 1000) or ("Application Hang", 1002) when values.Count > 0 => values[0],
                ("Windows Error Reporting", 1001) when values.Count > 5 && values[5].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) => values[5],
                (".NET Runtime", _) => Regex.Match(text, @"Application: (\S+)").Groups[1].Value,
                _ => string.Empty,
            },
        };
    }

    /// <summary>Windows 寫好的那一段；這台沒裝那個提供者的訊息檔時照它記的值排一行</summary>
    private static string SafeDescription(EventRecord record)
    {
        try
        {
            return record.FormatDescription() ?? string.Join(" ", record.Properties.Select(one => $"{one.Value}"));
        }
        catch (EventLogException)
        {
            return string.Join(" ", record.Properties.Select(one => $"{one.Value}"));
        }
    }

    private sealed class Watching(List<EventLogWatcher> watchers) : IDisposable
    {
        public void Dispose() =>
            watchers.ForEach(one =>
            {
                one.Enabled = false;
                one.Dispose();
            });
    }

    #endregion

    #region ETW

    /// <summary>Windows 當下送出的每一件事（ETW 即時工作階段）：Kernel-Process、Kernel-File、Kernel-Registry、Kernel-Network；要系統管理員權限</summary>
    /// <remarks>
    /// 一件事一行：來源是提供者（去掉 Microsoft-Windows-）與工作、動作的名稱，內容是 Windows 為那一種事寫好的訊息（把值填進去），沒有訊息就照「名稱=值」排；名稱都照 Windows 的資訊清單。
    /// 網路每一個封包的收、送只加進每一個程序、每一條連線的位元組，不成一行（一秒上千個，會把其他的事淹掉）；登錄檔只留建立、開啟、刪除機碼與寫、刪值。
    /// 收事件的是 ProcessTrace 那一條執行緒，line 在那條執行緒上叫。
    /// </remarks>
    public sealed class Trace : IDisposable
    {
        /// <summary>訊息裡的換行與前後空白併成一個空白</summary>
        private static readonly Regex Lines = new(@"\s*\r?\n\s*", RegexOptions.Compiled);

        private const string Session = "HelixStudio-ProcessMonitor";

        private readonly Action<TraceFact> line;

        /// <summary>拆不開的那一件交出去：例外與是哪一種事（提供者、事件編號、版本）</summary>
        private readonly Action<Exception, string> broken;

        /// <summary>已經交出去過的那幾種：同一種只交第一次（一秒上千件，每一件都交會把日誌淹掉）；只有 ProcessTrace 那一條執行緒碰</summary>
        private readonly HashSet<(Guid Provider, ushort Id, byte Version)> reported = [];

        /// <summary>ETW 叫回來的那一支；留著參考，不然被回收</summary>
        private readonly EventRecordCallback callback;

        /// <summary>EVENT_TRACE_PROPERTIES 加上工作階段名稱；釘住不動，停掉工作階段時還要用</summary>
        private readonly byte[] properties = GC.AllocateArray<byte>(Marshal.SizeOf<TraceProperties>() + 1024, pinned: true);

        private readonly ulong session;

        private readonly ulong trace;

        private readonly object gate = new();

        /// <summary>每一種事的名稱、訊息、值的排法：同一種只問 Windows 一次</summary>
        private readonly Dictionary<(Guid Provider, ushort Id, byte Version), EventShape?> shapes = [];

        private Dictionary<int, (long Down, long Up)> byPid = [];

        private Dictionary<(int Pid, string Remote), (long Down, long Up)> byLink = [];

        /// <summary>開不起來的原因；開起來了是空字串</summary>
        public string Fault { get; } = string.Empty;

        /// <summary>開即時工作階段、打開四個提供者、在自己的執行緒開始收</summary>
        /// <param name="line">收到一件事</param>
        /// <param name="broken">一種事第一次拆不開：例外與是哪一種事</param>
        public Trace(Action<TraceFact> line, Action<Exception, string> broken)
        {
            this.line = line;
            this.broken = broken;
            callback = Guarded;

            // EVENT_TRACE_PROPERTIES：即時模式、每秒交一次、64 KB 的緩衝 64～256 個（一秒上千件也不掉）
            var head = Marshal.SizeOf<TraceProperties>();
            var at = Marshal.UnsafeAddrOfPinnedArrayElement(properties, 0);
            var setting = new TraceProperties
            {
                Wnode = new WnodeHeader { BufferSize = (uint)properties.Length, Flags = 0x20000, ClientContext = 1 },
                BufferSize = 64,
                MinimumBuffers = 64,
                MaximumBuffers = 256,
                LogFileMode = 0x100,
                FlushTimer = 1,
                LoggerNameOffset = (uint)head,
            };

            // 上一次沒關乾淨（HelixStudio 被強制結束）的同名工作階段先停掉，再用同一份設定開
            Marshal.StructureToPtr(setting, at, false);
            ControlTraceW(0, Session, at, 1);
            Marshal.StructureToPtr(setting, at, true);
            var started = StartTraceW(out session, Session, at);

            // Kernel-Process：程序、映像（0x50）；Kernel-File：建立、建新檔、刪除、改名（0x1C80）；Kernel-Registry：全部，收到時再挑；Kernel-Network：IPv4、IPv6（0x30）
            var providers = new (Guid Id, ulong Keywords)[]
            {
                (new Guid("22FB2CD6-0E7B-422B-A0C7-2FAD1FD0E716"), 0x50),
                (new Guid("EDD08927-9CC4-4E65-B970-C2560FB5C289"), 0x1C80),
                (new Guid("70EB4F03-C1DE-4F73-A051-33D13D5413BD"), ulong.MaxValue),
                (new Guid("7DD42A49-5329-4832-8DFD-43D979153A88"), 0x30),
            };
            var enabled = started != 0 ? 0 : providers.Select(one =>
            {
                var id = one.Id;
                return EnableTraceEx2(session, ref id, 1, 4, one.Keywords, 0, 0, IntPtr.Zero);
            }).FirstOrDefault(code => code != 0);

            // 開來接事件（EVENT_RECORD、即時）
            var logfile = new EventTraceLogfile
            {
                LoggerName = Session,
                ProcessTraceMode = 0x100 | 0x10000000,
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback),
            };
            var opened = started == 0 && enabled == 0 ? OpenTraceW(ref logfile) : 0;
            var openFault = opened is ulong.MaxValue or 0xFFFFFFFF ? Marshal.GetLastWin32Error() : 0;
            trace = opened is ulong.MaxValue or 0xFFFFFFFF ? 0 : opened;
            Fault = started != 0 ? new Win32Exception(started).Message
                : enabled != 0 ? new Win32Exception(enabled).Message
                : openFault != 0 ? new Win32Exception(openFault).Message
                : string.Empty;

            // ProcessTrace 會一直卡著收事件，放在自己的執行緒；關工作階段時它就回來
            var handle = trace;
            if (Fault.Length == 0)
            {
                new Thread(() => ProcessTrace([handle], 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = Session }.Start();
            }
        }

        /// <summary>拿走這一段時間每一個程序、每一條連線收到與送出的位元組（拿走就歸零）</summary>
        public (Dictionary<int, (long Down, long Up)> ByPid, Dictionary<(int Pid, string Remote), (long Down, long Up)> ByLink) Take()
        {
            lock (gate)
            {
                var taken = (byPid, byLink);
                byPid = [];
                byLink = [];
                return taken;
            }
        }

        /// <summary>停掉工作階段（ProcessTrace 那一條執行緒跟著回來）</summary>
        public void Dispose()
        {
            _ = session != 0 && ControlTraceW(session, null, Marshal.UnsafeAddrOfPinnedArrayElement(properties, 0), 1) == 0;
            _ = trace != 0 && CloseTrace(trace) == 0;
        }

        /// <summary>ETW 從 Windows 那一邊叫回來：例外不能跑回 Windows（整個平台會掉），拆不開的那一件不成一行；同一種第一次拆不開時把例外交出去記進日誌</summary>
        private void Guarded(IntPtr record)
        {
            try
            {
                Received(record);
            }
            catch (Exception fault) when (fault is ArgumentException or OverflowException or FormatException or IndexOutOfRangeException or AccessViolationException)
            {
                // 這一件拆不開：照 EVENT_RECORD 的 ProviderId（24）、EventDescriptor.Id（40）、Version（42）認是哪一種，第一次就交出去
                var kind = (Marshal.PtrToStructure<Guid>(record + 24), (ushort)Marshal.ReadInt16(record, 40), Marshal.ReadByte(record, 42));
                if (reported.Add(kind))
                {
                    broken(fault, $"提供者 {kind.Item1} 事件 {kind.Item2} 版本 {kind.Item3}");
                }
            }
        }

        /// <summary>收到一件事：網路收送加進位元組；其他的照它那一種的排法拆成一行</summary>
        private void Received(IntPtr record)
        {
            // EVENT_RECORD：EventHeader 的 Flags 在 4、ProcessId 在 12、TimeStamp 在 16、ProviderId 在 24、EventDescriptor.Id 在 40、Version 在 42；UserDataLength 在 86；UserData 在 88 之後對齊指標
            var provider = Marshal.PtrToStructure<Guid>(record + 24);
            var id = (ushort)Marshal.ReadInt16(record, 40);
            var length = (ushort)Marshal.ReadInt16(record, 86);
            var data = Marshal.ReadIntPtr(record, 88 + IntPtr.Size);
            var network = provider == NetworkProvider;

            // 網路：10、26 TCP 送出；11、27 TCP 收到；42、58 UDP 送出；43、59 UDP 收到（前者 IPv4、後者 IPv6）：PID、大小、位址、埠
            var v4 = network && id is 10 or 11 or 42 or 43;
            var v6 = network && id is 26 or 27 or 58 or 59;
            if (v4 || v6)
            {
                if (data != IntPtr.Zero && length >= (v4 ? 20 : 44))
                {
                    var pid = Marshal.ReadInt32(data);
                    var size = (uint)Marshal.ReadInt32(data, 4);
                    var send = id is 10 or 26 or 42 or 58;
                    var address = new byte[v4 ? 4 : 16];
                    Marshal.Copy(data + 8, address, 0, address.Length);
                    var portAt = v4 ? 16 : 40;
                    var port = (Marshal.ReadByte(data, portAt) << 8) | Marshal.ReadByte(data, portAt + 1);
                    var remote = v4 ? $"{new IPAddress(address)}:{port}" : $"[{new IPAddress(address)}]:{port}";
                    lock (gate)
                    {
                        var one = byPid.GetValueOrDefault(pid);
                        byPid[pid] = send ? (one.Down, one.Up + size) : (one.Down + size, one.Up);
                        var link = byLink.GetValueOrDefault((pid, remote));
                        byLink[(pid, remote)] = send ? (link.Down, link.Up + size) : (link.Down + size, link.Up);
                    }
                }

                return;
            }

            // 登錄檔只留 1 建立機碼、2 開啟機碼、3 刪除機碼、5 寫值、6 刪值
            if (provider == RegistryProvider && id is not (1 or 2 or 3 or 5 or 6))
            {
                return;
            }

            // 這一種事的名稱、訊息與值的排法；Windows 說不出來的（沒有資訊清單）不成一行
            var version = Marshal.ReadByte(record, 42);
            var shape = shapes.TryGetValue((provider, id, version), out var known) ? known : shapes[(provider, id, version)] = Shape(record);
            if (shape is null)
            {
                return;
            }

            // 一個一個值照它的型別讀出來：指標的大小照事件的旗標（0x20 是 32 位元、0x40 是 64 位元）
            var pointer = (Marshal.ReadInt16(record, 4) & 0x20) != 0 ? 4 : (Marshal.ReadInt16(record, 4) & 0x40) != 0 ? 8 : IntPtr.Size;
            var values = new List<string>();
            var offset = 0;
            foreach (var field in shape.Fields)
            {
                var count = field.CountIndex >= 0 && field.CountIndex < values.Count && int.TryParse(values[field.CountIndex], out var n) ? n : field.Count;
                var size = field.LengthIndex >= 0 && field.LengthIndex < values.Count && int.TryParse(values[field.LengthIndex], out var l) ? l : field.Length;
                if (field.Struct || count != 1 || offset > length)
                {
                    break;
                }

                var (text, used) = Value(data + offset, length - offset, field.InType, field.OutType, size, pointer);
                if (used < 0)
                {
                    break;
                }

                values.Add(text);
                offset += used;
            }

            // 內容：訊息把 %1、%2… 換成值（大的先換，%1 才不會吃到 %10）；沒有訊息照「名稱=值」排，指標不列。
            // 要用到時才組（攤到畫面上、搜尋、複製）：一秒上千件，每一件都當場組字很吃 CPU；值已經讀出來留著，整份紀錄不少一筆
            string Content() => Lines.Replace(shape.Message.Length > 0
                ? Enumerable.Range(1, values.Count).Reverse().Aggregate(shape.Message, (text, n) => text.Replace($"%{n}", values[n - 1]))
                : string.Join("  ", shape.Fields.Take(values.Count).Select((one, i) => (one, i)).Where(one => one.one.InType != 16).Select(one => $"{one.one.Name}={values[one.i]}")), " ").Trim();

            // 是哪一個程序的事：值裡有 ProcessID、PID 的照它（程序開始、結束、載入映像、網路），其他照送出這件事的程序
            var named = shape.Fields.Take(values.Count).Select((one, i) => (one.Name, Value: values[i])).FirstOrDefault(one => one.Name is "ProcessID" or "ProcessId" or "PID");
            var pidOf = int.TryParse(named.Value, out var owner) ? owner : Marshal.ReadInt32(record, 12);

            line(new TraceFact
            {
                Time = DateTime.FromFileTime(Marshal.ReadInt64(record, 16)),
                Pid = pidOf,
                Source = shape.Source,
                Make = Content,
                Started = provider == ProcessProvider && id == 1,
                Ended = provider == ProcessProvider && id == 2,
            });
        }

        /// <summary>問 Windows 這一種事的名稱、訊息、每一個值的名稱與型別（TdhGetEventInformation 的 TRACE_EVENT_INFO）</summary>
        private static EventShape? Shape(IntPtr record)
        {
            var size = 0u;
            TdhGetEventInformation(record, 0, IntPtr.Zero, IntPtr.Zero, ref size);
            var buffer = GC.AllocateArray<byte>((int)Math.Max(size, 1), pinned: true);
            var at = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
            if (size == 0 || TdhGetEventInformation(record, 0, IntPtr.Zero, at, ref size) != 0)
            {
                return null;
            }

            // ProviderNameOffset 52、TaskNameOffset 68、OpcodeNameOffset 72、EventMessageOffset 76、TopLevelPropertyCount 104、EVENT_PROPERTY_INFO 從 112 起，一個 24
            string Text(int offset) => Marshal.ReadInt32(at, offset) is var where and > 0 ? (Marshal.PtrToStringUni(at + where) ?? string.Empty).Trim() : string.Empty;
            var provider = Text(52).Replace("Microsoft-Windows-", string.Empty);
            var task = Text(68);
            var opcode = Text(72).TrimEnd('.');
            var fields = Enumerable.Range(0, Marshal.ReadInt32(at, 104)).Select(i =>
            {
                var info = at + 112 + (i * 24);
                var flags = Marshal.ReadInt32(info);
                return new EventField
                {
                    Name = Marshal.PtrToStringUni(at + Marshal.ReadInt32(info, 4)) ?? string.Empty,
                    Struct = (flags & 0x1) != 0,
                    InType = (ushort)Marshal.ReadInt16(info, 8),
                    OutType = (ushort)Marshal.ReadInt16(info, 10),
                    Count = (flags & 0x4) != 0 ? 1 : (ushort)Marshal.ReadInt16(info, 16),
                    CountIndex = (flags & 0x4) != 0 ? (ushort)Marshal.ReadInt16(info, 16) : -1,
                    Length = (flags & 0x2) != 0 ? 0 : (ushort)Marshal.ReadInt16(info, 18),
                    LengthIndex = (flags & 0x2) != 0 ? (ushort)Marshal.ReadInt16(info, 18) : -1,
                };
            }).ToList();

            var message = Text(76);

            // 每一個名稱都讀完之前，陣列不能被收掉（見 Gpu.Read）
            GC.KeepAlive(buffer);
            return new EventShape
            {
                Source = string.Join(" ", new[] { provider, task, opcode is "Info" or "win:Info" ? string.Empty : opcode }.Where(one => one.Length > 0)),
                Message = message,
                Fields = fields,
            };
        }

        /// <summary>照 TDH 的輸入型別讀一個值成字，回傳讀掉幾個位元組（看不懂是 -1）</summary>
        private static (string Text, int Used) Value(IntPtr at, int left, int inType, int outType, int length, int pointer)
        {
            switch (inType)
            {
                // 1 UNICODESTRING、2 ANSISTRING：有長度照長度，沒有就到 \0 為止
                case 1:
                    var chars = length > 0 ? length : Enumerable.Range(0, Math.Max(0, left / 2)).TakeWhile(i => Marshal.ReadInt16(at, i * 2) != 0).Count();
                    return (Marshal.PtrToStringUni(at, chars) ?? string.Empty, (chars * 2) + (length > 0 ? 0 : 2));
                case 2:
                    var bytes = length > 0 ? length : Enumerable.Range(0, Math.Max(0, left)).TakeWhile(i => Marshal.ReadByte(at, i) != 0).Count();
                    return (Marshal.PtrToStringAnsi(at, bytes) ?? string.Empty, bytes + (length > 0 ? 0 : 1));

                // 3 INT8、4 UINT8、5 INT16、6 UINT16（22 PORT 是網路位元組順序）、7 INT32、8 UINT32（23 IPV4）、13 BOOLEAN、20 HEXINT32
                case 3 when left >= 1: return ($"{(sbyte)Marshal.ReadByte(at)}", 1);
                case 4 when left >= 1: return ($"{Marshal.ReadByte(at)}", 1);
                case 5 when left >= 2: return ($"{Marshal.ReadInt16(at)}", 2);
                case 6 when left >= 2: return (outType == 22 ? $"{(Marshal.ReadByte(at) << 8) | Marshal.ReadByte(at, 1)}" : $"{(ushort)Marshal.ReadInt16(at)}", 2);
                case 7 when left >= 4: return ($"{Marshal.ReadInt32(at)}", 4);
                case 8 when left >= 4: return (outType == 23 ? $"{new IPAddress((uint)Marshal.ReadInt32(at))}" : outType is 18 or 29 or 30 or 31 or 32 ? $"0x{(uint)Marshal.ReadInt32(at):x8}" : $"{(uint)Marshal.ReadInt32(at)}", 4);
                case 13 when left >= 4: return (Marshal.ReadInt32(at) != 0 ? "true" : "false", 4);
                case 20 when left >= 4: return ($"0x{(uint)Marshal.ReadInt32(at):x8}", 4);

                // 9 INT64、10 UINT64、21 HEXINT64、17 FILETIME
                case 9 when left >= 8: return ($"{Marshal.ReadInt64(at)}", 8);
                case 10 when left >= 8: return ($"{(ulong)Marshal.ReadInt64(at)}", 8);
                case 21 when left >= 8: return ($"0x{(ulong)Marshal.ReadInt64(at):x16}", 8);
                case 17 when left >= 8: return (Marshal.ReadInt64(at) is var time and > 0 and < 2650467743999999999 ? DateTime.FromFileTime(time).ToString("yyyy-MM-dd HH:mm:ss.fff") : "0", 8);

                // 11 FLOAT、12 DOUBLE、15 GUID、16 POINTER、18 SYSTEMTIME
                case 11 when left >= 4: return ($"{BitConverter.Int32BitsToSingle(Marshal.ReadInt32(at))}", 4);
                case 12 when left >= 8: return ($"{BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at))}", 8);
                case 15 when left >= 16: return ($"{new Guid(Enumerable.Range(0, 16).Select(i => Marshal.ReadByte(at, i)).ToArray()):B}", 16);
                case 16 when left >= pointer: return (pointer == 8 ? $"0x{(ulong)Marshal.ReadInt64(at):x}" : $"0x{(uint)Marshal.ReadInt32(at):x}", pointer);
                case 18 when left >= 16:
                    var parts = Enumerable.Range(0, 8).Select(i => (int)(ushort)Marshal.ReadInt16(at, i * 2)).ToArray();
                    return ($"{parts[0]:D4}-{parts[1]:D2}-{parts[3]:D2} {parts[4]:D2}:{parts[5]:D2}:{parts[6]:D2}", 16);

                // 14 BINARY（24 IPV6）：照長度
                case 14 when length > 0 && left >= length:
                    var raw = Enumerable.Range(0, length).Select(i => Marshal.ReadByte(at, i)).ToArray();
                    return (outType == 24 && length == 16 ? $"{new IPAddress(raw)}" : Convert.ToHexString(raw), length);

                // 19 SID：8 個位元組的頭，加上每一個子授權 4 個位元組
                case 19 when left >= 8:
                    var sidLength = 8 + (Marshal.ReadByte(at, 1) * 4);
                    return (left >= sidLength ? new SecurityIdentifier(at).Value : string.Empty, sidLength);

                default:
                    return (string.Empty, -1);
            }
        }

        private static readonly Guid ProcessProvider = new("22FB2CD6-0E7B-422B-A0C7-2FAD1FD0E716");

        private static readonly Guid RegistryProvider = new("70EB4F03-C1DE-4F73-A051-33D13D5413BD");

        private static readonly Guid NetworkProvider = new("7DD42A49-5329-4832-8DFD-43D979153A88");

        /// <summary>一種事：來源的字、訊息、每一個值</summary>
        private sealed class EventShape
        {
            public string Source { get; set; } = string.Empty;

            public string Message { get; set; } = string.Empty;

            public List<EventField> Fields { get; set; } = [];
        }

        /// <summary>一個值：名稱、型別、幾個、多長（照前面哪一個值的是那一個的位置）</summary>
        private sealed class EventField
        {
            public string Name { get; set; } = string.Empty;

            public bool Struct { get; set; }

            public int InType { get; set; }

            public int OutType { get; set; }

            public int Count { get; set; }

            public int CountIndex { get; set; }

            public int Length { get; set; }

            public int LengthIndex { get; set; }
        }
    }

    #endregion

    #region 型別

    /// <summary>一個程序這一刻的值</summary>
    public class ProcessFact
    {
        public int Pid { get; set; }

        /// <summary>打得開這個程序、讀得到它的 CPU 時間與記憶體（沒有系統管理員權限時，系統的程序打不開）</summary>
        public bool Readable { get; set; }

        /// <summary>程序名稱（沒有路徑時用它認）</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>完整路徑；讀不到是空字串</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>累計的 CPU 時間（100ns）</summary>
        public long CpuTime { get; set; }

        /// <summary>累計的讀寫位元組</summary>
        public ulong IoBytes { get; set; }

        /// <summary>累計的寫入位元組</summary>
        public ulong WriteBytes { get; set; }

        /// <summary>私人位元組</summary>
        public long PrivateBytes { get; set; }

        /// <summary>Windows 的優先順序類別值</summary>
        public int Priority { get; set; }

        /// <summary>登入工作階段；0 是系統的服務</summary>
        public int Session { get; set; }

        /// <summary>系統關鍵程序（結束了 Windows 會當機）</summary>
        public bool Critical { get; set; }

        public int Threads { get; set; }

        public int Handles { get; set; }

        /// <summary>開始的時刻</summary>
        public DateTime? Start { get; set; }
    }

    /// <summary>一個檔案自己寫的說明與版本</summary>
    public class FileFact
    {
        public string Description { get; set; } = string.Empty;

        public string Version { get; set; } = string.Empty;
    }

    /// <summary>一個檔案的數位簽章</summary>
    public class SignerFact
    {
        /// <summary>驗過了</summary>
        public bool Signed { get; set; }

        /// <summary>簽章者</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>有簽章但驗不過：Windows 說的原因；沒有簽章、驗過了是空字串</summary>
        public string Fault { get; set; } = string.Empty;
    }

    /// <summary>一條 TCP 連線、一個聽著的埠或一個 UDP</summary>
    public class SocketFact
    {
        public int Pid { get; set; }

        /// <summary>TCP 或 UDP</summary>
        public string Protocol { get; set; } = string.Empty;

        public string Local { get; set; } = string.Empty;

        /// <summary>遠端位址；聽著的、UDP 是空字串</summary>
        public string Remote { get; set; } = string.Empty;

        /// <summary>聽著（TCP LISTEN 或 UDP）</summary>
        public bool Listening { get; set; }
    }

    /// <summary>一個開機自動執行</summary>
    public class StartupFact
    {
        /// <summary>它執行的程式路徑</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>run、folder、task</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>在那裡的哪一項：登錄檔的機碼與值名稱、啟動資料夾的檔、排程工作的路徑</summary>
        public string Location { get; set; } = string.Empty;

        /// <summary>寫在畫面上的位置：登錄檔的完整機碼、啟動資料夾、排程工作的路徑</summary>
        public string Where { get; set; } = string.Empty;

        /// <summary>停用了（工作管理員停用的、排程工作沒啟用）</summary>
        public bool Disabled { get; set; }

        /// <summary>要系統管理員權限才改得了：HKEY_LOCAL_MACHINE、給所有使用者的啟動資料夾、不是以這個使用者執行的排程工作</summary>
        public bool Admin { get; set; }
    }

    /// <summary>事件檢視器裡的一筆</summary>
    public class LogFact
    {
        public DateTime Time { get; set; }

        /// <summary>提供者與事件編號，例：Application Error 1000</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>Windows 寫好的原文</summary>
        public string Content { get; set; } = string.Empty;

        /// <summary>是哪一個軟體的：Windows 記的檔名；整台的事（Display）是空字串</summary>
        public string Exe { get; set; } = string.Empty;
    }

    /// <summary>Windows 當下送出的一件事</summary>
    public class TraceFact
    {
        public DateTime Time { get; set; }

        /// <summary>是哪一個程序的事</summary>
        public int Pid { get; set; }

        /// <summary>提供者、工作、動作，例：Kernel-Process ProcessStart</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>Windows 的訊息填上值：要用到時才組</summary>
        public Func<string> Make { get; set; } = () => string.Empty;

        /// <summary>是程序開始（Pid 是剛開始的那一個）</summary>
        public bool Started { get; set; }

        /// <summary>是程序結束（Pid 是剛結束的那一個）</summary>
        public bool Ended { get; set; }
    }

    #endregion

    #region 宣告

    private const uint QueryInformation = 0x0400;
    private const uint VmRead = 0x0010;
    private const uint QueryLimited = 0x1000;
    private const uint TerminateRight = 0x0001;
    private const uint SetInformation = 0x0200;
    private const uint SetQuota = 0x0100;
    private const uint Synchronize = 0x00100000;

    [DllImport("kernel32", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr processMask, out UIntPtr systemMask);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr mask);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr security, string name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, int[] info, uint length);

    [DllImport("userenv", SetLastError = true)]
    private static extern bool RefreshPolicyEx(bool machine, uint options);

    [DllImport("ntdll")]
    private static extern int NtQueryInformationProcess(IntPtr handle, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out long create, out long exit, out long kernel, out long user);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

    [DllImport("kernel32", SetLastError = true, EntryPoint = "K32GetProcessMemoryInfo")]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out MemoryCounters counters, uint size);

    [DllImport("kernel32", SetLastError = true, EntryPoint = "K32EmptyWorkingSet")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priority);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool IsProcessCritical(IntPtr process, out bool critical);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(int pid, out uint session);

    [DllImport("kernel32", SetLastError = true, EntryPoint = "K32EnumProcessModulesEx")]
    private static extern bool EnumProcessModulesEx(IntPtr process, [Out] IntPtr[] modules, uint size, out uint needed, uint filter);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "K32GetModuleFileNameExW")]
    private static extern uint GetModuleFileNameExW(IntPtr process, IntPtr module, StringBuilder name, uint size);

    [DllImport("shell32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public uint Size;
        public uint Mask;
        public IntPtr Window;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public IntPtr Instance;
        public IntPtr IdList;
        public string? Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr IconOrMonitor;
        public IntPtr Process;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    private delegate bool WindowVisit(IntPtr window, IntPtr data);

    [DllImport("user32")]
    private static extern bool EnumWindows(WindowVisit visit, IntPtr data);

    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

    [DllImport("user32")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32")]
    private static extern bool IsHungAppWindow(IntPtr window);

    [DllImport("user32")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("shell32")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder name, int size);

    [DllImport("user32")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("iphlpapi", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int cls, uint reserved);

    [DllImport("iphlpapi", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int cls, uint reserved);

    [DllImport("wintrust", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, IntPtr data);

    [DllImport("wintrust")]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

    [DllImport("wintrust")]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer, bool counter, uint counterIndex);

    [DllImport("wintrust", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem, string algorithm, IntPtr policy, uint flags);

    [DllImport("wintrust", SetLastError = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref uint size, byte[]? hash, uint flags);

    [DllImport("wintrust", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, uint size, uint flags, IntPtr previous);

    [DllImport("wintrust", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr catalog, IntPtr info, uint flags);

    [DllImport("wintrust")]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, uint flags);

    [DllImport("wintrust")]
    private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("pdh", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh")]
    private static extern int PdhCloseQuery(IntPtr query);

    [DllImport("pdh", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void EventRecordCallback(IntPtr record);

    [DllImport("advapi32", CharSet = CharSet.Unicode)]
    private static extern int StartTraceW(out ulong session, string name, IntPtr properties);

    [DllImport("advapi32", CharSet = CharSet.Unicode)]
    private static extern int ControlTraceW(ulong session, string? name, IntPtr properties, uint code);

    [DllImport("advapi32")]
    private static extern int EnableTraceEx2(ulong session, ref Guid provider, uint code, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);

    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ulong OpenTraceW(ref EventTraceLogfile logfile);

    [DllImport("advapi32")]
    private static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);

    [DllImport("advapi32")]
    private static extern int CloseTrace(ulong trace);

    [DllImport("tdh")]
    private static extern int TdhGetEventInformation(IntPtr record, uint contextCount, IntPtr context, IntPtr info, ref uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceHeader
    {
        public ushort Size;
        public byte HeaderType, MarkerFlags;
        public uint Version, ThreadId, ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public uint KernelTime, UserTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTrace
    {
        public EventTraceHeader Header;
        public uint InstanceId, ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength, ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TimeZoneInformation
    {
        public int Bias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string StandardName;
        public SystemTime StandardDate;
        public int StandardBias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DaylightName;
        public SystemTime DaylightDate;
        public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeader
    {
        public uint BufferSize, Version, ProviderVersion, NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName, LogFileName;
        public TimeZoneInformation TimeZone;
        public long BootTime, PerfFreq, StartTime;
        public uint ReservedFlags, BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EventTraceLogfile
    {
        public string? LogFileName;
        public string LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EventTrace CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [ComImport, Guid("2FABA4C7-4DA9-4013-9697-20CC3FD40F85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface ITaskService
    {
        [PreserveSig] int GetFolder([MarshalAs(UnmanagedType.BStr)] string path, out ITaskFolder folder);
        [PreserveSig] int GetRunningTasks();
        [PreserveSig] int NewTask();
        [PreserveSig] int Connect([MarshalAs(UnmanagedType.Struct)] object? server, [MarshalAs(UnmanagedType.Struct)] object? user, [MarshalAs(UnmanagedType.Struct)] object? domain, [MarshalAs(UnmanagedType.Struct)] object? password);
    }

    [ComImport, Guid("8CFAC062-A080-4C15-9A88-AA7C2AF80DFC"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface ITaskFolder
    {
        [PreserveSig] int GetName();
        [PreserveSig] int GetPath();
        [PreserveSig] int GetFolder();
        [PreserveSig] int GetFolders(int flags, out ITaskFolderCollection folders);
        [PreserveSig] int CreateFolder();
        [PreserveSig] int DeleteFolder();
        [PreserveSig] int GetTask([MarshalAs(UnmanagedType.BStr)] string path, out IRegisteredTask task);
        [PreserveSig] int GetTasks(int flags, out IRegisteredTaskCollection tasks);
    }

    [ComImport, Guid("79184A66-8664-423F-97F1-637356A5D812"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface ITaskFolderCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetItem([MarshalAs(UnmanagedType.Struct)] object index, out ITaskFolder folder);
    }

    [ComImport, Guid("86627EB4-42A7-41E4-A4D9-AC33A72F2D52"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IRegisteredTaskCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetItem([MarshalAs(UnmanagedType.Struct)] object index, out IRegisteredTask task);
    }

    [ComImport, Guid("9C86F320-DEE3-4DD1-B972-A303F26B061E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IRegisteredTask
    {
        [PreserveSig] int GetName();
        [PreserveSig] int GetPath([MarshalAs(UnmanagedType.BStr)] out string path);
        [PreserveSig] int GetState();
        [PreserveSig] int GetEnabled();
        [PreserveSig] int PutEnabled(short enabled);
        [PreserveSig] int Run([MarshalAs(UnmanagedType.Struct)] object? parameters, [MarshalAs(UnmanagedType.Interface)] out object? running);
        [PreserveSig] int RunEx();
        [PreserveSig] int GetInstances();
        [PreserveSig] int GetLastRunTime();
        [PreserveSig] int GetLastTaskResult();
        [PreserveSig] int GetNumberOfMissedRuns();
        [PreserveSig] int GetNextRunTime();
        [PreserveSig] int GetDefinition();
        [PreserveSig] int GetXml([MarshalAs(UnmanagedType.BStr)] out string xml);
    }

    [ComImport, Guid("98325047-C671-4174-8D81-DEFCD3F03186"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetFwPolicy2
    {
        [PreserveSig] int GetCurrentProfileTypes();
        [PreserveSig] int GetFirewallEnabled();
        [PreserveSig] int PutFirewallEnabled();
        [PreserveSig] int GetExcludedInterfaces();
        [PreserveSig] int PutExcludedInterfaces();
        [PreserveSig] int GetBlockAllInboundTraffic();
        [PreserveSig] int PutBlockAllInboundTraffic();
        [PreserveSig] int GetNotificationsDisabled();
        [PreserveSig] int PutNotificationsDisabled();
        [PreserveSig] int GetUnicastResponsesToMulticastBroadcastDisabled();
        [PreserveSig] int PutUnicastResponsesToMulticastBroadcastDisabled();
        [PreserveSig] int GetRules(out INetFwRules rules);
    }

    [ComImport, Guid("9C4C6277-5027-441E-AFAE-CA1F542DA009"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetFwRules
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Add(INetFwRule rule);
        [PreserveSig] int Remove([MarshalAs(UnmanagedType.BStr)] string name);
        [PreserveSig] int Item([MarshalAs(UnmanagedType.BStr)] string name, out INetFwRule rule);
    }

    [ComImport, Guid("AF230D27-BABA-4E42-ACED-F524F22CFCE2"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetFwRule
    {
        [PreserveSig] int GetName();
        [PreserveSig] int PutName([MarshalAs(UnmanagedType.BStr)] string name);
        [PreserveSig] int GetDescription();
        [PreserveSig] int PutDescription();
        [PreserveSig] int GetApplicationName();
        [PreserveSig] int PutApplicationName([MarshalAs(UnmanagedType.BStr)] string path);
        [PreserveSig] int GetServiceName();
        [PreserveSig] int PutServiceName();
        [PreserveSig] int GetProtocol();
        [PreserveSig] int PutProtocol();
        [PreserveSig] int GetLocalPorts();
        [PreserveSig] int PutLocalPorts();
        [PreserveSig] int GetRemotePorts();
        [PreserveSig] int PutRemotePorts();
        [PreserveSig] int GetLocalAddresses();
        [PreserveSig] int PutLocalAddresses();
        [PreserveSig] int GetRemoteAddresses();
        [PreserveSig] int PutRemoteAddresses();
        [PreserveSig] int GetIcmpTypesAndCodes();
        [PreserveSig] int PutIcmpTypesAndCodes();
        [PreserveSig] int GetDirection();
        [PreserveSig] int PutDirection(int direction);
        [PreserveSig] int GetInterfaces();
        [PreserveSig] int PutInterfaces();
        [PreserveSig] int GetInterfaceTypes();
        [PreserveSig] int PutInterfaceTypes();
        [PreserveSig] int GetEnabled();
        [PreserveSig] int PutEnabled(short enabled);
        [PreserveSig] int GetGrouping();
        [PreserveSig] int PutGrouping();
        [PreserveSig] int GetProfiles();
        [PreserveSig] int PutProfiles(int profiles);
        [PreserveSig] int GetEdgeTraversal();
        [PreserveSig] int PutEdgeTraversal();
        [PreserveSig] int GetAction();
        [PreserveSig] int PutAction(int action);
    }

    #endregion
}
