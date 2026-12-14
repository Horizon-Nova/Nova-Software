using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Numerics;
using Models.HelixStudio;
using ProcessMonitor.Core;
using ProcessMonitor.Store;

namespace ProcessMonitor.Logic;

/// <summary>軟體監控的邏輯：使用者的一個動作一支方法，問 Windows、查、算、叫 Windows 做、寫回依序寫在裡面</summary>
/// <remarks>
/// 只做兩件事：專注（把資源讓給一個或好幾個軟體）與黑盒子（出事時回頭看它和系統做了什麼）。
/// 查與寫交給 MonitorStore；Windows 怎麼問、怎麼叫在 Core/Native。現在專注誰、怎麼調的、上次怎麼調的、誰讓給它、誰沒有回應（從幾點起、幾支）、表格的版面、優先順序的字是 vw_monitor 從發生過的事算出來的。
/// 量到的值（CPU、記憶體、網路、誰吃最多）與黑盒子的紀錄只留在這一份 HelixStudio 開著的期間，不寫進資料庫。
/// 不定時量：畫面顯示出來、使用者做一個動作、Windows 通知程序開始或結束、事件檢視器寫進一筆時才量一次（Windows 通知來時叫建構時交進來的 changed，由畫面去量）。
/// 畫面在背景執行緒呼叫，每一支都先拿鎖；黑盒子的紀錄由 ETW 那一條執行緒加進來，另一把鎖。
/// </remarks>
public class MonitorLogic
{
    private readonly object gate = new();

    private readonly MonitorStore store;

    /// <summary>vw_monitor 的每一列：每量一次、寫過就重讀</summary>
    private List<vw_monitor> rows;

    /// <summary>這一份 HelixStudio 有沒有系統管理員權限</summary>
    private readonly bool admin = Native.Admin();

    /// <summary>HelixStudio 自己（一律排除：不讓出、不被調）：軟體監控是載進 HelixStudio.exe 的元件，這一個程序就是 HelixStudio；
    /// 路徑跟清單上每一個軟體一樣問 Windows（同一種寫法才認得出是同一個），問不到才用 .NET 給的</summary>
    private readonly string self = (Native.ImagePath(Environment.ProcessId) is { Length: > 0 } own ? own : Environment.ProcessPath ?? string.Empty).ToLowerInvariant();

    /// <summary>Windows 自己的資料夾（專注時裡面的程式不讓：dwm、explorer、svchost 讓了整個桌面都會卡）</summary>
    private readonly string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;

    /// <summary>Windows 當下送出的事；沒有系統管理員權限開不了，是 null</summary>
    private readonly Native.Trace? trace;

    private readonly Native.Gpu gpu = new();

    private readonly Native.Exits exits;

    /// <summary>其他軟體的 CPU 使用率上限；沒有系統管理員權限是 null</summary>
    private readonly Native.CpuCap? cpuCap;

    /// <summary>CPU 使用率上限現在設成多少（0 是不限制）；跟要的不一樣才改</summary>
    private int capNow = -1;

    /// <summary>事件檢視器新寫進去的一筆就加進來</summary>
    private IDisposable? watching;

    /// <summary>每一個軟體（路徑小寫，沒有路徑的是名稱小寫）：還在跑的是這一秒量到的，停止了的留著停止的那一刻</summary>
    private Dictionary<string, ProgramItem> programs = [];

    /// <summary>上一次量的時刻，與每一個程序累計的 CPU 時間、讀寫、寫入（算速率用）</summary>
    private DateTime measuredAt = DateTime.Now;

    private Dictionary<int, (long Cpu, ulong Io, ulong Write)> before = [];

    /// <summary>每一個還在跑的軟體近 10 分鐘的 CPU %、記憶體位元組、下載與上傳位元組 / 秒，量一次一點</summary>
    private readonly Dictionary<string, (List<double> Cpu, List<double> Mem, List<double> Down, List<double> Up)> trends = [];

    /// <summary>這一秒全部的連線與埠，與每一條連線收送的位元組 / 秒</summary>
    private List<Native.SocketFact> sockets = [];

    private Dictionary<(int Pid, string Remote), (double Down, double Up)> links = [];

    /// <summary>每一個路徑的說明與版本</summary>
    private readonly Dictionary<string, Native.FileFact> files = [];

    /// <summary>每一個路徑的簽章；還沒驗完的不在裡面</summary>
    private readonly ConcurrentDictionary<string, Native.SignerFact> signers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>等著驗簽章的路徑：一個檔要幾十到幾百毫秒，在背景一個一個驗</summary>
    private readonly BlockingCollection<string> unsigned = [];

    /// <summary>每一個程序是哪一個軟體（ETW 那一條執行緒也讀）</summary>
    private readonly ConcurrentDictionary<int, string> pidKeys = new();

    /// <summary>黑盒子：Windows 當下送出的（照時間）、事件檢視器裡的（照時間）；這一把鎖只管這兩份</summary>
    private readonly object lineGate = new();

    private readonly List<BoxLine> traced = [];

    /// <summary>Windows 當下送出的，照軟體分好（每一份照時間）：看一個軟體的黑盒子時不必整份掃過</summary>
    private readonly Dictionary<string, List<BoxLine>> tracedBy = [];

    /// <summary>收進來的第幾筆：搜尋時只接著掃上一次之後進來的</summary>
    private long sequence;

    /// <summary>寫過東西、vw_monitor 要重讀</summary>
    private bool stale;

    private List<BoxLine> logged = [];

    /// <summary>搜尋結果（整台、這一個、這一個不篩）：接著上一次掃到的地方往下掃，不每次從頭；複製照它</summary>
    private readonly Found machineFound = new();

    private readonly Found boxFound = new();

    private readonly Found boxAll = new();

    /// <summary>上一次攤出來的字與它是哪一份：沒有新的就用同一份，不重組</summary>
    private (string Sign, string Text) machineShown = (string.Empty, string.Empty);

    private (string Sign, string Text) boxShown = (string.Empty, string.Empty);

    /// <summary>元件：看著元件分頁或換了一個程序才重讀</summary>
    private (int Pid, List<string> Paths) moduleCache = (0, []);

    /// <summary>每一個程序上一次讀到的完整路徑</summary>
    private Dictionary<int, string> pathOf = [];

    /// <summary>已經結束、還在清單上收尾的程序的結束代碼</summary>
    private Dictionary<int, int?> exited = [];

    /// <summary>每個檔名在事件檢視器裡閃退幾次，與數的時候事件檢視器有幾筆</summary>
    private Dictionary<string, int> crashes = [];

    private int crashesAt = -1;

    /// <summary>複製過的是哪一個黑盒子：整台是 *，一個軟體是它的 Key</summary>
    private string copied = string.Empty;

    /// <summary>元件的版本：同一個檔只讀一次</summary>
    private readonly Dictionary<string, string> versions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>開機自動執行：打開資訊分頁、換一個軟體、停用或啟用之後重掃</summary>
    private List<Native.StartupFact> startups = [];

    private string startupsFor = string.Empty;

    /// <summary>專注中已經調過的程序與調成哪一種（專注的那一個或讓給它的、優先順序、核心、上限、記憶體）：同一種不再調，所以專注中自己改過優先順序的照它自己設的；換了一種（例：它自己變成專注的、多了一個專注）才再調</summary>
    private readonly Dictionary<int, string> touched = [];

    /// <summary>量過一次了：第一次量時，專注中已經調過的軟體現在的每一個程序都當作調過（HelixStudio 重開，不把使用者自己改過的再調回去）</summary>
    private bool measured;

    /// <summary>使用者正在看的程序、Windows 現在不要被打擾：每量一次問一次</summary>
    private int foreground;

    private bool quiet;

    /// <summary>右下角的提醒按過叉叉的：它這一次沒有回應期間不再跳；跳過、閃過的：不再閃工作列</summary>
    private readonly HashSet<string> dismissed = [];

    private HashSet<string> alerted = [];

    /// <summary>沒有點過時右邊看的那一支：第一次攤時挑定，不跟著量到的數字換</summary>
    private string fallback = string.Empty;

    /// <summary>最後做的那件事做不到的原因（系統的原文）與那件事叫什麼；按掉或下一件做到了就清掉</summary>
    private string notice = string.Empty;

    private string noticeAction = string.Empty;

    /// <summary>開始監控：讀 vw_monitor；有系統管理員權限就開 ETW 與 CPU 使用率上限；背景讀事件檢視器並等新的；背景驗簽章</summary>
    /// <param name="store">軟體監控的資料庫</param>
    /// <param name="changed">Windows 通知有事發生了（程序開始、程序結束、事件檢視器寫進一筆）：畫面照它量一次、重讀一次</param>
    public MonitorLogic(MonitorStore store, Action changed)
    {
        // 讀發生過的事
        this.store = store;
        rows = store.QueryItems();

        // 看著的程序一結束，Windows 就通知（不用系統管理員權限）
        exits = new Native.Exits(changed);

        // CPU 使用率上限：HelixStudio 重開時用名字接回同一個
        cpuCap = admin ? new Native.CpuCap() : null;

        // Windows 當下送出的事：一件一行，照送出它的程序認是哪一個軟體（程序剛開始時先問它的路徑）；收太多時丟掉最舊的十分之一
        trace = admin ? new Native.Trace(fact =>
        {
            var key = !fact.Started && pidKeys.TryGetValue(fact.Pid, out var known) ? known : Native.ImagePath(fact.Pid).ToLowerInvariant();
            _ = key.Length > 0 && pidKeys.TryAdd(fact.Pid, key);
            var line = new BoxLine { Time = fact.Time, Key = key, Exe = Path.GetFileName(key), Source = fact.Source, Make = fact.Make };
            lock (lineGate)
            {
                line.Seq = ++sequence;
                traced.Add(line);
                (tracedBy.TryGetValue(key, out var own) ? own : tracedBy[key] = []).Add(line);

                // 收太多：最舊的十分之一拿掉，每個軟體那一份也拿掉同一段
                if (traced.Count > LineLimit)
                {
                    var floor = traced[LineLimit / 10].Seq;
                    traced.RemoveRange(0, LineLimit / 10);
                    foreach (var (name, list) in tracedBy.ToList())
                    {
                        list.RemoveRange(0, Before(list, floor));
                        _ = list.Count == 0 && tracedBy.Remove(name);
                    }
                }
            }

            // 程序開始、結束：專注要照顧新開的程序、停止的要記下來，量一次
            if (fact.Started || fact.Ended)
            {
                changed();
            }
        }) : null;

        // 事件檢視器：過去的讀一次，之後 Windows 寫進去一筆就加一筆
        new Thread(() =>
        {
            var read = Native.Logs().Select(one => new BoxLine { Time = one.Time, Key = string.Empty, Exe = one.Exe, Source = one.Source, Content = one.Content }).ToList();
            lock (lineGate)
            {
                logged = [.. read.Concat(logged).OrderBy(one => one.Time)];
            }

            watching = Native.WatchLogs(one =>
            {
                lock (lineGate)
                {
                    logged.Add(new BoxLine { Time = one.Time, Key = string.Empty, Exe = one.Exe, Source = one.Source, Content = one.Content });
                }

                changed();
            });
        }) { IsBackground = true, Name = "ProcessMonitor.Logs" }.Start();

        // 簽章：在背景一個一個驗，驗完的才出現在清單上
        new Thread(() =>
        {
            foreach (var path in unsigned.GetConsumingEnumerable())
            {
                signers.TryAdd(path, Native.Signer(path));
            }
        }) { IsBackground = true, Name = "ProcessMonitor.Signer" }.Start();
    }

    #region 監控台

    /// <summary>量一次（畫面顯示、做一個動作、Windows 通知程序開始或結束、事件檢視器寫進一筆時）：問 Windows 每一個程序、沒有回應的視窗、GPU、網路、連線；併成軟體、算速率與走勢；
    /// 照 vw_monitor 寫回發生的事：開始沒有回應、恢復、停止；專注的那一個停止了就結束專注；專注中把專注的調高、其他照勾的讓出（排除項目與 HelixStudio 自己不動）；結束了的專注改回去</summary>
    public void Measure()
    {
        lock (gate)
        {
            // 問 Windows
            // 時刻取在讀完每一個程序的 CPU 時間之後：讀程序本身要花時間，時刻先取的話兩次量測挨得很近時，間隔算短、CPU % 會超過 100
            var processes = Native.Processes();
            var now = DateTime.Now;
            var hung = Native.HungPids();
            var gpuNow = gpu.Read();
            var traffic = trace?.Take();
            sockets = Native.Sockets();
            foreground = Native.ForegroundPid();
            quiet = Native.Quiet();

            // 正在結束的程序讀不到路徑：用上一次讀到的（不然它會多出一個只有名字的軟體，兩列都寫已停止）
            processes.Where(one => one.Path.Length == 0 && pathOf.ContainsKey(one.Pid)).ToList().ForEach(one => one.Path = pathOf[one.Pid]);
            pathOf = processes.Where(one => one.Path.Length > 0).GroupBy(one => one.Pid).ToDictionary(group => group.Key, group => group.First().Path);

            // 新的路徑讀說明與版本、排進簽章
            foreach (var path in processes.Select(one => one.Path).Where(one => one.Length > 0 && !files.ContainsKey(one)).Distinct().ToList())
            {
                files[path] = Native.File(path);
                _ = !unsigned.IsAddingCompleted && unsigned.TryAdd(path);
            }

            // 每一個程序是哪一個軟體；結束了的程序讀它的結束代碼
            processes.ForEach(one => pidKeys[one.Pid] = (one.Path.Length > 0 ? one.Path : one.Name).ToLowerInvariant());
            exits.Watch(processes.Select(one => one.Pid));
            // 結束代碼留到它從清單上消失那一次才用：程序結束時常常還在這一次的清單上（正在收尾），下一次才不見
            foreach (var (pid, code) in exits.Collect())
            {
                exited[pid] = code;
            }

            var gone = exited;

            // 同一個路徑的程序併成一個軟體（沒有路徑的照名稱併）：這一秒的 CPU %、讀寫與寫入、網路位元組 / 秒
            var elapsed = Math.Max(0.001, (now - measuredAt).TotalSeconds);
            var cores = Environment.ProcessorCount;
            var live = processes
                .GroupBy(one => (one.Path.Length > 0 ? one.Path : one.Name).ToLowerInvariant())
                .Select(group =>
                {
                    var first = group.OrderBy(one => one.Start ?? DateTime.MaxValue).First();
                    var file = files.GetValueOrDefault(first.Path) ?? new Native.FileFact();
                    var rates = group.Select(one => before.TryGetValue(one.Pid, out var b)
                        ? (Cpu: Math.Max(0, one.CpuTime - b.Cpu) / 1e7 / elapsed / cores * 100, Io: one.IoBytes >= b.Io ? (one.IoBytes - b.Io) / elapsed : 0, Write: one.WriteBytes >= b.Write ? (one.WriteBytes - b.Write) / elapsed : 0)
                        : (Cpu: 0d, Io: 0d, Write: 0d)).ToList();
                    return new ProgramItem
                    {
                        Key = group.Key,
                        Path = first.Path,
                        Ident = first.Path.Length > 0 ? first.Path : first.Name,
                        Name = file.Description.Length > 0 ? file.Description : first.Path.Length > 0 ? Path.GetFileNameWithoutExtension(first.Path) : first.Name,
                        Exe = first.Path.Length > 0 ? Path.GetFileName(first.Path) : first.Name,
                        Version = file.Version,
                        MainPid = first.Pid,
                        Readable = group.Any(one => one.Readable),
                        Priorities = group.ToDictionary(one => one.Pid, one => one.Priority),
                        Cpu = rates.Sum(one => one.Cpu),
                        Mem = group.Sum(one => one.PrivateBytes),
                        Down = traffic is null ? null : group.Sum(one => traffic.Value.ByPid.GetValueOrDefault(one.Pid).Down) / elapsed,
                        Up = traffic is null ? null : group.Sum(one => traffic.Value.ByPid.GetValueOrDefault(one.Pid).Up) / elapsed,
                        Disk = rates.Sum(one => one.Io),
                        Write = rates.Sum(one => one.Write),
                        Gpu = group.Sum(one => gpuNow.GetValueOrDefault(one.Pid)),
                        Threads = group.Sum(one => one.Threads),
                        Handles = group.Sum(one => one.Handles),
                        Start = first.Start,
                        Session = first.Session,
                        Critical = group.Any(one => one.Critical),
                        Hung = group.Any(one => hung.Contains(one.Pid)),
                    };
                })
                .ToDictionary(one => one.Key);

            // 上一秒在、這一秒不在的軟體停止了：結束代碼是它最早那一個程序的；停止過的留在清單，再啟動就換回還在跑的
            var stopped = programs.Values
                .Where(one => !live.ContainsKey(one.Key))
                .Select(one => one.Stopped ? one : new ProgramItem
                {
                    Key = one.Key,
                    Path = one.Path,
                    Ident = one.Ident,
                    Name = one.Name,
                    Exe = one.Exe,
                    Version = one.Version,
                    MainPid = one.MainPid,
                    Start = one.Start,
                    Session = one.Session,
                    Stopped = true,
                    ExitCode = gone.GetValueOrDefault(one.MainPid),
                    StoppedAt = now,
                })
                .ToList();
            programs = live.Values.Concat(stopped).ToDictionary(one => one.Key);
            exited = exited.Where(one => processes.Any(p => p.Pid == one.Key)).ToDictionary(one => one.Key, one => one.Value);
            before = processes.GroupBy(one => one.Pid).ToDictionary(group => group.Key, group => (group.First().CpuTime, group.First().IoBytes, group.First().WriteBytes));
            measuredAt = now;

            // 這一秒每一條連線收送的位元組 / 秒
            links = (traffic?.ByLink ?? []).ToDictionary(one => one.Key, one => (one.Value.Down / elapsed, one.Value.Up / elapsed));

            // 走勢：每一個還在跑的加一點，留近 10 分鐘；停止了的丟掉
            foreach (var p in live.Values)
            {
                var held = trends.TryGetValue(p.Key, out var kept) ? kept : trends[p.Key] = ([], [], [], []);
                foreach (var (list, value) in new[] { (held.Cpu, p.Cpu), (held.Mem, (double)p.Mem), (held.Down, p.Down ?? 0), (held.Up, p.Up ?? 0) })
                {
                    list.Add(value);
                    list.RemoveRange(0, Math.Max(0, list.Count - TrendLength));
                }
            }

            trends.Keys.Except(live.Keys).ToList().ForEach(key => trends.Remove(key));

            // 發生過的事算出來的現在：專注的每一個（可以同時好幾個）與它們的排除項目、還沒改回去的改動、沒有回應的
            // 只在寫過東西之後才重讀：每一次量都問一次資料庫，軟體一多、開開關關時會一直讀
            rows = stale ? store.QueryItems() : rows;
            stale = false;
            var focuses = rows.Where(row => row.type == "focus").ToList();
            var excluded = rows.Where(row => row.type == "exclude" && focuses.Any(focus => focus.id == row.focus_id)).Select(row => $"{row.exe_path}".ToLowerInvariant()).ToHashSet();
            var adjusts = rows.Where(row => row.type == "adjust").ToList();
            var hangs = rows.Where(row => row.type == "hang").ToList();
            var targets = focuses
                .Select(row => (Focus: row, Program: live.GetValueOrDefault($"{row.exe_path}".ToLowerInvariant())))
                .Where(one => one.Program is not null)
                .GroupBy(one => one.Program!.Key)
                .ToDictionary(group => group.Key, group => group.First().Focus);

            // 其他軟體照每一個專注勾的合起來讓出：優先順序取最低的那一階、CPU 使用率上限取最小的；網路有一個是封鎖就封鎖，否則取最小的上傳頻寬上限
            var giving = focuses.Where(row => row.give_cpu == true).ToList();
            int? givePriority = giving.Count == 0 ? null : giving.Select(row => row.give_priority ?? BelowNormal).OrderBy(value => Array.IndexOf(Ranks, value)).Last();
            var cap = giving.Select(row => row.cpu_cap ?? 0).Where(value => value > 0).DefaultIfEmpty(0).Min();
            var giveMem = focuses.Any(row => row.give_mem == true);
            var netting = focuses.Where(row => row.give_net == true).ToList();
            var block = netting.Any(row => row.net_limit is null);
            double? limit = netting.Count == 0 || block ? null : (double)netting.Min(row => row.net_limit!.Value);

            // CPU 使用率上限：跟現在設的不一樣才改（專注全部都沒了就關掉）
            if (cpuCap is not null && cap != capNow)
            {
                cpuCap.Rate(cap);
                capNow = cap;
            }

            // 保留 1 顆核心：專注的那一支用全部核心少最前面那一顆；只有 1 顆核心的電腦不保留，即時照「高」套
            var all = Native.Cores();
            var single = BitOperations.PopCount((ulong)all) <= 1;
            var spare = all & (all - 1);

            // 第一次量：專注中已經調過的軟體現在的程序都當作調過
            foreach (var adjust in adjusts.Where(row => !measured && row.undo != true))
            {
                var key = $"{adjust.exe_path}".ToLowerInvariant();
                live.GetValueOrDefault(key)?.Priorities.Keys.ToList().ForEach(pid => touched[pid] = "held");
            }

            measured = true;

            // 專注全部都沒了：下一次專注從頭調
            if (targets.Count == 0)
            {
                touched.Clear();
            }

            // 這一次要改回去的，與改回去之前是什麼優先順序、用哪幾顆核心
            var restoring = adjusts.Where(row => row.undo == true).ToList();
            var restoredFrom = restoring.GroupBy(row => $"{row.exe_path}".ToLowerInvariant()).ToDictionary(group => group.Key, group => group.Select(row => row.priority_from).FirstOrDefault(one => one is not null));

            // 專注中：專注的每一個照它選的優先順序、保留 1 顆核心；其他在使用者工作階段裡、不是系統關鍵、不是 Windows 自己、不是 HelixStudio 自己、不是排除項目的軟體照勾的讓出；只調還沒調成這一種的程序
            var mine = live.Values
                .Where(p => p.Key != self && (targets.ContainsKey(p.Key) || (targets.Count > 0 && !excluded.Contains(p.Key) && p.Session != 0 && !p.Critical && p.Path.Length > 0 && !p.Path.StartsWith(windows, StringComparison.OrdinalIgnoreCase))))
                .Select(p =>
                {
                    var main = targets.ContainsKey(p.Key);
                    var focus = main ? targets[p.Key] : focuses.First();
                    var priority = main ? (focus.focus_priority == Realtime && single ? High : focus.focus_priority ?? High) : givePriority;
                    long? affinity = main && !single ? spare : null;
                    var capIt = !main && cap > 0 && cpuCap is not null;
                    var trim = !main && giveMem;
                    var role = $"{(main ? "focus" : "give")}:{priority}:{affinity}:{capIt}:{trim}";
                    var fresh = p.Priorities.Keys.Where(pid => touched.GetValueOrDefault(pid) != role && touched.GetValueOrDefault(pid) != "held").ToList();
                    var held = adjusts.Where(row => row.undo != true && $"{row.exe_path}".Equals(p.Ident, StringComparison.OrdinalIgnoreCase) && (!main || row.focus_id == focus.id)).ToList();
                    var affinityFrom = affinity is null ? null : Native.Affinity(p.MainPid);
                    var faults = fresh
                        .Select(pid => priority is int value ? Native.SetPriority(pid, value) : string.Empty)
                        .Concat(fresh.Where(_ => affinity is not null).Select(pid => Native.SetAffinity(pid, affinity!.Value)))
                        .Concat(fresh.Where(_ => capIt).Select(pid => cpuCap!.Add(pid)))
                        .Concat(fresh.Where(_ => trim).Select(Native.Trim))
                        .ToList();
                    fresh.ForEach(pid => touched[pid] = role);

                    // 要封鎖連線、還沒加過：防火牆規則只加一次；要上傳頻寬上限、還沒加過：QoS 原則只加一次（後來的專注才勾網路的，也補上）
                    var blocked = !main && block && !held.Any(row => row.blocked == true) && Native.Firewall(p.Path, true).Length == 0;
                    var throttled = !main && limit is not null && !held.Any(row => row.throttled == true) && Native.Throttle(p.Path, limit).Length == 0;
                    var capped = capIt && !held.Any(row => row.capped == true);
                    return (Program: p, Focus: focus, Priority: priority, Affinity: affinity, AffinityFrom: affinityFrom, Capped: capped, Held: held.FirstOrDefault(), Done: faults.All(one => one.Length == 0), Blocked: blocked, Throttled: throttled,
                        From: restoredFrom.GetValueOrDefault(p.Key) ?? p.Priorities.GetValueOrDefault(p.MainPid));
                })
                .ToList();

            // 這一刻調了優先順序或核心的軟體：改回去時不再改它（例：讓出的變成專注的，已經調成「高」）
            var setNow = mine.Where(one => one.Priority is not null || one.Affinity is not null).Select(one => one.Program.Key).ToHashSet();

            // 寫回去的事
            var utc = now.ToUniversalTime();
            List<monitor> written =
            [
                // 開始沒有回應：Windows 說它沒有回應，而且還沒記著
                .. live.Values
                    .Where(p => p.Hung && !hangs.Any(row => $"{row.exe_path}".Equals(p.Ident, StringComparison.OrdinalIgnoreCase)))
                    .Select(p => new monitor { type = "hang", exe_path = p.Ident, created_at = utc, updated_at = utc }),

                // 記著沒有回應的：它恢復回應了，或已經停止
                .. hangs
                    .Where(row => live.GetValueOrDefault($"{row.exe_path}".ToLowerInvariant()) is not { Hung: true })
                    .Select(row => new monitor { type = live.ContainsKey($"{row.exe_path}".ToLowerInvariant()) ? "recover" : "stop", exe_path = row.exe_path, created_at = utc, updated_at = utc }),

                // 專注的那一個停止了：它那一次專注結束
                .. focuses.Where(row => !targets.Values.Contains(row)).Select(row => new monitor { type = "unfocus", focus_id = row.id, created_at = utc, updated_at = utc }),

                // 第一次調的軟體：記下改之前、改之後的優先順序與核心，放進 CPU 使用率上限沒有，加了防火牆規則、QoS 原則沒有
                .. mine.Where(one => one.Held is null).Select(one => new monitor
                {
                    type = "adjust",
                    exe_path = one.Program.Ident,
                    focus_id = one.Focus.id,
                    priority_from = one.From,
                    priority_to = one.Done ? one.Priority : null,
                    affinity_from = one.Affinity is null ? null : one.AffinityFrom ?? all,
                    affinity_to = one.Done ? one.Affinity : null,
                    capped = one.Capped,
                    blocked = one.Blocked,
                    throttled = one.Throttled,
                    created_at = utc,
                    updated_at = utc,
                }),

                // 調過、後來的專注才勾網路或 CPU 使用率上限的：補記
                .. mine.Where(one => one.Held is not null && (one.Blocked || one.Throttled || one.Capped)).Select(one => new monitor { type = "adjust", exe_path = one.Program.Ident, focus_id = one.Focus.id, capped = one.Capped, blocked = one.Blocked, throttled = one.Throttled, created_at = utc, updated_at = utc }),

                // 要改回去的：還是調過的那個優先順序的程序改回去（使用者自己改過的、這一刻剛調過的不動）、核心改回去，拿掉防火牆規則、QoS 原則；之後再要讓出時重新調
                .. restoring.Select(row =>
                {
                    var p = live.GetValueOrDefault($"{row.exe_path}".ToLowerInvariant());
                    var pids = p is null || setNow.Contains(p.Key) ? new Dictionary<int, int>() : p.Priorities;
                    _ = pids.Where(one => row.priority_to is not null && one.Value == row.priority_to).Select(one => Native.SetPriority(one.Key, row.priority_from ?? Normal)).ToList();
                    _ = pids.Where(_ => row.affinity_to is not null).Select(one => Native.SetAffinity(one.Key, row.affinity_from ?? all)).ToList();
                    pids.Keys.ToList().ForEach(pid => touched.Remove(pid));
                    _ = row.blocked == true && Native.Firewall($"{row.exe_path}", false).Length >= 0;
                    _ = row.throttled == true && Native.Throttle($"{row.exe_path}", null).Length >= 0;
                    return new monitor { type = "restore", adjust_id = row.id, created_at = utc, updated_at = utc };
                }),
            ];

            // QoS 原則加過或拿掉過：請 Windows 重讀一次
            if (mine.Any(one => one.Throttled) || restoring.Any(row => row.throttled == true))
            {
                Native.RefreshQos();
            }

            Insert(written);
            rows = stale ? store.QueryItems() : rows;
            stale = false;
        }
    }

    /// <summary>攤成監控台（量完、點一列、搜尋、點分頁、做完一件事、對話框上改一格）：軟體清單、整台的黑盒子、選中那一個的明細與分頁、沒有回應的橫幅、右下角的提醒、專注對話框</summary>
    /// <param name="ask">畫面現在點的、看的、搜尋的、對話框上填的</param>
    public BoardView Board(BoardAsk ask)
    {
        lock (gate)
        {
            // 剛做的動作寫過東西（例：專注、調了表格的欄）：先重讀
            rows = stale ? store.QueryItems() : rows;
            stale = false;

            // 發生過的事算出來的現在：專注的每一個（先專注的在前）與它們的名字、排除項目
            var focuses = rows.Where(row => row.type == "focus").ToList();
            var focusKeys = focuses.Select(row => $"{row.exe_path}".ToLowerInvariant()).ToList();
            var excluded = rows.Where(row => row.type == "exclude" && focuses.Any(focus => focus.id == row.focus_id)).Select(row => $"{row.exe_path}".ToLowerInvariant()).ToHashSet();
            var adjusts = rows.Where(row => row.type == "adjust" && row.undo != true).ToList();
            var layouts = rows.Where(row => row.type == "layout").ToDictionary(row => $"{row.table_name}", row => $"{row.layout}");
            Func<string, string> nameOf = key => programs.GetValueOrDefault(key)?.Name ?? Path.GetFileNameWithoutExtension(key);

            // 好幾支的名字：兩支以內寫名字，再多寫第一支加總數
            Func<List<string>, string> names = keys => keys.Count <= 2 ? string.Join("、", keys.Select(nameOf)) : $"{nameOf(keys[0])} 等 {keys.Count} 支";
            var focusName = names(focusKeys);

            // 閃退：事件檢視器裡這個檔名的 Application Error 1000；事件檢視器多了紀錄才重數（每一次都把整份事件檢視器數一遍很吃 CPU）
            lock (lineGate)
            {
                crashes = crashesAt == logged.Count ? crashes : logged.Where(one => one.Source == "Application Error 1000").GroupBy(one => one.Exe.ToLowerInvariant()).ToDictionary(group => group.Key, group => group.Count());
                crashesAt = logged.Count;
            }

            // 每一個軟體的狀態：停止了照結束代碼；專注中；讓給專注的那幾個（自己改過優先順序的、排除的不算）；執行中
            var states = programs.Values.ToDictionary(p => p.Key, p =>
                p.Stopped ? (Text: p.ExitCode is null ? "已停止" : p.ExitCode == 0 ? "已停止 · 成功" : $"已停止 · 失敗（結束代碼 {p.ExitCode}）", Ink: p.ExitCode is null ? string.Empty : p.ExitCode == 0 ? "Success" : "Danger", Bold: false)
                : focusKeys.Contains(p.Key) ? (Text: "專注中", Ink: "Accent", Bold: true)
                : !excluded.Contains(p.Key) && adjusts.Any(row => $"{row.exe_path}".ToLowerInvariant() == p.Key && (row.priority_to is null || p.Priorities.ContainsValue(row.priority_to.Value))) ? (Text: $"讓給 {focusName}", Ink: string.Empty, Bold: false)
                : (Text: "執行中", Ink: string.Empty, Bold: false));

            // 軟體清單：名稱、路徑或簽章者有打的字的每一個（不分大小寫）；檔案總管「複製路徑」帶的雙引號不算；停止了的數字寫空的（表格寫「—」）；沒有系統管理員權限量不到下載、上傳
            var netShown = trace is { Fault.Length: 0 };
            var query = ask.ProgramQuery.Trim().Trim('"').Trim();
            var listed = programs.Values
                .Where(p => query.Length == 0
                    || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || p.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (signers.GetValueOrDefault(p.Path)?.Name ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(p => new ProgramRow
                {
                    key = p.Key,
                    name = p.Name,
                    path = p.Ident,
                    cpu = p.Stopped || !p.Readable ? string.Empty : Shown("%", p.Cpu),
                    cpu_value = p.Stopped || !p.Readable ? null : p.Cpu,
                    mem = p.Stopped || !p.Readable ? string.Empty : Shown("MB", p.Mem),
                    mem_value = p.Stopped || !p.Readable ? null : p.Mem,
                    down = p.Stopped || p.Down is null ? string.Empty : Shown("rate", p.Down.Value),
                    down_value = p.Stopped ? null : p.Down,
                    up = p.Stopped || p.Up is null ? string.Empty : Shown("rate", p.Up.Value),
                    up_value = p.Stopped ? null : p.Up,
                    disk = p.Stopped ? string.Empty : Shown("rate", p.Disk),
                    disk_value = p.Stopped ? null : p.Disk,
                    run = p.Stopped || p.Start is null ? string.Empty : Shown("span", (measuredAt - p.Start.Value).TotalSeconds),
                    run_value = p.Stopped || p.Start is null ? null : (measuredAt - p.Start.Value).TotalSeconds,
                    crash = Shown("count", crashes.GetValueOrDefault(p.Exe.ToLowerInvariant())),
                    crash_value = crashes.GetValueOrDefault(p.Exe.ToLowerInvariant()),
                    signer = signers.GetValueOrDefault(p.Path) is { } s ? s.Signed ? s.Name : s.Fault.Length > 0 ? s.Fault : "沒有數位簽章" : string.Empty,
                    state = states[p.Key].Text,
                    state_ink = states[p.Key].Ink,
                    state_bold = states[p.Key].Bold,
                    gpu = p.Stopped ? string.Empty : Shown("%", p.Gpu),
                    gpu_value = p.Stopped ? null : p.Gpu,
                    threads = p.Stopped ? string.Empty : Shown("count", p.Threads),
                    threads_value = p.Stopped ? null : p.Threads,
                    handles = p.Stopped ? string.Empty : Shown("count", p.Handles),
                    handles_value = p.Stopped ? null : p.Handles,
                    top = focusKeys.Contains(p.Key),
                    self = p.Key == self,
                    focus_text = focusKeys.Contains(p.Key) ? "取消專注" : "專注…",
                    off = !admin || p.Stopped,
                    why = !admin ? "要系統管理員權限" : p.Stopped ? "已停止" : string.Empty,
                })
                .ToList();

            // 右邊看的那一支：點過的還在就是它；沒點過是第一次挑定的那一支（CPU 吃最多的那一個）
            fallback = programs.ContainsKey(fallback) ? fallback : programs.Values.Where(p => !p.Stopped).OrderByDescending(p => p.Cpu).Select(p => p.Key).FirstOrDefault() ?? string.Empty;
            var picked = programs.GetValueOrDefault(ask.Picked) ?? programs.GetValueOrDefault(fallback);

            // 黑盒子一筆是哪一個軟體：Windows 當下送出的照它的程序，事件檢視器的照檔名；整台的事沒有
            var byExe = programs.Values.GroupBy(p => p.Exe.ToLowerInvariant()).ToDictionary(group => group.Key, group => group.First().Name);
            Func<BoxLine, string> owner = one => programs.GetValueOrDefault(one.Key)?.Name ?? byExe.GetValueOrDefault(one.Exe.ToLowerInvariant()) ?? string.Empty;

            // 黑盒子：整份照收進來的留著（不丟、不篩），畫面只拿要攤的那一段；搜尋接著上一次掃到的地方往下掃；畫面藏起來時不攤
            var machineQuery = ask.MachineQuery.Trim();
            var boxQuery = ask.BoxQuery.Trim();
            var started = picked?.Start ?? DateTime.MaxValue;
            var machineCount = 0;
            var machineText = string.Empty;
            var boxCount = 0;
            var boxTotal = 0;
            var boxText = string.Empty;
            lock (lineGate)
            {
                // 整台：每個軟體的每一筆照時間接在一起；照軟體名稱、檔名、來源或內容搜；最新的在最下面；看著它時才掃
                machineCount = traced.Count + logged.Count;
                if (ask.Shown && ask.Machine)
                {
                    Scan(machineFound, "*", machineQuery, traced, logged, _ => true, one => $"{owner(one)}  {one.Exe}  {one.Source}  {one.Content}");
                    machineText = Text(ref machineShown, machineFound, one => $"{one.Time:yyyy-MM-dd HH:mm:ss}  {one.Exe}  {one.Source}  {one.Content}");
                }

                // 這一個：它自己做的事、事件檢視器裡它的紀錄，與它啟動之後整台的紀錄（例：顯示卡）；照來源或內容搜
                if (picked is not null)
                {
                    var own = tracedBy.GetValueOrDefault(picked.Key) ?? [];
                    Func<BoxLine, bool> mine = one => one.Exe.Equals(picked.Exe, StringComparison.OrdinalIgnoreCase) || (one.Exe.Length == 0 && one.Time >= started && one.Time <= (picked.StoppedAt ?? DateTime.MaxValue));
                    Scan(boxAll, picked.Key, string.Empty, own, logged, mine, _ => string.Empty);
                    boxTotal = boxAll.Etw.Count + boxAll.Logs.Count;
                    Scan(boxFound, picked.Key, boxQuery, own, logged, mine, one => $"{one.Source}  {one.Content}");
                    boxCount = boxFound.Etw.Count + boxFound.Logs.Count;
                    boxText = ask.Shown && ask.Tab == "box" ? Text(ref boxShown, boxFound, one => $"{one.Time:yyyy-MM-dd HH:mm:ss}  {one.Source}  {one.Content}") : string.Empty;
                }
            }

            // 網路：它連出去的（每一條這一秒的速度）與它開著等別人連進來的
            var pids = picked?.Priorities.Keys.ToHashSet() ?? [];
            var rates = links.Where(one => pids.Contains(one.Key.Pid)).GroupBy(one => one.Key.Remote).ToDictionary(group => group.Key, group => (Down: group.Sum(one => one.Value.Down), Up: group.Sum(one => one.Value.Up)));
            var net = sockets.Where(one => pids.Contains(one.Pid) && !one.Listening && one.Remote.Length > 0).Select(one => one.Remote)
                .Concat(rates.Keys)
                .Distinct()
                .Select(remote => new NetRow
                {
                    addr = remote,
                    dir = "連出",
                    down = netShown ? Shown("rate", rates.GetValueOrDefault(remote).Down) : string.Empty,
                    down_value = netShown ? rates.GetValueOrDefault(remote).Down : null,
                    up = netShown ? Shown("rate", rates.GetValueOrDefault(remote).Up) : string.Empty,
                    up_value = netShown ? rates.GetValueOrDefault(remote).Up : null,
                })
                .Concat(sockets.Where(one => pids.Contains(one.Pid) && one.Listening).Select(one => one.Local).Distinct().Select(local => new NetRow { addr = local, dir = "等連入" }))
                .ToList();

            // 元件：它載入的每一個 dll 與它自己，下一行寫完整路徑（同名的靠路徑分），版本同一個檔只讀一次
            // 讀一次要把每一個載入的 dll 列一遍：看著元件分頁、或換了一個程序才重讀，其他時候用上一次的
            var pid = picked is null || picked.Stopped ? 0 : picked.MainPid;
            moduleCache = pid != moduleCache.Pid || (ask.Shown && ask.Tab == "module") ? (pid, pid == 0 ? [] : [.. Native.Modules(pid).Paths]) : moduleCache;
            var modules = moduleCache.Paths.Select(path => new ModuleRow
            {
                name = Path.GetFileName(path),
                path = path,
                ver = versions.TryGetValue(path, out var known) ? known : versions[path] = Native.File(path).Version,
            }).ToList();

            // 開機自動執行：打開資訊分頁時、換一個軟體時重掃；停用了的寫「已停用」、按鈕寫「啟用」；HKEY_LOCAL_MACHINE 這種要系統管理員權限的，沒有權限時旁邊寫為什麼
            startups = ask.Tab == "info" && picked is not null && startupsFor != picked.Key ? Native.Startups() : startups;
            startupsFor = ask.Tab == "info" && picked is not null ? picked.Key : startupsFor;
            var autoruns = picked is null ? [] : startups.Where(one => one.Path.Equals(picked.Path, StringComparison.OrdinalIgnoreCase)).Select(one => new StartupRow
            {
                text = $"{(one.Disabled ? "已停用 · " : string.Empty)}{StartupWords.GetValueOrDefault(one.Source, one.Source)} {one.Where}",
                button = one.Disabled ? "啟用" : "停用",
                enable = one.Disabled,
                locked = one.Admin && !admin,
                location = one.Location,
            }).ToList();

            // 專注時其他軟體讓出的：專注的那一個照它自己勾的（以「、」隔開）；提醒上照全部勾的合起來（最後一樣用「與」接）
            var gives = new[] { (Key: "cpu", Word: "CPU、磁碟"), (Key: "mem", Word: "記憶體"), (Key: "net", Word: "網路") };
            Func<IEnumerable<vw_monitor>, List<string>> chosen = list => [.. gives.Where(one => list.Any(row => one.Key switch { "cpu" => row.give_cpu == true, "mem" => row.give_mem == true, _ => row.give_net == true })).Select(one => one.Word)];
            Func<string, string> giveText = key => string.Join("、", chosen(focuses.Where(row => $"{row.exe_path}".ToLowerInvariant() == key)).DefaultIfEmpty("只調高優先順序"));
            var allGives = chosen(focuses);
            var givesText = allGives.Count <= 1 ? string.Join(string.Empty, allGives) : $"{string.Join("、", allGives.SkipLast(1))}與{allGives[^1]}";

            // 沒有回應的每一個：卡最久的在前；從幾點起；它自己還在不在動；同一時間各項吃最多的是誰
            var hangs = rows.Where(row => row.type == "hang").Select(row => (Row: row, Program: programs.GetValueOrDefault($"{row.exe_path}".ToLowerInvariant()))).Where(one => one.Program is { Stopped: false }).ToList();
            var hangViews = hangs.Select(one =>
            {
                var others = programs.Values.Where(p => !p.Stopped && p.Key != one.Program!.Key).ToList();
                var tops = new[]
                    {
                        (Word: "CPU", Who: others.MaxBy(p => p.Cpu), Text: (Func<ProgramItem, string>)(p => Shown("%", p.Cpu))),
                        (Word: "上傳", Who: netShown ? others.MaxBy(p => p.Up ?? 0) : null, Text: p => Shown("rate", p.Up ?? 0)),
                        (Word: "磁碟讀寫", Who: others.MaxBy(p => p.Disk), Text: p => Shown("rate", p.Disk)),
                        (Word: "記憶體", Who: others.MaxBy(p => p.Mem), Text: p => Shown("MB", p.Mem)),
                    }
                    // 寫出來是 0 的不算「吃最多」（例：大家上傳都是 0.0 MB/s）
                    .Where(top => top.Who is not null && top.Text(top.Who) is var shown && shown.Any(c => c is >= '1' and <= '9'))
                    .GroupBy(top => top.Who!.Key)
                    .ToList();

                // 右下角的提醒只寫吃最多的那一支的 CPU 與上傳（例：CloudSync CPU 31.0%、上傳 6.3 MB/s）
                var alertTop = tops
                    .Select(group => (Name: group.First().Who!.Name, Items: group.Where(top => top.Word is "CPU" or "上傳").ToList()))
                    .Where(one => one.Items.Count > 0)
                    .Take(1)
                    .Select(one => $"{one.Name} {string.Join("、", one.Items.Select(top => $"{top.Word} {top.Text(top.Who!)}"))}");
                var moving = one.Program!.Cpu >= 0.05 || one.Program.Write > 0;
                return new HangView
                {
                    key = one.Program.Key,
                    name = one.Program.Name,
                    tail = hangs.Count > 1 ? $"等 {hangs.Count} 支沒有回應" : "沒有回應",
                    since_text = $"{one.Row.since_text}",
                    word = moving ? "它還在動" : "它沒在動",
                    idle = !moving,
                    cpu = Shown("%", one.Program.Cpu),
                    write = Shown("rate", one.Program.Write),
                    tops = string.Join(" · ", tops.Select(group => $"{group.First().Who!.Name}：{string.Join("、", group.Select(top => $"{top.Word} {top.Text(top.Who!)}"))}")),
                    alert_tops = string.Join(string.Empty, alertTop),
                    focused = focusKeys.Contains(one.Program.Key),
                    gives = givesText,
                    front = one.Program.Priorities.ContainsKey(foreground) || quiet,
                };
            }).ToList();

            // 右下角的提醒：HelixStudio 不在最前面時，卡最久而且沒按過叉叉、不是使用者正在看的那一個、Windows 沒有請勿打擾的那一個；新跳的閃工作列，已經跳著的只換數字
            dismissed.IntersectWith(hangViews.Select(one => one.key));
            var alert = hangViews.FirstOrDefault(one => !ask.Active && !one.front && !dismissed.Contains(one.key));
            if (alert is not null && !alerted.Contains(alert.key))
            {
                Native.Flash(ask.Window);
            }

            alerted = [.. hangViews.Where(one => one.key == alert?.key || alerted.Contains(one.key)).Select(one => one.key)];

            // 選中那一個近 10 分鐘：CPU、記憶體、下載、上傳，現在與最高；CPU 的線固定 0 到 100%，其他的線頂端是最高；停止了、量不到的寫「—」
            var trend = picked is null || picked.Stopped ? (Cpu: new List<double>(), Mem: new List<double>(), Down: new List<double>(), Up: new List<double>()) : trends.GetValueOrDefault(picked.Key, ([], [], [], []));
            var metrics = new[] { (Label: "CPU", Unit: "%", Values: trend.Cpu, Top: 100d, Shown: true), (Label: "記憶體", Unit: "MB", Values: trend.Mem, Top: 0d, Shown: true), (Label: "下載", Unit: "rate", Values: trend.Down, Top: 0d, Shown: netShown), (Label: "上傳", Unit: "rate", Values: trend.Up, Top: 0d, Shown: netShown) }
                .Select(one => one.Shown && one.Values.Count > 0
                    ? new MetricRow { label = one.Label, values = [.. one.Values], top_value = one.Top, now = Shown(one.Unit, one.Values[^1]), top = Shown(one.Unit, one.Values.Max()) }
                    : new MetricRow { label = one.Label })
                .ToList();
            var pickedRow = listed.FirstOrDefault(row => row.key == picked?.Key);

            // 專注對話框：勾選旁的說明照詳細裡現在選的寫；其他軟體只列比專注的那一支低的階；排除項目的清單照打開那一刻排好的順序，最多 50 支
            var draft = ask.Draft;
            if (draft is not null && Array.IndexOf(Levels, draft.Down) <= Array.IndexOf(Levels, draft.Up))
            {
                // 專注的那一支調低到其他軟體不再比它低：其他軟體跟著落到它下一階
                draft.Down = Levels[Math.Min(Array.IndexOf(Levels, draft.Up) + 1, Levels.Length - 1)];
            }

            var dialogFor = draft is null ? null : programs.GetValueOrDefault(draft.Key);
            var dialogName = dialogFor?.Name ?? nameOf(draft?.Key ?? string.Empty);
            var addQuery = (draft?.Query ?? string.Empty).Trim();
            Func<ProgramItem, string> why = x => x.Key == draft?.Key ? "要專注的就是它" : x.Key == self ? "一律排除" : x.Stopped && draft?.Free.Contains(x.Key) != true ? "已停止" : string.Empty;
            var found = draft is not { Adding: true } ? [] : programs.Values.Where(x => addQuery.Length == 0 || x.Name.Contains(addQuery, StringComparison.OrdinalIgnoreCase) || x.Exe.Contains(addQuery, StringComparison.OrdinalIgnoreCase) || x.Path.Contains(addQuery, StringComparison.OrdinalIgnoreCase)).ToList();
            var hits = found.Where(x => why(x).Length == 0).OrderBy(x => draft!.Order.IndexOf(x.Key) is var at and >= 0 ? at : int.MaxValue).ThenByDescending(x => x.Cpu).ToList();

            // 專注時寫進日誌的那一句：照按下專注時對話框上的
            var summary = draft is null ? string.Empty : string.Join("、", new[]
                {
                    $"{dialogName} 優先順序「{draft.Up}」{(BitOperations.PopCount((ulong)Native.Cores()) > 1 ? "、保留 1 顆核心" : string.Empty)}",
                    draft.Cpu ? $"其他軟體「{draft.Down}」{(draft.Cap.Trim().Length > 0 ? $"、CPU 使用率上限 {draft.Cap.Trim()}%" : string.Empty)}" : string.Empty,
                    draft.Mem ? "已釋放其他軟體的記憶體" : string.Empty,
                    draft.Net ? draft.NetMode == "limit" ? $"其他軟體上傳頻寬上限 {draft.NetLimit} MB/s" : "其他軟體封鎖連線" : string.Empty,
                    draft.Free.Count > 0 ? $"排除 {names(draft.Free)}" : string.Empty,
                }.Where(one => one.Length > 0));

            return new BoardView
            {
                admin = admin,
                notice = notice,
                notice_title = noticeAction.Length > 0 ? $"「{noticeAction}」沒有做完" : "HelixStudio 出錯了",
                rows = listed,
                picked = picked?.Key ?? string.Empty,
                picked_row = pickedRow,
                program_count = Shown("count", listed.Count),
                machine_count = Shown("count", machineCount),
                machine_text = machineText,
                machine_none = machineFound.Etw.Count + machineFound.Logs.Count == 0,
                machine_copied = copied == "*",
                machine_counted = machineQuery.Length > 0,
                machine_count_text = $"{Shown("count", machineCount)} 筆中 {Shown("count", machineFound.Etw.Count + machineFound.Logs.Count)} 筆",
                hang = hangViews.FirstOrDefault(),
                alert = alert,
                program_layout = layouts.GetValueOrDefault("program", string.Empty),
                net_layout = layouts.GetValueOrDefault("net", string.Empty),
                side_programs = !ask.Machine,
                side_machine = ask.Machine,
                program_query = ask.ProgramQuery,
                machine_query = ask.MachineQuery,
                box_query = ask.BoxQuery,
                tab_box = ask.Tab == "box",
                tab_net = ask.Tab == "net",
                tab_module = ask.Tab == "module",
                tab_info = ask.Tab == "info",
                dialog = draft is null ? null : new DialogView
                {
                    key = draft.Key,
                    name = dialogName,
                    note = $"{dialogName} 優先順序調成「{draft.Up}」，其他軟體照勾的讓給它{(focusKeys.Count > 0 && !focusKeys.Contains(draft.Key) ? $"；和 {focusName} 一起專注" : string.Empty)}",
                    give_cpu = draft.Cpu,
                    give_mem = draft.Mem,
                    give_net = draft.Net,
                    cpu_help = $"其他軟體優先順序調成「{draft.Down}」{(draft.Cap.Trim().Length > 0 ? $"、CPU 使用率上限 {draft.Cap.Trim()}%" : string.Empty)}",
                    mem_help = "其他軟體沒在用的記憶體還給系統",
                    net_help = draft.NetMode == "limit" ? $"其他軟體上傳頻寬上限 {draft.NetLimit} MB/s" : "其他軟體封鎖連線",
                    detail_open = draft.Open,
                    up_label = $"{dialogName} 的優先順序",
                    up = draft.Up,
                    down = draft.Down,
                    down_levels = [.. Levels.Skip(Array.IndexOf(Levels, draft.Up) + 1)],
                    cpu_on = draft.Cpu,
                    cpu_cap = draft.Cap,
                    net_on = draft.Net,
                    net_mode = draft.NetMode,
                    net_limit_on = draft.Net && draft.NetMode == "limit",
                    net_limit = draft.NetLimit,
                    free_text = draft.Free.Count == 0 ? "沒有" : names(draft.Free),
                    adding = draft.Adding,
                    add_query = draft.Query,
                    adds = [.. hits.Take(AddShown).Select(x => new ExcludeRow { key = x.Key, name = x.Name, path = x.Ident, on = draft.Free.Contains(x.Key) })],
                    add_more = hits.Count > AddShown,
                    add_more_text = $"還有 {Shown("count", hits.Count - AddShown)} 支，在下面輸入縮小範圍",
                    add_why = addQuery.Length == 0 ? [] : [.. found.Where(x => why(x).Length > 0).Select(x => $"{x.Name}：{why(x)}")],
                    add_none = draft.Adding && found.Count == 0,
                    fault = draft.Fault,
                    summary = summary,
                },
                detail = picked is null ? null : new DetailView
                {
                    key = picked.Key,
                    name = picked.Name,
                    path = picked.Ident,
                    state = picked.Stopped
                        ? $"{states[picked.Key].Text} · {picked.StoppedAt:yyyy-MM-dd HH:mm:ss} 停止"
                        : string.Join(" · ", new[] { states[picked.Key].Text == "執行中" ? string.Empty : states[picked.Key].Text, "執行中", picked.Start is null ? string.Empty : $"已執行 {Shown("span", (measuredAt - picked.Start.Value).TotalSeconds)}" }.Where(one => one.Length > 0)),
                    state_ink = picked.Stopped ? states[picked.Key].Ink : focusKeys.Contains(picked.Key) ? "Accent" : "TextMuted",
                    state_bold = picked.Stopped || focusKeys.Contains(picked.Key),
                    self = picked.Key == self,
                    control = picked.Key != self,
                    focused = focusKeys.Contains(picked.Key),
                    focus_value = picked.Stopped ? "已停止" : !admin ? "要系統管理員權限" : focusKeys.Contains(picked.Key) ? giveText(picked.Key) : states[picked.Key].Text.StartsWith("讓給", StringComparison.Ordinal) ? states[picked.Key].Text : string.Empty,
                    end_value = picked.Stopped ? "已停止" : !admin ? "要系統管理員權限" : "它沒存的工作會不見",
                    off = !admin || picked.Stopped,
                    metrics = metrics,
                    box_count = Shown("count", boxTotal),
                    box_text = boxText,
                    box_none = boxCount == 0,
                    box_copied = copied == picked.Key,
                    box_counted = boxQuery.Length > 0,
                    box_count_text = $"{Shown("count", boxTotal)} 筆中 {Shown("count", boxCount)} 筆",
                    net = net,
                    net_count = Shown("count", net.Count),
                    modules = modules,
                    module_count = Shown("count", modules.Count),
                    module_none = modules.Count == 0,
                    signer = pickedRow?.signer is { Length: > 0 } signed ? signed : string.Empty,
                    version = picked.Version,
                    started = picked.Start?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                    startups = autoruns,
                    startup_none = autoruns.Count == 0,
                },
            };
        }
    }

    /// <summary>複製黑盒子：照上一次攤出來的搜尋結果，連時間一起，一筆一行</summary>
    /// <param name="key">哪一個軟體的黑盒子；整台的是空字串</param>
    /// <returns>要放進剪貼簿的字</returns>
    public string Copy(string key)
    {
        lock (gate)
        {
            copied = key.Length == 0 ? "*" : key;
            lock (lineGate)
            {
                return key.Length == 0
                    ? string.Join(Environment.NewLine, Merge(machineFound, int.MaxValue).Select(one => $"{one.Time:yyyy-MM-dd HH:mm:ss}  {one.Exe}  {one.Source}  {one.Content}"))
                    : string.Join(Environment.NewLine, Merge(boxFound, int.MaxValue).Select(one => $"{one.Time:yyyy-MM-dd HH:mm:ss}  {one.Source}  {one.Content}"));
            }
        }
    }

    /// <summary>黑盒子的搜尋改了（打字、清除、點位址或元件到黑盒子）：搜到的換了，複製鈕回到「複製」</summary>
    public void Uncopy()
    {
        lock (gate)
        {
            copied = string.Empty;
        }
    }

    /// <summary>調了一張表的欄：版面和現在的不一樣就記一列</summary>
    /// <param name="table">program、net</param>
    /// <param name="layout">共用表格交回來的版面</param>
    public Answer Layout(string table, string layout)
    {
        lock (gate)
        {
            // 這一張表現在的版面
            var now = DateTime.UtcNow;
            var held = rows.FirstOrDefault(row => row.type == "layout" && row.table_name == table);

            // 一樣就不記
            Insert([.. new[] { layout }.Where(one => one != held?.layout).Select(one => new monitor { type = "layout", table_name = table, layout = one, created_at = now, updated_at = now })]);
            rows = layout != held?.layout ? store.QueryItems() : rows;

            return new Answer { kind = "success", message = string.Empty };
        }
    }

    #endregion

    #region 專注與結束

    /// <summary>打開專注對話框：這一支上次專注時調過的照上次帶出來（vw_monitor 的 last 與它的排除項目），沒調過是預設（跟只勾 CPU、磁碟與記憶體一樣）</summary>
    /// <param name="key">要專注的那一個軟體</param>
    public FocusDraft Draft(string key)
    {
        lock (gate)
        {
            // 這一支最近那一次專注與它的排除項目
            var ident = programs.GetValueOrDefault(key)?.Ident ?? key;
            var last = rows.FirstOrDefault(row => row.type == "last" && $"{row.exe_path}".Equals(ident, StringComparison.OrdinalIgnoreCase));
            var free = rows.Where(row => row.type == "exclude" && last is not null && row.focus_id == last.id).Select(row => $"{row.exe_path}".ToLowerInvariant()).ToList();

            // 照上次的帶出來；沒有上次照預設
            return new FocusDraft
            {
                Key = key,
                Cpu = last?.give_cpu ?? true,
                Mem = last?.give_mem ?? true,
                Net = last?.give_net ?? false,
                Up = last?.focus_level ?? "高",
                Down = last?.give_level ?? "在標準以下",
                Cap = last?.cpu_cap?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                NetMode = last?.net_limit is null ? "block" : "limit",
                NetLimit = last?.net_limit?.ToString("0.#", CultureInfo.InvariantCulture) ?? "10",
                Free = free,
            };
        }
    }

    /// <summary>打開排除項目的清單：那一刻排好順序（勾的在前，其他照 CPU 多到少），開著時勾選不重排</summary>
    /// <param name="draft">對話框上現在的</param>
    public List<string> Order(FocusDraft draft)
    {
        lock (gate)
        {
            return [.. programs.Values.OrderByDescending(p => draft.Free.Contains(p.Key)).ThenByDescending(p => p.Cpu).Select(p => p.Key)];
        }
    }

    /// <summary>專注一個軟體（對話框按「專注」、橫幅與提醒的「專注它」）：填的值不合理就不專注；它原本有專注就先結束那一次，再記這一次與排除項目；調高它、其他讓出在下一次量時做</summary>
    /// <param name="draft">對話框上的（或照上次的）</param>
    public Answer Focus(FocusDraft draft)
    {
        lock (gate)
        {
            // 那一個、它現在的專注（重新專注時先結束它原本那一次；別的軟體的專注照舊）
            var program = programs.GetValueOrDefault(draft.Key);
            var current = rows.FirstOrDefault(row => row.type == "focus" && $"{row.exe_path}".Equals(program?.Ident, StringComparison.OrdinalIgnoreCase));
            var cap = int.TryParse(draft.Cap.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var capValue) ? capValue : (int?)null;
            var limit = double.TryParse(draft.NetLimit.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var limitValue) ? limitValue : (double?)null;
            var now = DateTime.UtcNow;

            // 做不到的原因
            var faults = new[]
                {
                    (Fault: !admin, Text: "沒有系統管理員權限，專注不了"),
                    (Fault: program is null or { Stopped: true }, Text: "這個軟體已經停止了"),
                    (Fault: program?.Key == self, Text: "HelixStudio 自己 · 不讓出、不被調"),
                    (Fault: draft.Cpu && draft.Cap.Trim().Length > 0 && cap is not (>= 1 and <= 100), Text: "CPU 使用率上限填 1 到 100；空白是不限制"),
                    (Fault: draft.Net && draft.NetMode == "limit" && limit is not (> 0 and <= 1250), Text: "上傳頻寬上限填大於 0、最多 1250 的 MB/s；要完全不讓連，選「封鎖連線」"),
                }
                .Where(one => one.Fault)
                .Select(one => one.Text)
                .ToList();

            // 它原本有專注就先結束，再記這一次（詳細裡調的都記在這一列，下次專注它照這一份帶出來）
            var focus = new monitor
            {
                type = "focus",
                exe_path = program?.Ident,
                give_cpu = draft.Cpu,
                give_mem = draft.Mem,
                give_net = draft.Net,
                focus_priority = Values.GetValueOrDefault(draft.Up, High),
                give_priority = Values.GetValueOrDefault(draft.Down, BelowNormal),
                cpu_cap = draft.Cap.Trim().Length > 0 ? cap : null,
                net_limit = draft.NetMode == "limit" && limit is not null ? (decimal)Math.Round(limit.Value, 1) : null,
                created_at = now,
                updated_at = now,
            };
            Insert(faults.Count > 0 ? [] :
            [
                .. new[] { current }.Where(row => row is not null).Select(row => new monitor { type = "unfocus", focus_id = row!.id, created_at = now, updated_at = now }),
                focus,
            ]);

            // 排除項目：照常跑、照常連網路，指回這一次專注
            Insert([.. draft.Free.Where(_ => faults.Count == 0).Select(key => new monitor { type = "exclude", exe_path = programs.GetValueOrDefault(key)?.Ident ?? key, focus_id = focus.id, created_at = now, updated_at = now })]);
            rows = faults.Count > 0 ? rows : store.QueryItems();
            notice = string.Empty;

            return faults
                .Take(1)
                .Select(one => new Answer { kind = "error", message = one })
                .DefaultIfEmpty(new Answer { kind = "success", message = $"專注 {program!.Name}" })
                .First();
        }
    }

    /// <summary>取消一個軟體的專注：記下它這一次專注結束，別的專注照舊；改回去在下一次量時做</summary>
    /// <param name="key">那一個軟體</param>
    public Answer Unfocus(string key)
    {
        lock (gate)
        {
            var current = rows.FirstOrDefault(row => row.type == "focus" && $"{row.exe_path}".ToLowerInvariant() == key);
            var now = DateTime.UtcNow;

            Insert([.. new[] { current }.Where(row => row is not null).Select(row => new monitor { type = "unfocus", focus_id = row!.id, created_at = now, updated_at = now })]);
            rows = current is null ? rows : store.QueryItems();
            notice = string.Empty;

            return new Answer { kind = "success", message = "已取消專注" };
        }
    }

    /// <summary>按住 1 秒結束一個軟體：它的每一個程序都結束；停止了由下一次量看到、照實寫回</summary>
    /// <param name="key">那一個軟體</param>
    public Answer End(string key)
    {
        lock (gate)
        {
            // 那一個還在跑的每一個程序
            var program = programs.GetValueOrDefault(key);

            // 叫 Windows 結束每一個程序；做不到照它說的原因
            List<string> faults = !admin ? ["沒有系統管理員權限，結束不了"]
                : program is not { Stopped: false } ? ["這個軟體已經停止了"]
                : program.Key == self ? ["HelixStudio 自己 · 不讓出、不被調"]
                : [.. program.Priorities.Keys.Select(Native.Terminate).Where(one => one.Length > 0).Distinct()];
            notice = string.Join("；", faults);
            noticeAction = "結束";

            return faults
                .Take(1)
                .Select(_ => new Answer { kind = "error", message = notice })
                .DefaultIfEmpty(new Answer { kind = "success", message = $"已結束 {program!.Name}" })
                .First();
        }
    }

    #endregion

    #region 它是誰

    /// <summary>停用或啟用一個開機自動執行（跟工作管理員一樣），再重掃一次</summary>
    /// <param name="location">那一個開機自動執行在哪裡</param>
    /// <param name="enable">true 是啟用，false 是停用</param>
    public Answer Startup(string location, bool enable)
    {
        lock (gate)
        {
            // 那一個；要系統管理員權限而沒有的不做
            var one = startups.FirstOrDefault(startup => startup.Location == location);
            var why = one is null ? "找不到這個開機自動執行" : one.Admin && !admin ? "要系統管理員權限" : Native.SetStartup(one, enable);

            // 重掃，畫面照 Windows 現在的寫
            startups = Native.Startups();
            notice = why;
            noticeAction = enable ? "啟用開機自動執行" : "停用開機自動執行";

            return new Answer { kind = why.Length > 0 ? "error" : "success", message = why.Length > 0 ? why : enable ? "已啟用" : "已停用" };
        }
    }

    /// <summary>點路徑：在檔案總管開啟它所在的資料夾</summary>
    /// <param name="path">軟體的完整路徑</param>
    public Answer Reveal(string path)
    {
        lock (gate)
        {
            var why = Native.Reveal(path);
            notice = why;
            noticeAction = "開啟所在資料夾";

            return new Answer { kind = why.Length > 0 ? "error" : "success", message = why };
        }
    }

    #endregion

    #region 平台

    /// <summary>以系統管理員重新開啟 HelixStudio；新的那一份等這一份關掉才接手</summary>
    public Answer Elevate()
    {
        lock (gate)
        {
            var code = Native.Elevate(TaskName);
            notice = code switch { 0 => string.Empty, 1223 => "沒有同意系統管理員權限", _ => new System.ComponentModel.Win32Exception(code).Message };
            noticeAction = "以系統管理員重新開啟";

            return new Answer { kind = code == 0 ? "success" : "error", message = notice };
        }
    }

    /// <summary>右下角的提醒按叉叉：它這一次沒有回應期間不再跳（監控台上的橫幅還在）</summary>
    /// <param name="key">沒有回應的那一個</param>
    public void Dismiss(string key)
    {
        lock (gate)
        {
            dismissed.Add(key);
        }
    }

    /// <summary>按掉做不到的那一條</summary>
    public void Drop()
    {
        lock (gate)
        {
            notice = string.Empty;
        }
    }

    /// <summary>HelixStudio 關掉：停掉 ETW、GPU、事件檢視器、簽章、結束代碼、CPU 使用率上限的代碼</summary>
    public void Stop()
    {
        lock (gate)
        {
            unsigned.CompleteAdding();
            trace?.Dispose();
            gpu.Dispose();
            watching?.Dispose();
            exits.Dispose();
            cpuCap?.Dispose();
        }
    }

    #endregion

    #region 黑盒子

    /// <summary>寫發生的事；寫了東西，下一次量時重讀 vw_monitor</summary>
    /// <param name="list">要寫的那幾筆；沒有就不寫</param>
    private void Insert(List<monitor> list)
    {
        store.InsertMonitorList(list);
        stale = stale || list.Count > 0;
    }

    /// <summary>把一份搜尋結果接到現在：換了軟體或搜尋字就從頭掃，否則只掃上一次之後進來的；被拿掉的最舊那一段從結果前面拿掉</summary>
    /// <param name="found">上一次的結果，就地接上</param>
    /// <param name="key">哪一份：整台是 *，一個軟體是它的 Key</param>
    /// <param name="query">搜尋字；空的是全部</param>
    /// <param name="etw">Windows 當下送出的那一份（照收進來的先後）</param>
    /// <param name="logs">事件檢視器的那一份</param>
    /// <param name="mine">事件檢視器的哪幾筆算這一份</param>
    /// <param name="text">一筆拿來比對搜尋字的那一段</param>
    private static void Scan(Found found, string key, string query, List<BoxLine> etw, List<BoxLine> logs, Func<BoxLine, bool> mine, Func<BoxLine, string> text)
    {
        // 換了一份：從頭掃
        if (found.Key != key || found.Query != query)
        {
            found.Key = key;
            found.Query = query;
            found.Last = 0;
            found.Etw = [];
            found.LogsFrom = null;
        }

        // Windows 當下送出的：沒有搜尋字就是整份；有搜尋字時拿掉已經被丟掉的那一段，只掃新進來的
        if (query.Length == 0)
        {
            found.Etw = etw;
        }
        else
        {
            found.Etw.RemoveRange(0, Before(found.Etw, etw.Count > 0 ? etw[0].Seq : long.MaxValue));
            var from = Before(etw, found.Last + 1);
            found.Etw.AddRange(etw.GetRange(from, etw.Count - from).Where(one => text(one).Contains(query, StringComparison.OrdinalIgnoreCase)));
            found.Last = etw.Count > 0 ? etw[^1].Seq : found.Last;
        }

        // 事件檢視器的：同一份只掃後面多出來的；整份換掉（第一次讀完過去的紀錄）就從頭
        if (!ReferenceEquals(found.LogsFrom, logs) || found.LogCount > logs.Count)
        {
            found.LogsFrom = logs;
            found.LogCount = 0;
            found.Logs = [];
        }

        found.Logs.AddRange(logs.GetRange(found.LogCount, logs.Count - found.LogCount).Where(one => mine(one) && (query.Length == 0 || text(one).Contains(query, StringComparison.OrdinalIgnoreCase))));
        found.LogCount = logs.Count;
    }

    /// <summary>黑色視窗要攤的字：兩份照時間接起來的最後幾筆；跟上一次是同一份就用上一次的字，不重組</summary>
    /// <param name="shown">上一次攤的那一份與它的字</param>
    /// <param name="found">這一次的搜尋結果</param>
    /// <param name="line">一筆寫成的那一行</param>
    private static string Text(ref (string Sign, string Text) shown, Found found, Func<BoxLine, string> line)
    {
        var sign = $"{found.Key}|{found.Query}|{found.Etw.Count}|{(found.Etw.Count > 0 ? found.Etw[^1].Seq : 0)}|{found.Logs.Count}";

        shown = shown.Sign == sign ? shown : (sign, string.Join(Environment.NewLine, Merge(found, LineShown).Select(line)));

        return shown.Text;
    }

    /// <summary>兩份照時間接起來，只拿最後幾筆（從尾巴往前挑，不整份排）</summary>
    /// <param name="found">搜尋結果</param>
    /// <param name="count">最多幾筆；全部是 int.MaxValue</param>
    private static List<BoxLine> Merge(Found found, int count)
    {
        var picked = new List<BoxLine>();
        var a = found.Etw;
        var b = found.Logs;

        for (int i = a.Count - 1, j = b.Count - 1; picked.Count < count && (i >= 0 || j >= 0);)
        {
            picked.Add(j < 0 || (i >= 0 && a[i].Time >= b[j].Time) ? a[i--] : b[j--]);
        }

        picked.Reverse();

        return picked;
    }

    /// <summary>一份照收進來先後排的裡面，收進來的序號比 seq 小的有幾筆（前面那一段）</summary>
    /// <param name="list">照序號由小到大的一份</param>
    /// <param name="seq">那一個序號</param>
    private static int Before(List<BoxLine> list, long seq)
    {
        var low = 0;
        var high = list.Count;

        while (low < high)
        {
            var middle = (low + high) / 2;

            (low, high) = list[middle].Seq < seq ? (middle + 1, high) : (low, middle);
        }

        return low;
    }

    #endregion

    #region 對照

    /// <summary>平台登記在工作排程器的「以系統管理員啟動」工作名稱（和 HelixStudio Elevation.TaskName、安裝檔一致）</summary>
    private const string TaskName = "HelixStudio 以系統管理員啟動";

    /// <summary>Windows 的優先順序類別值：即時、高、一般、低於一般</summary>
    private const int Realtime = 256;

    private const int High = 128;

    private const int Normal = 32;

    private const int BelowNormal = 16384;

    /// <summary>工作管理員「設定優先順序」的六階，高到低（字照 Windows；vw_monitor 照同一套把值寫成字）</summary>
    private static readonly string[] Levels = ["即時", "高", "在標準以上", "標準", "在標準以下", "低"];

    /// <summary>六階的 Windows 優先順序類別值，高到低</summary>
    private static readonly int[] Ranks = [256, 128, 32768, 32, 16384, 64];

    /// <summary>對話框上選的字換成寫進 Windows 的值</summary>
    private static readonly Dictionary<string, int> Values = Levels.Zip(Ranks).ToDictionary(one => one.First, one => one.Second);

    /// <summary>近 10 分鐘：量一次一點</summary>
    private const int TrendLength = 600;

    /// <summary>黑盒子在記憶體裡最多留幾筆 Windows 當下送出的事</summary>
    private const int LineLimit = 200_000;

    /// <summary>黑色視窗裡最多擺最新的幾筆（複製、搜尋照全部）</summary>
    private const int LineShown = 2_000;

    /// <summary>排除項目的清單最多列幾支</summary>
    private const int AddShown = 50;

    /// <summary>開機自動執行從哪裡來寫在畫面上的字</summary>
    private static readonly Dictionary<string, string> StartupWords = new()
    {
        ["run"] = "登錄檔",
        ["folder"] = "啟動資料夾",
        ["task"] = "排程工作",
    };

    /// <summary>量到的一個值寫成字：% 一位小數；MB 千分位；速率（位元組 / 秒）一律 MB/s、一位小數；一段時間「時 分」或「分 秒」；個數千分位</summary>
    private static string Shown(string unit, double value) => unit switch
    {
        "%" => value.ToString("0.0", CultureInfo.InvariantCulture) + "%",
        "MB" => (value / 1024 / 1024).ToString("#,##0", CultureInfo.InvariantCulture) + " MB",
        "rate" => (value / 1024 / 1024).ToString("#,##0.0", CultureInfo.InvariantCulture) + " MB/s",
        "span" => value >= 3600 ? $"{(int)(value / 3600)} 時 {(int)(value % 3600 / 60)} 分" : $"{(int)(value / 60)} 分 {(int)(value % 60)} 秒",
        _ => value.ToString("#,##0", CultureInfo.InvariantCulture),
    };

    #endregion

    #region 模型

    /// <summary>一個軟體（同一個路徑的程序併在一起）</summary>
    public class ProgramItem
    {
        /// <summary>路徑小寫；沒有路徑的是名稱小寫</summary>
        public string Key { get; set; } = string.Empty;

        /// <summary>讀得到它的 CPU 與記憶體（至少一個程序打得開）；讀不到的格子寫「—」，不寫成 0</summary>
        public bool Readable { get; set; } = true;

        /// <summary>完整路徑；讀不到是空字串；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string Path { get; set; } = string.Empty;

        /// <summary>寫進資料庫認它的值（monitor.exe_path）：路徑；讀不到路徑的是程序名稱；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string Ident { get; set; } = string.Empty;

        /// <summary>它自己的檔案說明，沒有就是檔名</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>檔名（含副檔名）</summary>
        public string Exe { get; set; } = string.Empty;

        public string Version { get; set; } = string.Empty;

        /// <summary>最早開始的那一個程序</summary>
        public int MainPid { get; set; }

        /// <summary>每一個程序與它現在的優先順序類別值</summary>
        public Dictionary<int, int> Priorities { get; set; } = [];

        /// <summary>CPU %（佔全部核心）</summary>
        public double Cpu { get; set; }

        /// <summary>記憶體（私人位元組）</summary>
        public long Mem { get; set; }

        /// <summary>下載、上傳位元組 / 秒；量不到是 null</summary>
        public double? Down { get; set; }

        public double? Up { get; set; }

        /// <summary>磁碟讀寫、寫入位元組 / 秒</summary>
        public double Disk { get; set; }

        public double Write { get; set; }

        public double Gpu { get; set; }

        public int Threads { get; set; }

        public int Handles { get; set; }

        public DateTime? Start { get; set; }

        /// <summary>登入工作階段；0 是系統的服務</summary>
        public int Session { get; set; }

        public bool Critical { get; set; }

        /// <summary>Windows 說它的視窗沒有回應</summary>
        public bool Hung { get; set; }
        /// <summary>已經停止</summary>
        public bool Stopped { get; set; }

        /// <summary>停止時的結束代碼；讀不到是 null</summary>
        public int? ExitCode { get; set; }

        public DateTime? StoppedAt { get; set; }
    }

    /// <summary>黑盒子的一筆：時間、哪一個軟體、來源、Windows 的原文</summary>
    public class BoxLine
    {
        public DateTime Time { get; set; }

        /// <summary>哪一個軟體（Key）；事件檢視器的是空字串，照 Exe 認</summary>
        public string Key { get; set; } = string.Empty;

        /// <summary>檔名；整台的事是空字串</summary>
        public string Exe { get; set; } = string.Empty;

        public string Source { get; set; } = string.Empty;

        /// <summary>內容：事件檢視器的直接給；Windows 當下送出的第一次用到時才組，組好留著</summary>
        public string Content
        {
            get => content ??= Make?.Invoke() ?? string.Empty;
            set => content = value;
        }

        private string? content;

        /// <summary>Windows 當下送出的那一件組出內容的方法</summary>
        public Func<string>? Make { get; set; }

        /// <summary>收進來的第幾筆（Windows 當下送出的才有；事件檢視器的是 0）</summary>
        public long Seq { get; set; }
    }

    /// <summary>黑盒子的一份搜尋結果：哪一份、搜什麼、掃到哪裡、掃到的每一筆</summary>
    public class Found
    {
        /// <summary>整台是 *，一個軟體是它的 Key</summary>
        public string Key { get; set; } = string.Empty;

        /// <summary>搜尋字；空的是全部</summary>
        public string Query { get; set; } = string.Empty;

        /// <summary>Windows 當下送出的掃到第幾筆（序號）</summary>
        public long Last { get; set; }

        /// <summary>Windows 當下送出的、符合的每一筆（照先後）；沒有搜尋字時就是那一份本身</summary>
        public List<BoxLine> Etw { get; set; } = [];

        /// <summary>掃的是哪一份事件檢視器的紀錄、掃了幾筆</summary>
        public List<BoxLine>? LogsFrom { get; set; }

        public int LogCount { get; set; }

        /// <summary>事件檢視器的、符合的每一筆</summary>
        public List<BoxLine> Logs { get; set; } = [];
    }

    /// <summary>畫面現在點的、看的、搜尋的、對話框上填的</summary>
    public class BoardAsk
    {
        /// <summary>點過的那一個；沒點過是空字串</summary>
        public string Picked { get; set; } = string.Empty;

        /// <summary>左邊看著整台的黑盒子</summary>
        public bool Machine { get; set; }

        /// <summary>軟體清單的搜尋字</summary>
        [StringLength(200)]
        public string ProgramQuery { get; set; } = string.Empty;

        /// <summary>整台黑盒子的搜尋字</summary>
        [StringLength(200)]
        public string MachineQuery { get; set; } = string.Empty;

        /// <summary>右邊看哪一個分頁：box、net、module、info</summary>
        [StringLength(6)]
        public string Tab { get; set; } = "box";

        /// <summary>這一個的黑盒子的搜尋字</summary>
        [StringLength(200)]
        public string BoxQuery { get; set; } = string.Empty;

        /// <summary>專注對話框上填的；沒開是 null</summary>
        public FocusDraft? Draft { get; set; }

        /// <summary>HelixStudio 的視窗在最前面</summary>
        public bool Active { get; set; }

        /// <summary>HelixStudio 視窗的代碼（閃工作列用）</summary>
        public IntPtr Window { get; set; }

        /// <summary>軟體監控現在看得到（藏起來時只量、只管沒有回應與專注，不攤黑盒子、不讀元件）</summary>
        public bool Shown { get; set; } = true;
    }

    /// <summary>專注對話框上填的一份：三個勾選、詳細裡的每一項、排除項目，與對話框自己開著什麼</summary>
    public class FocusDraft
    {
        /// <summary>要專注的那一個軟體</summary>
        [StringLength(32767)]
        public string Key { get; set; } = string.Empty;

        /// <summary>其他軟體讓出 CPU、磁碟／記憶體／網路</summary>
        public bool Cpu { get; set; } = true;

        public bool Mem { get; set; } = true;

        public bool Net { get; set; }

        /// <summary>專注的那一支的優先順序（工作管理員的字）</summary>
        [StringLength(5)]
        public string Up { get; set; } = "高";

        /// <summary>其他軟體的優先順序</summary>
        [StringLength(5)]
        public string Down { get; set; } = "在標準以下";

        /// <summary>其他軟體的 CPU 使用率上限 %；空白是不限制</summary>
        [StringLength(3)]
        public string Cap { get; set; } = string.Empty;

        /// <summary>其他軟體的網路：block 封鎖連線、limit 上傳頻寬上限</summary>
        [StringLength(5)]
        public string NetMode { get; set; } = "block";

        /// <summary>上傳頻寬上限 MB/s</summary>
        [StringLength(7)]
        public string NetLimit { get; set; } = "10";

        /// <summary>排除項目：每一個軟體的 Key</summary>
        public List<string> Free { get; set; } = [];

        /// <summary>詳細展開著</summary>
        public bool Open { get; set; }

        /// <summary>排除項目的清單開著、在下面打的字、打開那一刻排好的順序</summary>
        public bool Adding { get; set; }

        [StringLength(200)]
        public string Query { get; set; } = string.Empty;

        public List<string> Order { get; set; } = [];

        /// <summary>按「專注」時填的值不合理的原因；寫在按鈕上面</summary>
        public string Fault { get; set; } = string.Empty;
    }

    /// <summary>監控台</summary>
    public class BoardView
    {
        /// <summary>有系統管理員權限：沒有時上方出現橫幅，專注、結束按不了</summary>
        public bool admin { get; set; }

        /// <summary>最後做的那件事做不到的原因（系統的原文，寫在橫幅最下面那一行）；空的不出現</summary>
        public string notice { get; set; } = string.Empty;

        /// <summary>橫幅的標題：「「結束」沒有做完」；不是在哪一個動作裡的寫「HelixStudio 出錯了」</summary>
        public string notice_title { get; set; } = string.Empty;

        /// <summary>軟體清單的每一列（表格自己排）</summary>
        public List<ProgramRow> rows { get; set; } = [];

        /// <summary>右邊看的那一個</summary>
        public string picked { get; set; } = string.Empty;

        public ProgramRow? picked_row { get; set; }

        /// <summary>分頁上的筆數（千分位）</summary>
        public string program_count { get; set; } = string.Empty;

        public string machine_count { get; set; } = string.Empty;

        /// <summary>整台的黑盒子搜到的最新那幾筆、搜不到、複製過、搜尋時旁邊寫的「N 筆中 M 筆」</summary>
        public string machine_text { get; set; } = string.Empty;

        public bool machine_none { get; set; }

        public bool machine_copied { get; set; }

        public bool machine_counted { get; set; }

        public string machine_count_text { get; set; } = string.Empty;

        /// <summary>上方紅色橫幅：卡最久的那一個；沒有是 null</summary>
        public HangView? hang { get; set; }

        /// <summary>右下角要跳的那一個；不跳是 null</summary>
        public HangView? alert { get; set; }

        /// <summary>兩張表的版面</summary>
        public string program_layout { get; set; } = string.Empty;

        public string net_layout { get; set; } = string.Empty;

        /// <summary>左邊看著軟體清單／整台的黑盒子（畫面送來的原樣帶回）</summary>
        public bool side_programs { get; set; }

        public bool side_machine { get; set; }

        /// <summary>三個搜尋框現在的字（畫面送來的原樣帶回，不修剪，打字時游標才不會跳）</summary>
        public string program_query { get; set; } = string.Empty;

        public string machine_query { get; set; } = string.Empty;

        public string box_query { get; set; } = string.Empty;

        /// <summary>右邊看著哪一個分頁</summary>
        public bool tab_box { get; set; }

        public bool tab_net { get; set; }

        public bool tab_module { get; set; }

        public bool tab_info { get; set; }

        /// <summary>專注對話框；沒開是 null</summary>
        public DialogView? dialog { get; set; }

        /// <summary>右邊選中那一個；沒有軟體是 null</summary>
        public DetailView? detail { get; set; }
    }

    /// <summary>軟體清單的一列；每一個數字欄都有排序用的值，停止了的是 null；右鍵選單照這一列</summary>
    public class ProgramRow
    {
        public string key { get; set; } = string.Empty;

        public string name { get; set; } = string.Empty;

        /// <summary>完整路徑（路徑欄、滑過名稱看的）</summary>
        public string path { get; set; } = string.Empty;

        public string cpu { get; set; } = string.Empty;

        public double? cpu_value { get; set; }

        public string mem { get; set; } = string.Empty;

        public double? mem_value { get; set; }

        public string down { get; set; } = string.Empty;

        public double? down_value { get; set; }

        public string up { get; set; } = string.Empty;

        public double? up_value { get; set; }

        public string disk { get; set; } = string.Empty;

        public double? disk_value { get; set; }

        public string run { get; set; } = string.Empty;

        public double? run_value { get; set; }

        public string crash { get; set; } = string.Empty;

        public int crash_value { get; set; }

        public string signer { get; set; } = string.Empty;

        /// <summary>執行中、專注中、讓給 X、已停止 · 成功／失敗（結束代碼 N）</summary>
        public string state { get; set; } = string.Empty;

        /// <summary>狀態的顏色：平台的顏色名稱；空的是跟著那一列</summary>
        public string state_ink { get; set; } = string.Empty;

        public bool state_bold { get; set; }

        public string gpu { get; set; } = string.Empty;

        public double? gpu_value { get; set; }

        public string threads { get; set; } = string.Empty;

        public double? threads_value { get; set; }

        public string handles { get; set; } = string.Empty;

        public double? handles_value { get; set; }

        /// <summary>專注中的排最上面</summary>
        public bool top { get; set; }

        /// <summary>HelixStudio 自己：沒有右鍵選單</summary>
        public bool self { get; set; }

        /// <summary>右鍵選單第一項：專注…、取消專注</summary>
        public string focus_text { get; set; } = string.Empty;

        /// <summary>右鍵選單按不了，與最下面寫的為什麼</summary>
        public bool off { get; set; }

        public string why { get; set; } = string.Empty;
    }

    /// <summary>右邊選中那一個</summary>
    public class DetailView
    {
        public string key { get; set; } = string.Empty;

        public string name { get; set; } = string.Empty;

        /// <summary>完整路徑（同名的軟體靠它分）</summary>
        public string path { get; set; } = string.Empty;

        /// <summary>它現在怎樣，與已執行多久、什麼時候停止</summary>
        public string state { get; set; } = string.Empty;

        public string state_ink { get; set; } = string.Empty;

        public bool state_bold { get; set; }

        /// <summary>HelixStudio 自己：沒有控制，寫一行為什麼</summary>
        public bool self { get; set; }

        public bool control { get; set; }

        /// <summary>專注開關開著</summary>
        public bool focused { get; set; }

        /// <summary>專注、結束那一行右邊的字；空的寫「—」</summary>
        public string focus_value { get; set; } = string.Empty;

        public string end_value { get; set; } = string.Empty;

        /// <summary>控制全部按不了：沒有系統管理員權限、已經停止</summary>
        public bool off { get; set; }

        /// <summary>近 10 分鐘：CPU、記憶體、下載、上傳</summary>
        public List<MetricRow> metrics { get; set; } = [];

        /// <summary>黑盒子幾筆、搜到的最新那幾筆、搜不到、複製過、搜尋時旁邊寫的「N 筆中 M 筆」</summary>
        public string box_count { get; set; } = string.Empty;

        public string box_text { get; set; } = string.Empty;

        public bool box_none { get; set; }

        public bool box_copied { get; set; }

        public bool box_counted { get; set; }

        public string box_count_text { get; set; } = string.Empty;

        public List<NetRow> net { get; set; } = [];

        public string net_count { get; set; } = string.Empty;

        public List<ModuleRow> modules { get; set; } = [];

        public string module_count { get; set; } = string.Empty;

        public bool module_none { get; set; }

        /// <summary>資訊：簽章者、版本、這一次啟動、開機自動執行</summary>
        public string signer { get; set; } = string.Empty;

        public string version { get; set; } = string.Empty;

        public string started { get; set; } = string.Empty;

        public List<StartupRow> startups { get; set; } = [];

        public bool startup_none { get; set; }
    }

    /// <summary>近 10 分鐘的一列</summary>
    public class MetricRow
    {
        public string label { get; set; } = string.Empty;

        /// <summary>量一次一點；量不到是空的。是那一刻抄下來的一份：量的那一條執行緒一直在加點、丟點，畫面畫線時不能跟它用同一份（2026-11-18 VM 實測：畫線時清單被改，Collection was modified）</summary>
        public List<double> values { get; set; } = [];

        /// <summary>線頂端代表的值：CPU 固定 100；0 是照這 10 分鐘最高的</summary>
        public double top_value { get; set; }

        /// <summary>現在、最高；量不到是空的（寫「—」）</summary>
        public string now { get; set; } = string.Empty;

        public string top { get; set; } = string.Empty;
    }

    /// <summary>網路的一列：連出去的位址、或開著等連入的本機位址</summary>
    public class NetRow
    {
        [StringLength(53)]
        public string addr { get; set; } = string.Empty;

        /// <summary>連出、等連入</summary>
        public string dir { get; set; } = string.Empty;

        public string down { get; set; } = string.Empty;

        public double? down_value { get; set; }

        public string up { get; set; } = string.Empty;

        public double? up_value { get; set; }
    }

    /// <summary>元件的一列：名稱，下一行完整路徑；版本</summary>
    public class ModuleRow
    {
        [StringLength(260)]
        public string name { get; set; } = string.Empty;

        [StringLength(32767)]
        public string path { get; set; } = string.Empty;

        public string ver { get; set; } = string.Empty;
    }

    /// <summary>資訊分頁的一個開機自動執行</summary>
    public class StartupRow
    {
        /// <summary>（已停用 · ）從哪裡、哪一個機碼或路徑</summary>
        public string text { get; set; } = string.Empty;

        /// <summary>按鈕上的字：停用、啟用；按下去是不是啟用</summary>
        public string button { get; set; } = string.Empty;

        public bool enable { get; set; }

        /// <summary>要系統管理員權限而沒有：按不了，旁邊寫為什麼</summary>
        public bool locked { get; set; }

        /// <summary>按下去時交回來</summary>
        public string location { get; set; } = string.Empty;
    }

    /// <summary>一個沒有回應的軟體（橫幅、右下角的提醒）</summary>
    public class HangView
    {
        public string key { get; set; } = string.Empty;

        public string name { get; set; } = string.Empty;

        /// <summary>名稱後面：沒有回應、等 N 支沒有回應</summary>
        public string tail { get; set; } = string.Empty;

        /// <summary>從幾點開始（HH:mm:ss）</summary>
        public string since_text { get; set; } = string.Empty;

        /// <summary>它還在動、它沒在動；沒在動時多一句專注幫不上</summary>
        public string word { get; set; } = string.Empty;

        public bool idle { get; set; }

        /// <summary>它這一刻的 CPU、磁碟寫入</summary>
        public string cpu { get; set; } = string.Empty;

        public string write { get; set; } = string.Empty;

        /// <summary>同一時間各項吃最多的是誰</summary>
        public string tops { get; set; } = string.Empty;

        /// <summary>右下角的提醒上的「同一時間吃最多」：只寫吃最多的那一支的 CPU 與上傳</summary>
        public string alert_tops { get; set; } = string.Empty;

        /// <summary>正在專注它</summary>
        public bool focused { get; set; }

        /// <summary>它就是使用者正在看的那一個，或 Windows 正在請勿打擾：右下角不跳</summary>
        public bool front { get; set; }

        /// <summary>專注時其他軟體讓出的（例：CPU、磁碟與記憶體）</summary>
        public string gives { get; set; } = string.Empty;
    }

    /// <summary>專注對話框</summary>
    public class DialogView
    {
        public string key { get; set; } = string.Empty;

        public string name { get; set; } = string.Empty;

        /// <summary>標題下那一句</summary>
        public string note { get; set; } = string.Empty;

        /// <summary>三個勾選與旁邊的說明（照詳細裡現在選的）</summary>
        public bool give_cpu { get; set; }

        public bool give_mem { get; set; }

        public bool give_net { get; set; }

        public string cpu_help { get; set; } = string.Empty;

        public string mem_help { get; set; } = string.Empty;

        public string net_help { get; set; } = string.Empty;

        /// <summary>詳細展開著</summary>
        public bool detail_open { get; set; }

        /// <summary>詳細裡每一項</summary>
        public string up_label { get; set; } = string.Empty;

        public string up { get; set; } = string.Empty;

        public string down { get; set; } = string.Empty;

        /// <summary>其他軟體可以選的階：只有比專注的那一支低的</summary>
        public List<string> down_levels { get; set; } = [];

        public bool cpu_on { get; set; }

        public string cpu_cap { get; set; } = string.Empty;

        public bool net_on { get; set; }

        public string net_mode { get; set; } = string.Empty;

        public bool net_limit_on { get; set; }

        public string net_limit { get; set; } = string.Empty;

        /// <summary>排除項目的下拉：收著寫的字、開著沒有、下面打的字、清單、還有幾支、找到的為什麼不在清單、沒有符合</summary>
        public string free_text { get; set; } = string.Empty;

        public bool adding { get; set; }

        public string add_query { get; set; } = string.Empty;

        public List<ExcludeRow> adds { get; set; } = [];

        public bool add_more { get; set; }

        public string add_more_text { get; set; } = string.Empty;

        public List<string> add_why { get; set; } = [];

        public bool add_none { get; set; }

        /// <summary>填的值不合理的原因；空的不出現</summary>
        public string fault { get; set; } = string.Empty;

        /// <summary>按「專注」時寫進日誌的那一句</summary>
        public string summary { get; set; } = string.Empty;
    }

    /// <summary>排除項目清單的一列：名稱，下一行路徑；勾了就是排除</summary>
    public class ExcludeRow
    {
        public string key { get; set; } = string.Empty;

        public string name { get; set; } = string.Empty;

        [StringLength(32767)]
        public string path { get; set; } = string.Empty;

        public bool on { get; set; }
    }

    /// <summary>做一件事的結果</summary>
    public class Answer
    {
        /// <summary>success、error</summary>
        public string kind { get; set; } = string.Empty;

        public string message { get; set; } = string.Empty;
    }

    #endregion
}
