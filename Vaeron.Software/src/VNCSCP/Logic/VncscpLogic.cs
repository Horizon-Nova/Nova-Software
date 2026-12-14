using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using HelixStudio.Contract;
using Models.HelixStudio;
using VNCSCP.Core;
using VNCSCP.Store;

namespace VNCSCP.Logic;

/// <summary>VNCSCP 的邏輯：使用者的一個動作一支方法，查、做、寫回依序寫在裡面</summary>
/// <remarks>
/// 查與寫、讀本機的來源交給 VncscpStore；連機台交給 Core.Rfb；封存的月份交給平台的封存；自己不碰資料庫也不碰畫面。
/// 篩選、計數、先後、每一格的字、能不能按、檢查打的字、機台上的檔案跟本機比、狀態、沒成功的原因、勾了幾台、不能送的原因、上次送的那一批、送完的結果、送之前要建的資料夾都是 vw_vncscp 算好的；
/// 這裡只照 type 挑列、攤成畫面要的形狀，與算出要新增的那幾列。畫面上的值照 <see cref="Ask"/> 交給 vw_vncscp。
/// 只有正在送或測的那一件不在資料庫裡：進度跟著 Rfb 每送一塊的回報走，寫在那一台的 <see cref="Live"/> 上；那一台開始寫一列 start、結束寫一列 send／test，之後照 vw_vncscp。
/// 寫入的動作都回 <see cref="Answer"/>，畫面接著再要一次 <see cref="Main"/>。
/// </remarks>
public class VncscpLogic(VncscpStore store, ISecrets secrets, IArchiveReader archive)
{
    #region 這一頁正在做的事

    /// <summary>勾了的每一台的編號（含被搜尋藏起來的）；查的時候交給 vw_vncscp</summary>
    private readonly HashSet<int> picked = [];

    /// <summary>正在送或測的每一台：開始時放進來、那一台結束時拿掉；主畫面照編號掛在那一台上</summary>
    private readonly Dictionary<int, Live> running = [];

    /// <summary>這一批：正在做什麼、哪一批、送的時候的總進度</summary>
    private readonly Batch batch = new();

    /// <summary>正在看的來源資料夾與它的監看；沒在看是 null</summary>
    private string? watched;

    private IDisposable? watching;

    /// <summary>來源資料夾有變動、還沒重讀：1；同一陣變動只叫畫面一次</summary>
    private int dirty;

    /// <summary>機台上的資料夾：正在看哪一台、哪一個資料夾、讀到哪一步、讀到的每一項與開著的那一條連線；還沒看過是 null</summary>
    private Peek? peek;

    #endregion

    #region 主畫面

    /// <summary>這一頁顯示出來、搜尋、改日期範圍、勾、寫完之後：現在的來源與它的每一個檔、搜得到的機台、符合搜尋與日期的送出與測試（日期範圍涵蓋到封存過的月份就連封存檔一起讀），與跟著正在跑的那一件走的值</summary>
    /// <remarks>畫面上打的（搜尋字、日期框、新增機台那一列打的字與結果、顯示密碼、正在編輯或要移除的是哪一台）照畫面上那一份帶回去，其他都是這一刻 vw_vncscp 的樣子。</remarks>
    /// <param name="shown">畫面上現在的那一份；第一次打開是 null</param>
    public Board Main(Board? shown)
    {
        // 畫面上打的：第一次打開都是空的
        var typed = shown ?? new Board();

        // 日期框的字：看得懂才拿來篩，看不懂的那一邊先不篩（框線轉紅、原因由表格的工具列寫）
        DateOnly? start = DateOnly.TryParseExact(typed.from_text.Trim(), Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ? from : null;
        DateOnly? end = DateOnly.TryParseExact(typed.to_text.Trim(), Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) ? to : null;

        // 日期範圍涵蓋到的封存月份：讀得到的檔讀出來交給資料庫，讀不到的月份照實寫
        var archived = archive.Read(Records, start, end);

        // 畫面上的值交給 vw_vncscp，查這一頁的每一列
        var rows = store.QueryItems(new Ask
        {
            picked = [.. picked],
            query = typed.query,
            word = typed.log_query,
            from = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            pick = typed.pick_id,
            path = typed.path_typed,
            path_machine = typed.path_edit_id,
            browse = peek?.Json(typed.browse_adding, typed.browse_name, typed.browse_tried),
            mode = batch.mode,
            running = [.. running.Keys],
            run = batch.run,
            open = typed.add_open,
            removing = typed.remove_id > 0,
        }, archived);
        var source = rows.Single(row => row.type == "source");
        var summary = rows.Single(row => row.type == "summary");
        var locked = batch.mode.Length > 0;

        // 右邊選到的那一筆（vw_vncscp 挑好的）、它的可能原因與每一個檔
        var pick = rows
            .Where(row => row.type == "pick")
            .Select(row => new PickView
            {
                id = row.id ?? 0,
                none = false,
                result_text = $"{row.note_text}",
                result_ink = row.result_ink,
                at_text = $"{row.at_text}",
                machine_text = $"{row.machine_text}",
                action_text = $"{row.action_text}",
                what_text = $"{row.what_text}",
                took_text = $"{row.took_text}",
                reply_text = $"{row.reply_text}",
                reply_from = $"{row.reply_from}",
                from_on = row.from_on == true,
                causes = [.. rows.Where(one => one.type == "cause").Select(one => new CauseRow
                {
                    n = $"{one.id}",
                    text = $"{one.cause_text}",
                    look_on = one.look_on == true,
                    look_path = $"{one.look_path}",
                    look_machine = one.machine_id ?? 0,
                    look_title = $"{one.title}",
                })],
                no_causes = row.no_causes == true,
                file_sum = $"{row.file_sum}",
                copy_text = $"{row.event_copy}",
                copied = typed.copied && typed.pick_id == row.id,
                files = [.. rows.Where(one => one.type == "arrival").Select(one => new ArrivalRow
                {
                    id = one.id ?? 0,
                    file_label = $"{one.file_label}",
                    file_name = $"{one.file_name}",
                    size_text = $"{one.size_text}",
                    size_sort = one.size_sort ?? 0,
                    state_text = $"{one.state_text}",
                    state_sort = one.state_sort ?? 0,
                    state_ink = one.state_ink,
                })],
            })
            .DefaultIfEmpty(new PickView())
            .First();

        // 機台上的資料夾：正在看的那一個、位置的每一段、裡面的每一項、沒成功的可能原因；按不按得下去 vw_vncscp 照讀到哪一步、那一台在不在跑寫好
        var view = rows
            .Where(row => row.type == "browse")
            .Select(row => new BrowseView
            {
                on = true,
                machine_id = row.id ?? 0,
                title = $"{row.title}",
                address = $"{row.address}",
                here = $"{row.here}",
                crumbs = [.. rows.Where(one => one.type == "crumb").Select(one => new CrumbRow { text = $"{one.entry_name}", dir = $"{one.here}", here = one.same_path == true, away = one.away == true, mono = one.mono == true })],
                note = $"{row.browse_note}",
                note_on = row.browse_note is { Length: > 0 },
                note_bad = row.browse_bad == true,
                fault_on = row.fault_title is { Length: > 0 },
                fault_title = $"{row.fault_title}",
                reply_text = $"{row.reply_text}",
                reply_from = $"{row.reply_from}",
                causes = [.. rows.Where(one => one.type == "reason").Select(one => new CauseRow { n = $"{one.id}", text = $"{one.cause_text}" })],
                adding = typed.browse_adding,
                name_line = $"{row.name_line}",
                name_bad = row.name_bad == true,
                entries = [.. rows.Where(one => one.type == "entry").Select(one => new EntryRow
                {
                    id = one.id ?? 0,
                    name = $"{one.entry_name}",
                    entry_tip = $"{one.entry_tip}",
                    kind_text = $"{one.kind_text}",
                    kind_sort = one.kind_sort ?? 0,
                    size_text = one.size_text,
                    size_sort = one.size_sort,
                    mtime_text = one.mtime_text,
                    mtime_sort = one.mtime_sort,
                    go = one.here,
                })],
                none_text = $"{row.browse_none}",
                reload_off = row.reload_off == true,
                new_off = row.new_off == true,
                use_off = row.use_off == true,
                count_text = $"{row.count_text}",
            })
            .DefaultIfEmpty(new BrowseView { adding = typed.browse_adding })
            .First();

        // 正在跑的那一批那一行：完成幾台、送了多少由 vw_vncscp 算，還在送的那幾台由 Batch 照進度加上去
        batch.head = $"{summary.run_text}";
        batch.done = summary.run_done ?? 0;
        batch.total_kb = $"{summary.run_total_kb}";
        batch.at = $"{summary.run_at}";

        // 畫面綁的還是同一個 Batch：值換了要它重讀那一行，不然停在上一次的字
        batch.Refresh();

        return new Board
        {
            // 畫面上打的，照原樣帶回去
            query = typed.query,
            log_query = typed.log_query,
            from_text = typed.from_text,
            to_text = typed.to_text,
            add = typed.add,
            add_answer = typed.add_answer,
            lower = typed.lower,
            pick_id = typed.pick_id,
            copied = typed.copied,
            path_edit_id = typed.path_edit_id,
            path_typed = typed.path_typed,
            path_editing = typed.path_editing,
            browse_adding = typed.browse_adding,
            browse_name = typed.browse_name,
            browse_tried = typed.browse_tried,
            show_password = typed.show_password,
            add_open = typed.add_open,
            edit_id = typed.edit_id,
            edit_title = typed.edit_title,
            remove_id = typed.remove_id,
            remove_title = typed.remove_title,

            // 來源
            folder_text = $"{source.folder_text}",
            source_text = $"{source.source_text}",
            file_count = source.file_count ?? 0,
            source_free = batch.mode != "send",
            files = [.. rows.Where(row => row.type == "file").Select(row => new FileRow
            {
                id = row.id ?? 0,
                file_label = $"{row.file_label}",
                file_name = $"{row.file_name}",
                size_text = $"{row.size_text}",
                size_sort = row.size_sort ?? 0,
                mtime_text = $"{row.mtime_text}",
                mtime_sort = row.mtime_sort,
            })],

            // 機台：正在跑的掛上那一件
            machines = [.. rows.Where(row => row.type == "machine").Select(row => new MachineRow
            {
                id = row.id ?? 0,
                name = row.name,
                title = $"{row.title}",
                address = $"{row.address}",
                addr_sort = $"{row.addr_sort}",
                remote_path = $"{row.remote_path}",
                path_bad = row.path_bad == true,
                path_title = $"{row.path_title}",
                copy_text = $"{row.copy_text}",
                copy_title = $"{row.copy_title}",
                copy_sort = row.copy_sort,
                copy_ink = row.copy_ink,
                state_text = $"{row.state_text}",
                state_title = $"{row.state_title}",
                state_ink = row.state_ink,
                state_sort = row.state_sort,
                stop_title = $"{row.stop_title}",
                picked = row.picked == true,
                live = running.GetValueOrDefault(row.id ?? 0),
            })],
            machine_count = summary.machine_count ?? 0,
            has_machines = summary.has_machines == true,
            no_machines = summary.no_machines == true,
            last_count = summary.last_count ?? 0,
            last_title = $"{summary.last_title}",
            has_last = summary.has_last == true,
            checked_count = summary.checked_count ?? 0,
            hidden_count = summary.hidden_count ?? 0,
            hidden_on = summary.hidden_on == true,

            // 只勾了一台：工具列多「編輯…」「移除」（問要不要移除的時候不寫）
            one_id = summary.one_id ?? 0,
            one_on = summary.one_on == true,
            remove_on = typed.remove_id > 0,

            // 最近送出與測試：符合搜尋與日期的每一筆，清單上選到的是右邊那一筆
            log = [.. rows.Where(row => row.type == "event").Select(row => new LogRow
            {
                id = row.id ?? 0,
                at_text = $"{row.at_text}",
                at_sort = row.at_sort,
                machine_title = $"{row.machine_title}",
                action_text = $"{row.action_text}",
                what_text = $"{row.what_text}",
                took_text = $"{row.took_text}",
                took_sort = row.took_sort ?? 0,
                note_text = $"{row.note_text}",
                note_ink = row.note_ink,
            })],
            log_count = summary.log_count ?? 0,
            pick_row = rows.Where(row => row.type == "pick").Select(row => new LogRow
            {
                id = row.id ?? 0,
                at_text = $"{row.at_text}",
                at_sort = row.at_sort,
                machine_title = $"{row.machine_title}",
                action_text = $"{row.action_text}",
                what_text = $"{row.what_text}",
                took_text = $"{row.took_text}",
                took_sort = row.took_sort ?? 0,
                note_text = $"{row.note_text}",
                note_ink = row.note_ink,
            }).FirstOrDefault(),
            pick = pick,
            path_note = $"{summary.path_note}",
            path_note_bad = summary.path_bad == true,
            path_note_on = (typed.path_editing > 0 || summary.path_bad == true) && !locked,
            browse = view,
            lower_log = typed.lower is not ("files" or "browse"),
            lower_files = typed.lower == "files",
            lower_browse = typed.lower == "browse",
            archive = archived,
            none_text = $"{summary.none_text}",

            // 跟著正在跑的那一件走的值
            batch = batch,
            locked = locked,
            free = !locked,
            sending = batch.mode == "send",
            idle = batch.mode != "send",
            testing = batch.mode == "test",
            any_running = running.Count > 0,
            can_test = summary.can_test == true,
            can_send = summary.can_send == true,

            // 送出鈕前面那一句：不能送的原因，不然是上一次送完的結果
            send_note = $"{summary.send_note}",
            send_danger = summary.send_danger == true,

            // 新增機台那一列
            edit_on = typed.edit_id > 0,
            add_closed = summary.add_closed == true,
            first_use = summary.first_use == true,
        };
    }

    /// <summary>勾或取消一台、按全選：看得到的那幾台照表格寫回的勾記下來；被搜尋藏起來的不動</summary>
    /// <param name="shown">看得到的每一台，勾已經是表格寫回的</param>
    public Answer Check(IReadOnlyList<MachineRow> shown)
    {
        // 看得到的每一台照表格寫回的勾記下來（正在跑的時候表格的勾選框按不下去）
        foreach (var row in shown)
        {
            if (row.picked) picked.Add(row.id);
            else picked.Remove(row.id);
        }

        return new Answer { kind = "success" };
    }

    /// <summary>改勾上次送的：只勾上次送的那一批（畫面先清掉搜尋）</summary>
    public Answer CheckLast()
    {
        // 上次送的那一批，vw_vncscp 的 summary 列帶著
        var summary = store.QueryItem(new Ask { picked = [.. picked], ids = [], mode = batch.mode }).Single(row => row.type == "summary");

        // 改不了的原因：正在送或測
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: "正在送出或測試連線"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 只勾上次送的那幾台
        if (faults.Count == 0)
        {
            picked.Clear();
            picked.UnionWith(summary.last_ids ?? []);
        }

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"{summary.last_title}" })
            .First();
    }

    #endregion

    #region 來源

    /// <summary>打開這一頁、選資料夾、選檔案、來源資料夾有變動、送之前：讀一次來源，讀到的每一個檔寫成一列；選了資料夾就看它的變動</summary>
    /// <remarks>again 照現在的來源再讀一次：上次是資料夾讀那個資料夾，上次是挑的檔就再讀那幾個檔；從來沒選過就不讀。folder、files 是選的那一個資料夾、挑的那幾個檔；對話框按了取消是空的，就不讀、來源不換。
    /// 讀到的大小、修改時間寫進資料庫，跟機台那份比、寫成字、排先後都是 vw_vncscp 的事。</remarks>
    /// <param name="kind">again（再讀一次現在的來源）、folder（選了資料夾）、files（挑了檔案）</param>
    /// <param name="chosen">選的資料夾（folder 取第一個）或挑的每一個檔；again 是空的</param>
    /// <param name="changed">來源資料夾有變動時叫它（在系統的執行緒上）；同一陣變動在重讀之前只叫一次</param>
    public Answer Scan(string kind, IReadOnlyList<string> chosen, Action changed)
    {
        // 現在的來源：最後一次讀的資料夾與它的每一個檔
        var now = store.QueryItem(new Ask { picked = [.. picked], ids = [] });
        var held = now.Single(row => row.type == "source");
        Interlocked.Exchange(ref dirty, 0);

        // 這一次讀哪裡：再讀一次照現在的來源，選了就是選的
        var where = kind == "again" ? held.local_path : kind == "folder" && chosen.Count > 0 ? chosen[0].TrimEnd('\\') + "\\" : null;
        IReadOnlyList<string> list = kind == "again" && where is null ? [.. now.Where(row => row.type == "file").Select(row => $"{row.local_path}")] : kind == "files" ? chosen : [];

        // 讀一次；從來沒選過來源就沒有東西可讀
        var read = store.ReadSourceList(where, list);
        List<vncscp> scans = where is not null || list.Count > 0 ? [new vncscp { type = "scan", folder = where }] : [];

        // 記下這一次讀，再記下讀到的每一個檔
        store.InsertVncscpList(scans);
        store.InsertVncscpList([.. scans.SelectMany(scan => read.Select(one => new vncscp
        {
            type = "file",
            scan_id = scan.id,
            local_path = one.local_path,
            relative = one.relative,
            bytes = one.bytes,
            mtime = one.mtime,
        }))]);

        // 換了資料夾就換一個看：裡面有變動先記下，重讀之前同一陣變動只叫一次
        if (scans.Count > 0 && (where != watched || watching is null))
        {
            watching?.Dispose();
            watching = where is null ? null : store.WatchSource(where, () =>
            {
                if (Interlocked.Exchange(ref dirty, 1) == 0) changed();
            });
            watched = where;
        }

        return new Answer { kind = "success", message = $"{read.Count}" };
    }

    /// <summary>離開這一頁：不再看來源資料夾的變動；送到一半的照樣送完、照樣記下來</summary>
    public Answer Leave()
    {
        // 不再看來源資料夾，關掉瀏覽的那一條連線
        watching?.Dispose();
        watching = null;
        watched = null;
        peek?.Drop();

        return new Answer { kind = "success" };
    }

    #endregion

    #region 送出與測試

    /// <summary>送到勾選的機台：每台送到自己的遠端路徑、一台一條連線同時送；每台開始寫一列 start，結束寫一列 send</summary>
    /// <remarks>送的是現在的來源（畫面在送之前先讀過一次）。勾的有一台沒填遠端路徑、還沒選來源就不送（原因 vw_vncscp 寫好）。
    /// 連不上（等 Windows 回報）、被拒、送到一半斷掉，照 Rfb 給的事實寫進那一台；按了那一台的取消是 cancelled、全部取消是 stopped，送到多少照實記下；其他台照送。
    /// UltraVNC 收檔沒有冪等的認法（同一個檔再送一次就是再寫一次），所以沒寫完的那一台不自動重送，由使用者看了結果再按一次。</remarks>
    /// <param name="changed">開始時與每一台結束時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Send(Action changed)
    {
        // 勾的每一台（不管搜尋）現在的樣子、送到哪裡、要先建的資料夾，現在的來源與不能送的原因
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [.. picked], mode = batch.mode });
        var source = rows.Single(row => row.type == "source");
        var summary = rows.Single(row => row.type == "summary");
        var files = rows.Where(row => row.type == "file").Select(row => ($"{row.local_path}", $"{row.file_name}")).ToList();

        // 送不成的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: "正在送出或測試連線"),
                (Fault: $"{summary.why_text}".Length > 0, Text: $"{summary.why_text}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 每台一件，先記下開始送（同一批同一台只能開始一次）
        var group = Guid.NewGuid();
        var jobs = rows
            .Where(row => row.type == "machine" && faults.Count == 0)
            .Select(row => (Machine: row, Live: new Live { mode = "send", started = DateTime.UtcNow, total = source.file_bytes ?? 0 }))
            .ToList();

        store.InsertVncscpList([.. jobs.Select(job => new vncscp { type = "start", batch = group, machine_id = job.Machine.id, bytes = source.file_bytes })]);

        // 掛上正在跑的那一件；送的那一台不再開著瀏覽的那一條連線（同一台同時只用一條）
        jobs.ForEach(job => running[job.Machine.id ?? 0] = job.Live);

        if (peek is not null && running.ContainsKey(peek.machine)) peek.Drop();

        if (jobs.Count > 0)
        {
            batch.mode = "send";
            batch.run = group;
            batch.lives = [.. jobs.Select(job => job.Live)];
            batch.Refresh();
        }

        changed();

        // 同時送：一台一條連線；每台結束就寫下結果
        await Task.WhenAll(jobs.Select(async job =>
        {
            using var session = new Rfb.Session();
            var (outcome, step, detail, reply) = ("ok", (string?)null, (string?)null, (string?)null);
            var puts = new List<Rfb.Put>();

            // 用保險箱裡的密碼登入、打開檔案傳輸，送到這台的遠端路徑；每送到一個千分點更新一次進度，每個檔結束記下它送到沒有（建不出的跳過、其他照送，送到一半的也記）
            try
            {
                await Rfb.Login(session, $"{job.Machine.ip}", job.Machine.port ?? 0, secrets.Secret($"machine:{job.Machine.id}"), job.Live.Refresh, job.Live.cut.Token);
                job.Live.connected_ms = session.ConnectedMs;
                await Rfb.Open(session, job.Live.cut.Token);
                job.Live.phase = "send";
                job.Live.Refresh();
                await Rfb.Send(session, files, $"{job.Machine.send_root}", job.Machine.send_dirs ?? [], sent =>
                {
                    var mark = job.Live.total == 0 ? 1000 : sent * 1000 / job.Live.total;
                    var moved = mark != job.Live.step;
                    job.Live.sent = sent;
                    job.Live.step = mark;
                    if (moved) batch.Refresh();
                    if (moved) job.Live.Refresh();
                }, puts.Add, job.Live.cut.Token);
            }
            catch (OperationCanceledException)
            {
                outcome = job.Live.cancel;
            }
            catch (Rfb.Fault fault)
            {
                (outcome, step, detail, reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            }
            catch (Exception error)
            {
                // 其他錯（例：讀不到本機的檔、保險箱解不開）：照原文記進這一台的結果，最近送出與測試、日誌都查得到
                (outcome, step, detail, reply) = ("error", null, error.Message, error.Message);
            }

            // 寫下這一台送完的那一列與每一個試過的檔（最近送出與測試照它列，這一台現在的樣子也照它算）
            store.InsertVncscpList([new vncscp
            {
                type = "send",
                machine_id = job.Machine.id,
                batch = group,
                scan_id = source.id,
                remote_path = job.Machine.remote_path,
                ip = job.Machine.ip,
                port = job.Machine.port,
                started_at = job.Live.started,
                connected_ms = job.Live.connected_ms,
                sent_bytes = job.Live.sent,
                outcome = outcome,
                step = step,
                detail = detail,
                reply = reply,
            }, .. puts.Select(one => new vncscp
            {
                type = "put",
                machine_id = job.Machine.id,
                batch = group,
                relative = one.Relative,
                bytes = one.Bytes,
                sent_bytes = one.Sent,
                outcome = one.Outcome,
                reply = one.Reply,
            })]);

            // 拿掉正在跑的那一件
            job.Live.end = outcome == "ok" ? "ok" : outcome is "cancelled" or "stopped" ? "stop" : "fail";
            job.Live.cut.Dispose();
            running.Remove(job.Machine.id ?? 0);
            batch.Refresh();
            changed();
        }));

        // 一批結束：這一次真的開始了才收掉正在做的事（正在跑別的那一批時這一次什麼都沒做）
        if (jobs.Count > 0)
        {
            batch.mode = string.Empty;
            batch.run = null;
            batch.Refresh();
        }

        // 這一批的結果：vw_vncscp 的 summary 列帶著；沒全部成功時，每一台沒成功的事實記進日誌
        var after = store.QueryItem(new Ask { picked = [.. picked], ids = [] }).Single(row => row.type == "summary");

        return faults
            .Take(1)
            .Select(_ => new Answer { kind = "error", message = string.Join("；", faults), reason = string.Join("；", faults) })
            .DefaultIfEmpty(after.batch_ok == true
                ? new Answer { kind = "success", message = $"{after.batch_text}" }
                : new Answer { kind = "error", message = $"{after.batch_text}", reason = $"{after.batch_log}" })
            .First();
    }

    /// <summary>測試連線：勾選的每台連一次、登入一次，記下花了幾毫秒；每台開始寫一列 start，結束寫一列 test</summary>
    /// <param name="changed">開始時與每一台結束時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Test(Action changed)
    {
        // 勾的每一台（不管搜尋）現在的樣子
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [.. picked], mode = batch.mode });
        var summary = rows.Single(row => row.type == "summary");

        // 測不成的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: "正在送出或測試連線"),
                (Fault: summary.checked_count == 0, Text: "還沒勾機台"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 每台一件，先記下開始測
        var group = Guid.NewGuid();
        var jobs = rows
            .Where(row => row.type == "machine" && faults.Count == 0)
            .Select(row => (Machine: row, Live: new Live { mode = "test", started = DateTime.UtcNow }))
            .ToList();

        store.InsertVncscpList([.. jobs.Select(job => new vncscp { type = "start", batch = group, machine_id = job.Machine.id })]);

        // 掛上正在跑的那一件；測的那一台不再開著瀏覽的那一條連線（同一台同時只用一條）
        jobs.ForEach(job => running[job.Machine.id ?? 0] = job.Live);

        if (peek is not null && running.ContainsKey(peek.machine)) peek.Drop();

        if (jobs.Count > 0)
        {
            batch.mode = "test";
            batch.run = group;
            batch.lives = [.. jobs.Select(job => job.Live)];
            batch.Refresh();
        }

        changed();

        // 同時連：登入成功就斷開
        await Task.WhenAll(jobs.Select(async job =>
        {
            using var session = new Rfb.Session();
            var (outcome, step, detail, reply) = ("ok", (string?)null, (string?)null, (string?)null);

            // 用保險箱裡的密碼登入；每走完一步更新一次
            try
            {
                await Rfb.Login(session, $"{job.Machine.ip}", job.Machine.port ?? 0, secrets.Secret($"machine:{job.Machine.id}"), job.Live.Refresh, job.Live.cut.Token);
                job.Live.connected_ms = session.ConnectedMs;
            }
            catch (OperationCanceledException)
            {
                outcome = job.Live.cancel;
            }
            catch (Rfb.Fault fault)
            {
                (outcome, step, detail, reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            }
            catch (Exception error)
            {
                // 其他錯（例：保險箱解不開）：照原文記進這一台的結果，最近送出與測試、日誌都查得到
                (outcome, step, detail, reply) = ("error", null, error.Message, error.Message);
            }

            // 寫下這一台測完的那一列（最近送出與測試照它列，這一台現在的樣子也照它算）
            store.InsertVncscpList([new vncscp
            {
                type = "test",
                machine_id = job.Machine.id,
                batch = group,
                ip = job.Machine.ip,
                port = job.Machine.port,
                started_at = job.Live.started,
                connected_ms = job.Live.connected_ms,
                outcome = outcome,
                step = step,
                detail = detail,
                reply = reply,
            }]);

            // 拿掉正在跑的那一件
            job.Live.end = outcome == "ok" ? "ok" : outcome is "cancelled" or "stopped" ? "stop" : "fail";
            job.Live.cut.Dispose();
            running.Remove(job.Machine.id ?? 0);
            batch.Refresh();
            changed();
        }));

        // 一批結束：這一次真的開始了才收掉正在做的事
        if (jobs.Count > 0)
        {
            batch.mode = string.Empty;
            batch.run = null;
            batch.Refresh();
        }

        // 這一批的結果；沒全部成功時，每一台沒成功的事實記進日誌
        var after = store.QueryItem(new Ask { picked = [.. picked], ids = [] }).Single(row => row.type == "summary");

        return faults
            .Take(1)
            .Select(_ => new Answer { kind = "error", message = string.Join("；", faults), reason = string.Join("；", faults) })
            .DefaultIfEmpty(after.batch_ok == true
                ? new Answer { kind = "success", message = $"{after.batch_text}" }
                : new Answer { kind = "error", message = $"{after.batch_text}", reason = $"{after.batch_log}" })
            .First();
    }

    /// <summary>取消：給了編號只停那一台、其他照送（記成 cancelled）；給 0 全部停下（記成 stopped）；每一台照它停在哪裡寫下結束（送了多少、等了多久由 vw_vncscp 寫）</summary>
    /// <param name="id">只停的那一台；0 是全部；-1 是沒有對著哪一台</param>
    public Answer Cancel(int id)
    {
        // 要停的那幾台：還在跑的
        List<Live> stopping = id == 0 ? [.. running.Values] : running.TryGetValue(id, out var one) ? [one] : [];

        // 停不了的原因
        var faults = new[]
            {
                (Fault: stopping.Count == 0, Text: "這一台已經結束了"),
            }
            .Where(fault => fault.Fault)
            .Select(fault => fault.Text)
            .ToList();

        // 記下怎麼取消的，再關掉它的連線
        stopping.ForEach(live =>
        {
            live.cancel = id == 0 ? "stopped" : "cancelled";
            live.cut.Cancel();
        });

        return faults
            .Take(1)
            .Select(text => new Answer { kind = "error", message = text })
            .DefaultIfEmpty(new Answer { kind = "success" })
            .First();
    }

    #endregion

    #region 機台上的資料夾

    /// <summary>瀏覽一台機台上的資料夾（瀏覽…、點分頁、位置的一段、清單上的資料夾或磁碟、重新整理、看機台上的這個資料夾）：用那一台的 UltraVNC 檔案傳輸列出來</summary>
    /// <remarks>同一台一直用同一條連線：第一次連上、登入、打開檔案傳輸（連線中），之後換資料夾只再讀一次（讀取中）；換了一台、離開這一頁、那一台開始送或測，就關掉那一條。
    /// 列不出（UltraVNC 回讀不到）連線留著；連不上、斷線、密碼不對就關掉，重新整理時再連。讀到的每一項交給 vw_vncscp 排先後、寫成字。</remarks>
    /// <param name="id">那一台的編號；0 是正在看的那一台</param>
    /// <param name="dir">要看的資料夾（以 \ 結尾，空字串是磁碟清單）；null 是從那一台現在的遠端路徑開始，沒填或寫法不對就從磁碟清單開始</param>
    /// <param name="changed">開始連線、開始讀取時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Browse(int id, string? dir, Action changed)
    {
        // 哪一台：給了就是它，沒給是正在看的那一台；還沒看過是第一台勾選的（沒勾就第一台，vw_vncscp 寫好的）
        var first = id > 0 || peek is not null ? 0 : store.QueryItem(new Ask { picked = [.. picked], ids = [] }).Single(row => row.type == "summary").browse_first ?? 0;
        var which = id > 0 ? id : peek?.machine ?? first;

        // 那一台現在的樣子：連哪裡、從哪一個資料夾開始（vw_vncscp 寫好的）
        var held = store.QueryItem(new Ask { picked = [.. picked], ids = [which] }).Where(row => row.type == "machine").ToList();

        // 看不了的原因
        var faults = new[]
            {
                (Fault: held.Count == 0, Text: "找不到這一台，可能已經移除了"),
                (Fault: running.ContainsKey(which), Text: "這一台正在送出或測試連線，完成或取消後才能瀏覽"),
                (Fault: peek?.machine == which && peek.phase is "connect" or "list", Text: "正在讀取，等它讀完"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 換了一台：關掉前一台的那一條連線；要看的資料夾
        var machine = held[0];
        if (peek is not null && peek.machine != which) peek.Drop();
        peek = peek?.machine == which ? peek : new Peek { machine = which };
        var now = peek;
        now.dir = dir ?? $"{machine.start_dir}";
        now.phase = now.session is null ? "connect" : "list";
        (now.outcome, now.step, now.detail, now.reply, now.made) = (null, null, null, null, string.Empty);
        now.entries = [];
        changed();

        // 連上、登入、打開檔案傳輸（還沒開著時），讀那一個資料夾；連不上、斷線、密碼不對就關掉那一條
        try
        {
            if (now.session is null)
            {
                var session = new Rfb.Session();
                now.session = session;
                await Rfb.Login(session, $"{machine.ip}", machine.port ?? 0, secrets.Secret($"machine:{which}"), () => { }, now.cut.Token);
                await Rfb.Open(session, now.cut.Token);
                now.phase = "list";
                changed();
            }

            now.entries = await Rfb.List(now.session, now.dir, now.cut.Token);
            now.phase = "ready";
        }
        catch (OperationCanceledException)
        {
            now.phase = string.Empty;
        }
        catch (Rfb.Fault fault)
        {
            (now.phase, now.outcome, now.step, now.detail, now.reply) = ("fail", fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            if (fault.Outcome != "list") now.Drop();
        }
        catch (Exception error)
        {
            // 其他錯（例：保險箱解不開）：照原文寫在橫幅、記進日誌
            (now.phase, now.outcome, now.step, now.detail, now.reply) = ("fail", "error", null, error.Message, error.Message);
            now.Drop();
        }

        // 看不了的事實（哪一台、哪一個資料夾、機台回了什麼），vw_vncscp 寫好的
        var said = now.phase == "ready" ? null : store.QueryItem(new Ask { picked = [.. picked], ids = [], browse = now.Json(false, string.Empty, false) }).FirstOrDefault(row => row.type == "browse");

        return now.phase == "ready"
            ? new Answer { kind = "success", message = $"{now.entries.Count}" }
            : new Answer { kind = "error", message = $"{now.outcome}", reason = $"{said?.browse_log}" };
    }

    /// <summary>新增資料夾：名稱檢查過（vw_vncscp 照讀到的每一項查）才請機台建；建好直接進到那個資料夾；機台建不出就照實寫收到的回覆</summary>
    /// <param name="name">打的名稱</param>
    /// <param name="changed">開始讀取時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> MakeDir(string name, Action changed)
    {
        // 這個名稱能不能建
        var look = store.QueryItem(new Ask { picked = [.. picked], ids = [], browse = peek?.Json(true, name, true), mode = batch.mode, running = [.. running.Keys] }).FirstOrDefault(row => row.type == "browse");

        // 建不成的原因
        var faults = new[]
            {
                (Fault: peek?.phase != "ready" || peek.session is null, Text: "還沒讀到這個資料夾"),
                (Fault: look?.name_fault is { Length: > 0 }, Text: $"{look?.name_fault}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 請機台建；建不出照實記下它回的（UltraVNC 只回建不出，連線留著；其他錯關掉那一條）
        var now = peek!;
        var made = name.Trim();

        try
        {
            await Rfb.MakeDir(now.session!, now.dir + made, now.cut.Token);
        }
        catch (Rfb.Fault fault)
        {
            (now.phase, now.outcome, now.step, now.detail, now.reply, now.made) = ("fail", fault.Outcome, fault.Step, fault.Detail, fault.Reply, made);
            if (fault.Outcome != "mkdir") now.Drop();

            var said = store.QueryItem(new Ask { picked = [.. picked], ids = [], browse = now.Json(false, string.Empty, false) }).FirstOrDefault(row => row.type == "browse");

            return new Answer { kind = "error", message = fault.Outcome, reason = $"{said?.browse_log}" };
        }

        // 建好了：進到那個資料夾，用同一條連線讀它
        now.dir = now.dir + made + "\\";
        now.phase = "list";
        now.entries = [];
        changed();

        try
        {
            now.entries = await Rfb.List(now.session!, now.dir, now.cut.Token);
            now.phase = "ready";
        }
        catch (OperationCanceledException)
        {
            now.phase = string.Empty;
        }
        catch (Rfb.Fault fault)
        {
            (now.phase, now.outcome, now.step, now.detail, now.reply) = ("fail", fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            if (fault.Outcome != "list") now.Drop();
        }

        // 讀不到的事實，vw_vncscp 寫好的
        var read = now.phase == "ready" ? null : store.QueryItem(new Ask { picked = [.. picked], ids = [], browse = now.Json(false, string.Empty, false) }).FirstOrDefault(row => row.type == "browse");

        return now.phase == "ready"
            ? new Answer { kind = "success", message = $"{now.entries.Count}" }
            : new Answer { kind = "error", message = $"{now.outcome}", reason = $"{read?.browse_log}" };
    }

    /// <summary>設成遠端路徑：把正在看的資料夾填進那一台的遠端路徑，跟在格子裡改一樣檢查；跟現在的不一樣才記一列 path</summary>
    public Answer UseHere()
    {
        // 正在看的那一台、那一個資料夾，與這個寫法能不能存、跟現在的一不一樣（vw_vncscp 寫好的）
        var id = peek?.machine ?? 0;
        var path = peek?.dir ?? string.Empty;
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [id], path = path, path_machine = id });
        var held = rows.Where(row => row.type == "machine").ToList();
        var summary = rows.Single(row => row.type == "summary");
        var free = !running.ContainsKey(id);

        // 存不成的原因：寫法擋下（照 vncscp.vncscp_path_fault 的順序只寫第一條），那一句是 vw_vncscp 寫好的
        var faults = new[]
            {
                (Fault: held.Count > 0 && free && summary.path_fault is not null, Text: $"{summary.path_note}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 跟現在的不一樣才記；那一台正在跑就不記
        List<vncscp> changed = held.Count > 0 && free && faults.Count == 0 && summary.path_changed == true
            ? [new vncscp { type = "path", machine_id = id, remote_path = summary.path_value }]
            : [];

        store.InsertVncscpList(changed);

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one, path_id = id, path = path })
            .DefaultIfEmpty(new Answer { kind = changed.Count > 0 ? "success" : "info", message = $"{summary.path_value}" })
            .First();
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>加入一台：IP 與 Port 都要填、Port 是 1 到 65535、同一個 IP:Port 不能有兩台（vw_vncscp 檢查）；名稱沒填就是空值；密碼照資料庫給的編號鎖進保險箱；加入後勾選它</summary>
    /// <remarks>錯的只回第一個，field 是要把游標放回去的那一格；加入了 field 是名稱那一格，好接著加下一台。</remarks>
    /// <param name="data">新增機台那一列打的字</param>
    public Answer Add(MachineInput data)
    {
        // 打的字交給 vw_vncscp 檢查：去掉前後空白、Port 的寫法、同一個 IP:Port
        var summary = store.QueryItem(new Ask { picked = [.. picked], ids = [], add = new AddAsk { id = 0, name = data.name, ip = data.ip, port = data.port } }).Single(row => row.type == "summary");

        // 寫不成的原因（vw_vncscp 照順序寫好第一條）
        var faults = new[]
            {
                (Fault: summary.add_fault is not null, Field: $"{summary.add_field}", Text: $"{summary.add_fault}"),
            }
            .Where(one => one.Fault)
            .ToList();

        // 寫進去，密碼照資料庫給的編號鎖進保險箱，勾選它
        List<vncscp> written = faults.Count == 0 ? [new vncscp { type = "machine", name = summary.add_name, ip = summary.add_ip, port = summary.add_port }] : [];

        store.InsertVncscpList(written);
        written.ForEach(row =>
        {
            secrets.Keep($"machine:{row.id}", $"{data.password}");
            picked.Add(row.id);
        });

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one.Text, field = one.Field, draft = data })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"{summary.add_done}", field = "name", draft = new MachineInput() })
            .First();
    }

    /// <summary>編輯一台（右鍵或只勾一台時的「編輯…」）：用新增機台那一列帶出這一台的名稱、IP、Port 與保險箱裡的 VNC 密碼；送出或測試中不能改</summary>
    /// <param name="id">那一台的編號</param>
    public Answer Edit(int id)
    {
        // 那一台現在的樣子
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [id], mode = batch.mode });
        var held = rows.Where(row => row.type == "machine").ToList();
        var summary = rows.Single(row => row.type == "summary");

        // 開不了的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: $"{summary.lock_text}"),
                (Fault: held.Count == 0, Text: "找不到這一台，可能已經移除了"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        return held
            .Where(_ => faults.Count == 0)
            .Select(row => new Answer
            {
                kind = "success",
                title = $"{row.title}",
                field = "name",
                draft = new MachineInput { name = row.name, ip = row.ip, port = $"{row.port}", password = secrets.Secret($"machine:{id}") },
            })
            .DefaultIfEmpty(new Answer { kind = "error", message = string.Join("；", faults) })
            .First();
    }

    /// <summary>存編輯的那一台：跟加入一樣的檢查（同一個 IP:Port 不算它自己）；名稱、IP、Port 有改才記一列 edit，密碼有改才鎖進保險箱並記一列 secret（位址或密碼換了，上次連線的結果不再算數，由 vw_vncscp 算）</summary>
    /// <param name="id">那一台的編號</param>
    /// <param name="data">新增機台那一列打的字</param>
    public Answer Save(int id, MachineInput data)
    {
        // 打的字交給 vw_vncscp 檢查：正在送或測、找不到這一台、去掉前後空白、Port 的寫法、同一個 IP:Port、跟現在的一不一樣
        var summary = store.QueryItem(new Ask { picked = [.. picked], ids = [id], mode = batch.mode, add = new AddAsk { id = id, name = data.name, ip = data.ip, port = data.port } }).Single(row => row.type == "summary");

        // 寫不成的原因（vw_vncscp 照順序寫好第一條）
        var faults = new[]
            {
                (Fault: summary.add_fault is not null, Field: $"{summary.add_field}", Text: $"{summary.add_fault}"),
            }
            .Where(one => one.Fault)
            .ToList();

        // 有改的才記：名稱、IP、Port 一列 edit；密碼跟保險箱裡的不一樣就鎖進保險箱、記一列 secret
        List<vncscp> renamed = faults.Count == 0 && summary.add_changed == true ? [new vncscp { type = "edit", machine_id = id, name = summary.add_name, ip = summary.add_ip, port = summary.add_port }] : [];
        List<vncscp> rekeyed = faults.Count == 0 && secrets.Secret($"machine:{id}") != $"{data.password}" ? [new vncscp { type = "secret", machine_id = id }] : [];

        rekeyed.ForEach(_ => secrets.Keep($"machine:{id}", $"{data.password}"));
        store.InsertVncscpList([.. renamed, .. rekeyed]);

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one.Text, field = one.Field, draft = data })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"{summary.add_title}", draft = new MachineInput() })
            .First();
    }

    /// <summary>要移除一台（右鍵或只勾一台時的「移除」）：先問一次，工具列寫是哪一台；送出或測試中不能移除</summary>
    /// <param name="id">那一台的編號</param>
    public Answer AskRemove(int id)
    {
        // 那一台現在的樣子
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [id], mode = batch.mode });
        var held = rows.Where(row => row.type == "machine").ToList();
        var summary = rows.Single(row => row.type == "summary");

        // 移不了的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: $"{summary.lock_text}"),
                (Fault: held.Count == 0, Text: "找不到這一台，可能已經移除了"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        return held
            .Where(_ => faults.Count == 0)
            .Select(row => new Answer { kind = "success", title = $"{row.title}" })
            .DefaultIfEmpty(new Answer { kind = "error", message = string.Join("；", faults) })
            .First();
    }

    /// <summary>移除一台：記一列 remove，不再列在機台表、不再勾，密碼從保險箱拿掉；最近送出與測試的紀錄留著</summary>
    /// <param name="id">那一台的編號</param>
    public Answer Remove(int id)
    {
        // 那一台現在的樣子
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [id], mode = batch.mode });
        var held = rows.Where(row => row.type == "machine").ToList();
        var summary = rows.Single(row => row.type == "summary");

        // 移不了的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: $"{summary.lock_text}"),
                (Fault: held.Count == 0, Text: "找不到這一台，可能已經移除了"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 記下移除，不再勾它，VNC 密碼從保險箱拿掉
        var removed = held.Where(_ => faults.Count == 0).ToList();

        store.InsertVncscpList([.. removed.Select(_ => new vncscp { type = "remove", machine_id = id })]);
        removed.ForEach(_ => picked.Remove(id));
        removed.ForEach(_ => secrets.Forget($"machine:{id}"));

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success", message = string.Join(string.Empty, removed.Select(row => row.title)) })
            .First();
    }

    /// <summary>改一台的遠端路徑（Enter 或離開那一格）：跟現在的不一樣才記一列 path；清空了記空值；換了位置，機台上的檔案就從這個位置重新算</summary>
    /// <param name="id">那一台的編號</param>
    /// <param name="path">新的遠端路徑</param>
    public Answer ChangePath(int id, string path)
    {
        // 那一台現在的樣子，與這個寫法能不能存、跟現在的一不一樣（vw_vncscp 寫好的）；正在跑的不能改
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [id], path = path, path_machine = id });
        var held = rows.Where(row => row.type == "machine").ToList();
        var summary = rows.Single(row => row.type == "summary");
        var free = !running.ContainsKey(id);

        // 存不成的原因：寫法擋下（照 vncscp.vncscp_path_fault 的順序只寫第一條），那一句是 vw_vncscp 寫好的
        var faults = new[]
            {
                (Fault: held.Count > 0 && free && summary.path_fault is not null, Text: $"{summary.path_note}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 跟現在的不一樣才記
        List<vncscp> changed = held.Count > 0 && free && faults.Count == 0 && summary.path_changed == true
            ? [new vncscp { type = "path", machine_id = id, remote_path = summary.path_value }]
            : [];

        store.InsertVncscpList(changed);

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one, path_id = id, path = path })
            .DefaultIfEmpty(new Answer { kind = changed.Count > 0 ? "success" : "info", message = $"{summary.path_value}" })
            .First();
    }

    /// <summary>新增機台那一列打字：打的是填錯的那一格，那一格的錯就拿掉；剛加入的那一句換回說明</summary>
    /// <param name="shown">那一列底下現在的結果；沒有是 null</param>
    /// <param name="field">打字的那一格：name、ip、port、password</param>
    public Answer? Typed(Answer? shown, string field) =>
        shown is not null && ((shown.field == field && shown.kind == "error") || shown.kind == "success") ? null : shown;

    #endregion

    #region 對照

    /// <summary>日期框收得下的寫法：- 或 /，月與日一位數也可以（跟日誌同一種寫法）</summary>
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d", "yyyy-M/d", "yyyy/M-d"];

    /// <summary>VNCSCP 這一張紀錄表的名稱：封存檔裡照它找</summary>
    private const string Records = "vncscp";

    #endregion

    #region 模型

    /// <summary>值變了會通知畫面的模型：共用表格與 XAML 照它重畫</summary>
    public abstract class Notify : INotifyPropertyChanged
    {
        /// <summary>某個值變了；名稱空的是每一個值都可能變了</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>通知畫面這一份的值變了</summary>
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>查 vw_vncscp 時交給它的畫面上的值（Store 寫成 JSON 放進 vncscp.ask）；欄名就是 JSON 的鍵</summary>
    public class Ask
    {
        /// <summary>勾了的每一台的編號</summary>
        public List<int> picked { get; set; } = [];

        /// <summary>機台的搜尋字；空的是全部</summary>
        [StringLength(200)]
        public string query { get; set; } = string.Empty;

        /// <summary>只要這幾台機台（不管搜尋）；null 是搜得到的每一台，空的是一台都不要</summary>
        public List<int>? ids { get; set; }

        /// <summary>最近送出與測試的搜尋字；空的是全部</summary>
        [StringLength(200)]
        public string word { get; set; } = string.Empty;

        /// <summary>最近送出與測試從哪一天起（含，yyyy-MM-dd）；null 不限</summary>
        public string? from { get; set; }

        /// <summary>到哪一天（含，yyyy-MM-dd）；null 不限</summary>
        public string? to { get; set; }

        /// <summary>右邊選過的那一筆（send／test 的流水號）；0 是沒選</summary>
        public int pick { get; set; }

        /// <summary>正在改的遠端路徑（擋下了的那一個、要存的那一個）；沒有是空的</summary>
        [StringLength(32767)]
        public string path { get; set; } = string.Empty;

        /// <summary>那個遠端路徑是哪一台的；0 是沒有</summary>
        public int path_machine { get; set; }

        /// <summary>機台上的資料夾（<see cref="Peek.Json"/>）；沒在看是 null</summary>
        public object? browse { get; set; }

        /// <summary>正在做的事：空的、send、test</summary>
        public string mode { get; set; } = string.Empty;

        /// <summary>正在送或測的每一台</summary>
        public List<int> running { get; set; } = [];

        /// <summary>正在跑的那一批；沒在跑是 null</summary>
        public Guid? run { get; set; }

        /// <summary>新增機台那一列開著</summary>
        public bool open { get; set; }

        /// <summary>正在問要不要移除一台</summary>
        public bool removing { get; set; }

        /// <summary>新增機台那一列打的字（要檢查時才給）</summary>
        public AddAsk? add { get; set; }
    }

    /// <summary>交給 vw_vncscp 檢查的新增機台那一列打的字</summary>
    public class AddAsk
    {
        /// <summary>正在編輯的那一台；新增是 0</summary>
        public int id { get; set; }

        /// <summary>名稱那一格的字；長度照資料表欄位的定義</summary>
        [StringLength(50)]
        public string? name { get; set; }

        /// <summary>IP 那一格的字；長度照資料表欄位的定義</summary>
        [StringLength(45)]
        public string? ip { get; set; }

        /// <summary>Port 那一格的字</summary>
        [StringLength(5)]
        public string? port { get; set; }
    }

    /// <summary>機台上的資料夾正在看的那一個：不在資料庫裡，跟著 UltraVNC 讀到的走</summary>
    public class Peek
    {
        /// <summary>哪一台</summary>
        public int machine { get; set; }

        /// <summary>哪一個資料夾（以 \ 結尾）；空字串是磁碟清單</summary>
        public string dir { get; set; } = string.Empty;

        /// <summary>讀到哪一步：connect 連線中、list 讀取中、ready 讀到了、fail 沒成功</summary>
        public string phase { get; set; } = string.Empty;

        /// <summary>沒成功時怎麼結束的（list 列不出、mkdir 建不出資料夾、其他同 vncscp.outcome）</summary>
        public string? outcome { get; set; }

        /// <summary>沒成功時停在哪一步</summary>
        public string? step { get; set; }

        /// <summary>沒成功時的原文或對象</summary>
        public string? detail { get; set; }

        /// <summary>沒成功時收到的回覆原文</summary>
        public string? reply { get; set; }

        /// <summary>建不出的那個資料夾名稱</summary>
        public string made { get; set; } = string.Empty;

        /// <summary>讀到的每一項</summary>
        public List<Rfb.Entry> entries { get; set; } = [];

        /// <summary>開著的那一條連線；還沒連上、關掉了是 null</summary>
        public Rfb.Session? session { get; set; }

        /// <summary>關掉這一條連線用的取消</summary>
        public CancellationTokenSource cut { get; private set; } = new();

        /// <summary>關掉這一條連線（離開這一頁、換一台、那一台開始送或測、連不上了）；之後再看就重新連</summary>
        public void Drop()
        {
            cut.Cancel();
            session?.Dispose();
            session = null;
            cut = new CancellationTokenSource();
        }

        /// <summary>交給 vw_vncscp 的樣子（ask.browse）：正在看的那一個、讀到哪一步、沒成功的事實、從 UltraVNC 讀到的每一項，與新增資料夾那一格</summary>
        /// <param name="adding">新增資料夾那一列開著</param>
        /// <param name="name">新增資料夾那一格打的字</param>
        /// <param name="tried">按過建立</param>
        public object Json(bool adding, string name, bool tried) => new
        {
            machine,
            dir,
            phase,
            outcome,
            step,
            detail,
            reply,
            made,
            adding,
            name,
            tried,
            entries = entries.Select(one => new { name = one.Name, dir = one.Folder, drive = one.Drive, size = one.Size, mtime = one.Written?.ToString("o", CultureInfo.InvariantCulture) }),
        };
    }

    /// <summary>最近送出與測試右邊選到的那一筆：結果整句、時間、機台、動作、內容、耗時、收到的回覆、可能的原因、每個檔</summary>
    public class PickView
    {
        /// <summary>send／test 那一列的流水號；沒有是 0</summary>
        public int id { get; set; }

        /// <summary>一筆都沒有：每一格寫破折號、複製按不下去</summary>
        public bool none { get; set; } = true;

        /// <summary>結果整句（不截斷）</summary>
        public string result_text { get; set; } = "—";

        /// <summary>結果的字色</summary>
        public string? result_ink { get; set; }

        /// <summary>時間</summary>
        public string at_text { get; set; } = "—";

        /// <summary>機台：名稱（IP:Port）</summary>
        public string machine_text { get; set; } = "—";

        /// <summary>動作</summary>
        public string action_text { get; set; } = "—";

        /// <summary>內容</summary>
        public string what_text { get; set; } = "—";

        /// <summary>耗時</summary>
        public string took_text { get; set; } = "—";

        /// <summary>收到的回覆原文</summary>
        public string reply_text { get; set; } = "—";

        /// <summary>那個回覆是誰回的</summary>
        public string reply_from { get; set; } = string.Empty;

        /// <summary>有寫誰回的</summary>
        public bool from_on { get; set; }

        /// <summary>可能的原因</summary>
        public List<CauseRow> causes { get; set; } = [];

        /// <summary>沒有可能的原因：寫破折號</summary>
        public bool no_causes { get; set; } = true;

        /// <summary>每個檔那一行</summary>
        public string file_sum { get; set; } = "—";

        /// <summary>每個檔</summary>
        public List<ArrivalRow> files { get; set; } = [];

        /// <summary>按複製時放進剪貼簿的字</summary>
        public string copy_text { get; set; } = string.Empty;

        /// <summary>剛按過複製：按鈕寫已複製</summary>
        public bool copied { get; set; }
    }

    /// <summary>可能的原因的一條</summary>
    public class CauseRow
    {
        /// <summary>第幾條</summary>
        public string n { get; set; } = string.Empty;

        /// <summary>那一條</summary>
        public string text { get; set; } = string.Empty;

        /// <summary>後面有「看機台上的這個資料夾」</summary>
        public bool look_on { get; set; }

        /// <summary>看哪一個資料夾</summary>
        public string look_path { get; set; } = string.Empty;

        /// <summary>看哪一台</summary>
        public int look_machine { get; set; }

        /// <summary>那一台怎麼認（記進日誌用）</summary>
        public string look_title { get; set; } = string.Empty;
    }

    /// <summary>選到的那一次送出的一個檔</summary>
    public class ArrivalRow
    {
        /// <summary>file 那一列的流水號</summary>
        public int id { get; set; }

        /// <summary>檔名那一格（太長從中間截）</summary>
        public string file_label { get; set; } = string.Empty;

        /// <summary>完整的相對路徑；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string file_name { get; set; } = string.Empty;

        /// <summary>大小</summary>
        public string size_text { get; set; } = string.Empty;

        /// <summary>照大小排用的值</summary>
        public long size_sort { get; set; }

        /// <summary>結果：送到了、建不出、送到一半 · N%、沒送</summary>
        public string state_text { get; set; } = string.Empty;

        /// <summary>照結果排用的值：有問題的在前</summary>
        public long state_sort { get; set; }

        /// <summary>結果的字色</summary>
        public string? state_ink { get; set; }
    }

    /// <summary>機台上的資料夾那一頁</summary>
    public class BrowseView
    {
        /// <summary>看過一台了</summary>
        public bool on { get; set; }

        /// <summary>看的是哪一台</summary>
        public int machine_id { get; set; }

        /// <summary>那一台怎麼認</summary>
        public string title { get; set; } = "—";

        /// <summary>那一台的 IP:Port</summary>
        public string address { get; set; } = string.Empty;

        /// <summary>正在看的資料夾；空字串是磁碟清單</summary>
        public string here { get; set; } = string.Empty;

        /// <summary>位置的每一段</summary>
        public List<CrumbRow> crumbs { get; set; } = [];

        /// <summary>位置右邊那一句</summary>
        public string note { get; set; } = string.Empty;

        /// <summary>有那一句</summary>
        public bool note_on { get; set; }

        /// <summary>那一句是設不成的原因（紅字）</summary>
        public bool note_bad { get; set; }

        /// <summary>列不出、連不上、建不出：紅色橫幅</summary>
        public bool fault_on { get; set; }

        /// <summary>橫幅第一行</summary>
        public string fault_title { get; set; } = string.Empty;

        /// <summary>收到的回覆原文</summary>
        public string reply_text { get; set; } = string.Empty;

        /// <summary>那個回覆是誰回的</summary>
        public string reply_from { get; set; } = string.Empty;

        /// <summary>可能的原因</summary>
        public List<CauseRow> causes { get; set; } = [];

        /// <summary>新增資料夾那一列開著</summary>
        public bool adding { get; set; }

        /// <summary>新增資料夾那一列底下那一行</summary>
        public string name_line { get; set; } = string.Empty;

        /// <summary>那一行是原因（紅字、紅框）</summary>
        public bool name_bad { get; set; }

        /// <summary>這個資料夾裡的每一項，磁碟、資料夾在前</summary>
        public List<EntryRow> entries { get; set; } = [];

        /// <summary>沒有列時那一行</summary>
        public string none_text { get; set; } = "—";

        /// <summary>重新整理按不下去：還沒看過、正在讀</summary>
        public bool reload_off { get; set; } = true;

        /// <summary>新增資料夾…按不下去</summary>
        public bool new_off { get; set; } = true;

        /// <summary>設成遠端路徑按不下去</summary>
        public bool use_off { get; set; } = true;

        /// <summary>分頁上的數字：這個資料夾裡有幾項；還沒讀到寫破折號</summary>
        public string count_text { get; set; } = "—";
    }

    /// <summary>位置的一段</summary>
    public class CrumbRow
    {
        /// <summary>這一段寫的字</summary>
        public string text { get; set; } = string.Empty;

        /// <summary>按這一段到哪裡</summary>
        public string dir { get; set; } = string.Empty;

        /// <summary>就是正在看的這一段：粗體、不能按</summary>
        public bool here { get; set; }

        /// <summary>不是正在看的：連結</summary>
        public bool away { get; set; }

        /// <summary>路徑的段用等寬字（「磁碟」那一段用介面字）</summary>
        public bool mono { get; set; }

        /// <summary>前面有分隔的 ›</summary>
        public bool sep => mono;
    }

    /// <summary>資料夾裡的一項</summary>
    public class EntryRow
    {
        /// <summary>第幾項</summary>
        public int id { get; set; }

        /// <summary>名稱</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>名稱那一格滑過看到的字（vw_vncscp 寫好的）：磁碟、資料夾是打開＋名稱，檔案是名稱</summary>
        public string entry_tip { get; set; } = string.Empty;

        /// <summary>種類</summary>
        public string kind_text { get; set; } = string.Empty;

        /// <summary>照種類排用的值</summary>
        public long kind_sort { get; set; }

        /// <summary>大小；磁碟、資料夾沒有</summary>
        public string? size_text { get; set; }

        /// <summary>照大小排用的值</summary>
        public long? size_sort { get; set; }

        /// <summary>修改時間</summary>
        public string? mtime_text { get; set; }

        /// <summary>照修改時間排用的值</summary>
        public DateTime? mtime_sort { get; set; }

        /// <summary>按名稱進到哪裡；檔案是 null（名稱不是連結）</summary>
        public string? go { get; set; }
    }

    /// <summary>主畫面（這一頁綁的那一份）：來源、機台、最近送出與測試，跟著正在跑的那一件走的值，與畫面上打的；固定的字在 Board.xaml 照這裡的值換</summary>
    public class Board
    {
        /// <summary>下面那一塊看哪一個分頁：log 最近送出與測試、files 要送的檔、browse 機台上的資料夾</summary>
        public string lower { get; set; } = "log";

        /// <summary>看最近送出與測試</summary>
        public bool lower_log { get; set; } = true;

        /// <summary>看要送的檔</summary>
        public bool lower_files { get; set; }

        /// <summary>看機台上的資料夾</summary>
        public bool lower_browse { get; set; }

        /// <summary>最近送出與測試在右邊看哪一筆（畫面上點的）；0 是沒點，看最新的那一筆失敗</summary>
        public int pick_id { get; set; }

        /// <summary>剛按過複製</summary>
        public bool copied { get; set; }

        /// <summary>右邊選到的那一筆</summary>
        public PickView pick { get; set; } = new();

        /// <summary>清單上選到的那一列：右邊那一筆（表格照 id 對回清單上的那一列）</summary>
        public LogRow? pick_row { get; set; }

        /// <summary>遠端路徑擋下的是哪一台；0 是沒有</summary>
        public int path_edit_id { get; set; }

        /// <summary>擋下時打的字（格子留著它）</summary>
        public string path_typed { get; set; } = string.Empty;

        /// <summary>游標在哪一台的遠端路徑格子裡；0 是不在</summary>
        public int path_editing { get; set; }

        /// <summary>表格正上方那一句：擋下的原因（vw_vncscp 寫好的）；沒擋下時那一句寫在 XAML</summary>
        public string path_note { get; set; } = string.Empty;

        /// <summary>有擋下：那一句紅字</summary>
        public bool path_note_bad { get; set; }

        /// <summary>正在改遠端路徑或擋下了：寫那一句</summary>
        public bool path_note_on { get; set; }

        /// <summary>機台上的資料夾</summary>
        public BrowseView browse { get; set; } = new();

        /// <summary>新增資料夾那一列開著</summary>
        public bool browse_adding { get; set; }

        /// <summary>新增資料夾那一格打的字</summary>
        [StringLength(255)]
        public string browse_name { get; set; } = string.Empty;

        /// <summary>按過建立（名稱不能建時紅字）</summary>
        public bool browse_tried { get; set; }

        /// <summary>機台的搜尋字；搜尋框綁著它</summary>
        [StringLength(200)]
        public string query { get; set; } = string.Empty;

        /// <summary>最近送出與測試的搜尋字；搜尋框綁著它</summary>
        [StringLength(200)]
        public string log_query { get; set; } = string.Empty;

        /// <summary>開始日期框裡打的字（YYYY-MM-DD，也收 / 與一位數的月日）；空的不限</summary>
        [StringLength(10)]
        public string from_text { get; set; } = string.Empty;

        /// <summary>結束日期框裡打的字；空的不限</summary>
        [StringLength(10)]
        public string to_text { get; set; } = string.Empty;

        /// <summary>新增機台那一列打的字；那一列的每一格綁著它</summary>
        public MachineInput add { get; set; } = new();

        /// <summary>新增機台那一列底下的結果（加入了或填錯）；還沒按加入是 null</summary>
        public Answer? add_answer { get; set; }

        /// <summary>新增機台那一列的密碼顯示著；眼睛綁著它</summary>
        public bool show_password { get; set; }

        /// <summary>新增機台那一列開著</summary>
        public bool add_open { get; set; }

        /// <summary>新增機台那一列正在編輯哪一台；0 是新增</summary>
        public int edit_id { get; set; }

        /// <summary>正在編輯的那一台怎麼認（名稱，沒填寫 IP:Port）</summary>
        public string edit_title { get; set; } = string.Empty;

        /// <summary>問要不要移除的是哪一台；0 是沒有在問</summary>
        public int remove_id { get; set; }

        /// <summary>問要不要移除的那一台怎麼認</summary>
        public string remove_title { get; set; } = string.Empty;

        /// <summary>來源那一行寫的資料夾；挑檔案或還沒選是破折號</summary>
        public string folder_text { get; set; } = string.Empty;

        /// <summary>來源那一行：幾個檔、多大、最新的修改時間；沒有檔是空的</summary>
        public string source_text { get; set; } = string.Empty;

        /// <summary>來源有幾個檔（要送的檔那一頁的數字）</summary>
        public int file_count { get; set; }

        /// <summary>沒在送：選資料夾、選檔案按得下去（測試連線中也可以換來源）</summary>
        public bool source_free { get; set; }

        /// <summary>要送的檔，新的在前</summary>
        public List<FileRow> files { get; set; } = [];

        /// <summary>搜得到的每一台，照登錄的先後</summary>
        public List<MachineRow> machines { get; set; } = [];

        /// <summary>現在有幾台（不管搜尋）</summary>
        public int machine_count { get; set; }

        /// <summary>有機台：顯示搜尋與機台表</summary>
        public bool has_machines { get; set; }

        /// <summary>還沒有機台</summary>
        public bool no_machines { get; set; }

        /// <summary>上次送的那一批現在還有幾台；沒送過是 0</summary>
        public int last_count { get; set; }

        /// <summary>上次送的那幾台，以頓號隔開</summary>
        public string last_title { get; set; } = string.Empty;

        /// <summary>有上次送的：顯示改勾上次送的</summary>
        public bool has_last { get; set; }

        /// <summary>勾了幾台（含被搜尋藏起來的）</summary>
        public int checked_count { get; set; }

        /// <summary>勾了、但被搜尋藏起來的有幾台</summary>
        public int hidden_count { get; set; }

        /// <summary>有勾了但被搜尋藏起來的：工具列寫「搜尋外還勾了 N 台」</summary>
        public bool hidden_on { get; set; }

        /// <summary>只勾了一台時是那一台的編號；不然是 0</summary>
        public int one_id { get; set; }

        /// <summary>只勾了一台、沒在問要不要移除：工具列多「編輯…」「移除」</summary>
        public bool one_on { get; set; }

        /// <summary>正在問要不要移除：工具列寫「移除 X？紀錄留著」</summary>
        public bool remove_on { get; set; }

        /// <summary>符合搜尋與日期的送出與測試，新的在前</summary>
        public List<LogRow> log { get; set; } = [];

        /// <summary>符合搜尋與日期的送出與測試有幾筆（分頁上的數字，vw_vncscp 數好的）</summary>
        public int log_count { get; set; }

        /// <summary>日期範圍涵蓋到的封存（vw_archive 寫好的）：表格照它在工具列底下寫讀不到的月份、資料夾讀不到時最上面畫一條、選日期裡讀不到的月份不能點</summary>
        public ArchiveRead? archive { get; set; }

        /// <summary>最近送出與測試沒有列時那一行：還沒有送出或測試過，或沒有符合的紀錄</summary>
        public string none_text { get; set; } = string.Empty;

        /// <summary>這一批：正在做什麼與送的時候的總進度</summary>
        public Batch batch { get; set; } = new();

        /// <summary>正在送或測：勾、改勾上次送的、新增機台、編輯、移除、測試、送出都按不下去</summary>
        public bool locked { get; set; }

        /// <summary>沒在送也沒在測</summary>
        public bool free { get; set; }

        /// <summary>正在送：送出鈕換成總進度與全部取消</summary>
        public bool sending { get; set; }

        /// <summary>沒在送：顯示測試連線與送出鈕</summary>
        public bool idle { get; set; }

        /// <summary>正在測試連線：送出鈕前面寫正在測試連線、多一顆全部取消</summary>
        public bool testing { get; set; }

        /// <summary>有一台還在送或測：機台表的狀態右邊多一欄「取消」</summary>
        public bool any_running { get; set; }

        /// <summary>測試連線按得下去</summary>
        public bool can_test { get; set; }

        /// <summary>送到勾選的按得下去</summary>
        public bool can_send { get; set; }

        /// <summary>送出鈕前面那一句：不能送的原因，不然是上一次送完的結果；都沒有是空的</summary>
        public string send_note { get; set; } = string.Empty;

        /// <summary>送完那一句有失敗的：寫紅字</summary>
        public bool send_danger { get; set; }

        /// <summary>新增機台那一列在編輯一台：按鈕寫儲存，底下寫編輯的是哪一台</summary>
        public bool edit_on { get; set; }

        /// <summary>新增機台那一列收著、有機台：顯示「新增機台」那一條</summary>
        public bool add_closed { get; set; }

        /// <summary>還沒有機台、新增機台那一列收著：顯示第一次使用的說明</summary>
        public bool first_use { get; set; }
    }

    /// <summary>要送的檔那一頁的一列：vw_vncscp 的 file 列</summary>
    public class FileRow
    {
        /// <summary>file 那一列的編號</summary>
        public int id { get; set; }

        /// <summary>檔名那一格的字（太長從中間截）</summary>
        public string file_label { get; set; } = string.Empty;

        /// <summary>完整的相對路徑；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string file_name { get; set; } = string.Empty;

        /// <summary>大小的字</summary>
        public string size_text { get; set; } = string.Empty;

        /// <summary>照大小排用的值</summary>
        public long size_sort { get; set; }

        /// <summary>修改時間的字</summary>
        public string mtime_text { get; set; } = string.Empty;

        /// <summary>照修改時間排用的值</summary>
        public DateTime? mtime_sort { get; set; }
    }

    /// <summary>機台表的一列：vw_vncscp 的 machine 列，加上正在跑的那一件</summary>
    public class MachineRow : Notify
    {
        private Live? job;

        private bool tick;

        private string path = string.Empty;

        /// <summary>機台的編號</summary>
        public int id { get; set; }

        /// <summary>名稱；沒填是 null；長度照資料表欄位的定義</summary>
        [StringLength(50)]
        public string? name { get; set; }

        /// <summary>名稱那一格：名稱，沒填寫 IP:Port</summary>
        public string title { get; set; } = string.Empty;

        /// <summary>IP:Port</summary>
        public string address { get; set; } = string.Empty;

        /// <summary>照位址排用的值</summary>
        public string addr_sort { get; set; } = string.Empty;

        /// <summary>遠端路徑（擋下了是打的那一個）；表格裡打字就寫回這裡；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string remote_path { get => path; set { path = value; Refresh(); } }

        /// <summary>遠端路徑那一格滑過看到的字</summary>
        public string path_title { get; set; } = string.Empty;

        /// <summary>遠端路徑擋下了：格子留著打的字、框線轉紅</summary>
        public bool path_bad { get; set; }

        /// <summary>瀏覽那一欄的連結字</summary>
        public string browse_text => "瀏覽…";

        /// <summary>瀏覽那一欄滑過看到的字；這一台正在送或測時按不下去，不寫</summary>
        public string? browse_tip => live is null ? $"瀏覽{title}的資料夾" : null;

        /// <summary>這一台正在送或測：瀏覽按不下去（同一條連線）</summary>
        public bool browse_off => live is not null;

        /// <summary>機台上的檔案</summary>
        public string copy_text { get; set; } = string.Empty;

        /// <summary>機台上的檔案那一格滑過看到的字</summary>
        public string copy_title { get; set; } = string.Empty;

        /// <summary>照機台上的檔案排用的值</summary>
        public long? copy_sort { get; set; }

        /// <summary>機台上的檔案的字色（平台的顏色名稱）；空值照列的字色</summary>
        public string? copy_ink { get; set; }

        /// <summary>平常的狀態（vw_vncscp 寫好的）</summary>
        public string state_text { get; set; } = string.Empty;

        /// <summary>平常的狀態滑過看到的字</summary>
        public string state_title { get; set; } = string.Empty;

        /// <summary>平常的狀態的字色（平台的顏色名稱）；空值照列的字色</summary>
        public string? state_ink { get; set; }

        /// <summary>照狀態排用的值</summary>
        public long? state_sort { get; set; }

        /// <summary>勾了沒；表格的勾選框寫回這裡</summary>
        public bool picked { get => tick; set { tick = value; Refresh(); } }

        /// <summary>正在跑的那一件；沒在跑是 null。它的進度一變，這一列跟著通知畫面</summary>
        public Live? live
        {
            get => job;
            set
            {
                job = value;
                if (value is not null) value.PropertyChanged += (_, _) => Refresh();
            }
        }

        /// <summary>狀態那一格：正在跑寫進度，平常寫 vw_vncscp 的狀態</summary>
        public string state => live?.text ?? state_text;

        /// <summary>狀態那一格滑過看到的字</summary>
        public string state_tip => live?.text ?? state_title;

        /// <summary>狀態那一格的字色：正在跑照列的字色</summary>
        public string? ink => live is null ? state_ink : null;

        /// <summary>狀態那一格的進度條 0～100：傳送中而且送了一點才有</summary>
        public double? bar => live?.bar;

        /// <summary>遠端路徑那一格暫時不能打字：這一台正在跑</summary>
        public bool path_off => live is not null;

        /// <summary>這一台正在送或測：右鍵選單多「取消」</summary>
        public bool running => live is not null;

        /// <summary>取消那一欄的連結字：這一台正在跑才有（只停這一台）</summary>
        public string? stop_text => live is null ? null : "取消";

        /// <summary>取消那一欄滑過看到的字（vw_vncscp 寫好的：取消＋這一台）</summary>
        public string stop_title { get; set; } = string.Empty;

        /// <summary>取消那一欄滑過看到的字：這一台正在跑才有</summary>
        public string? stop_tip => live is null ? null : stop_title;
    }

    /// <summary>最近送出與測試的一列：vw_vncscp 的 event 列（右邊那一筆是 pick 列）</summary>
    public class LogRow
    {
        /// <summary>send／test 那一列的編號</summary>
        public int id { get; set; }

        /// <summary>結束的時刻</summary>
        public string at_text { get; set; } = string.Empty;

        /// <summary>照時間排用的值</summary>
        public DateTime? at_sort { get; set; }

        /// <summary>機台</summary>
        public string machine_title { get; set; } = string.Empty;

        /// <summary>送出或測試連線</summary>
        public string action_text { get; set; } = string.Empty;

        /// <summary>內容</summary>
        public string what_text { get; set; } = string.Empty;

        /// <summary>耗時（秒）</summary>
        public string took_text { get; set; } = string.Empty;

        /// <summary>照耗時排用的值</summary>
        public long took_sort { get; set; }

        /// <summary>結果：成功，或沒成功的那一句</summary>
        public string note_text { get; set; } = string.Empty;

        /// <summary>結果的字色（平台的顏色名稱）；空值照列的字色</summary>
        public string? note_ink { get; set; }
    }

    /// <summary>一台正在送或測的那一件：不在資料庫裡，跟著 Rfb 的回報走；開始時寫一列 start，結束時寫成一列 send／test</summary>
    public class Live : Notify
    {
        /// <summary>send 或 test</summary>
        public string mode { get; set; } = string.Empty;

        /// <summary>connect（連線中）或 send（傳送中）</summary>
        public string phase { get; set; } = "connect";

        /// <summary>開始連線的時刻（UTC）</summary>
        public DateTime started { get; set; }

        /// <summary>從開始連線到登入成功花了幾毫秒；還沒登入成功是 null</summary>
        public int? connected_ms { get; set; }

        /// <summary>要送的總位元組</summary>
        public long total { get; set; }

        /// <summary>已經送了多少位元組</summary>
        public long sent { get; set; }

        /// <summary>送到第幾個千分點：變了才更新畫面</summary>
        public long step { get; set; }

        /// <summary>按了取消時記成什麼：cancelled（只停這一台）、stopped（全部取消）</summary>
        public string cancel { get; set; } = "cancelled";

        /// <summary>這一台的取消：關掉它的連線</summary>
        public CancellationTokenSource cut { get; } = new();

        /// <summary>結束了沒：空的還在跑；ok 成功、fail 失敗、stop 取消（結束了的送了多少由 vw_vncscp 算，不再從這裡加）</summary>
        public string end { get; set; } = string.Empty;

        /// <summary>送了幾成 0～100</summary>
        public double pct => total == 0 ? 100 : sent * 100.0 / total;

        /// <summary>進度條：傳送中而且送了一點才有</summary>
        public double? bar => phase == "send" && sent > 0 ? pct : null;

        /// <summary>狀態那一格的字：測試連線中、連線中（連不上時等 Windows 回報，不寫秒數），或送了幾成、傳了多少</summary>
        public string text =>
            mode == "test" ? "測試連線中"
            : phase == "connect" ? "連線中"
            : string.Format(CultureInfo.InvariantCulture, "{0}% · {1:#,##0.0} / {2:#,##0.0} KB", Math.Floor(pct), sent / 1024.0, total / 1024.0);
    }

    /// <summary>這一批：正在做什麼、哪一批、送的時候這一批一共送了多少</summary>
    /// <remarks>完成幾台、失敗與取消的台數、結束了的那幾台送了多少、一共要送多少、幾點送出，由 vw_vncscp 照這一批的 start、send／test 列算好（主畫面每查一次就換上）；
    /// 這裡只把還在送的那幾台這一刻送到的位元組加上去，進度一動就重寫那一行，不必再查。</remarks>
    public class Batch : Notify
    {
        /// <summary>正在做的事：空的、send、test</summary>
        public string mode { get; set; } = string.Empty;

        /// <summary>正在跑的那一批；沒在跑是 null</summary>
        public Guid? run { get; set; }

        /// <summary>這一批的每一台：結束了也留著（還在跑的照 <see cref="Live.end"/> 認）</summary>
        public List<Live> lives { get; set; } = [];

        /// <summary>那一行的前半：完成 N/M 台 · 失敗 K 台 · 取消 J 台（vw_vncscp 的 run_text）</summary>
        public string head { get; set; } = string.Empty;

        /// <summary>結束了而且送成功的那幾台一共送了幾位元組（vw_vncscp 的 run_done）</summary>
        public long done { get; set; }

        /// <summary>一共要送多少 KB（vw_vncscp 的 run_total_kb）</summary>
        public string total_kb { get; set; } = string.Empty;

        /// <summary>那一行的後半：HH:mm 送出（vw_vncscp 的 run_at）</summary>
        public string at { get; set; } = string.Empty;

        /// <summary>送的時候那一行：完成幾台／幾台、失敗與取消的台數、一共傳了多少／要傳多少、幾點送出的（寫死的時刻，不跳秒；花多久等每一台做完寫在最近送出與測試的耗時）</summary>
        public string text =>
            string.Format(CultureInfo.InvariantCulture, "{0} · {1:#,##0.0} / {2} KB · {3}", head, (done + lives.Where(one => one.end.Length == 0).Sum(one => one.sent)) / 1024.0, total_kb, at);
    }

    /// <summary>讀本機來源讀到的一個檔：VncscpStore 讀、這裡寫成 file 列</summary>
    public class SourceFile
    {
        /// <summary>本機完整路徑</summary>
        public string local_path { get; set; } = string.Empty;

        /// <summary>送到遠端資料夾底下的相對路徑：選資料夾時從那個資料夾本身起（第一層是資料夾名稱），挑檔案時是檔名</summary>
        public string relative { get; set; } = string.Empty;

        /// <summary>大小</summary>
        public long bytes { get; set; }

        /// <summary>修改時間（UTC）</summary>
        public DateTime mtime { get; set; }
    }

    /// <summary>新增機台那一列打的字；密碼框與顯示著的那一格綁同一個 password，一邊打另一邊跟著</summary>
    public class MachineInput : Notify
    {
        private string? secret;

        /// <summary>名稱，可以空著；長度照資料表欄位的定義</summary>
        [StringLength(50)]
        public string? name { get; set; }

        /// <summary>IP；長度照資料表欄位的定義</summary>
        [StringLength(45)]
        public string? ip { get; set; }

        /// <summary>Port 那一格的字</summary>
        [StringLength(5)]
        public string? port { get; set; }

        /// <summary>VNC 密碼；不進資料庫，鎖在平台保險箱</summary>
        public string? password { get => secret; set { secret = value; Refresh(); } }
    }

    /// <summary>寫入動作的結果</summary>
    public class Answer
    {
        /// <summary>success、error 或 info（沒有改到什麼）</summary>
        public string kind { get; set; } = string.Empty;

        /// <summary>結果的那一句；新增機台那一列底下寫它（加入了綠字、填錯紅字）</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>新增機台：游標要放回去的那一格（name、ip、port）；填錯時那一格紅框；其他動作是空的</summary>
        public string field { get; set; } = string.Empty;

        /// <summary>新增機台：那一列接著要擺的字；填錯照打的留著，加入了是空的；編輯是那一台現在的值</summary>
        public MachineInput draft { get; set; } = new();

        /// <summary>編輯、移除對著的那一台怎麼認（名稱，沒填寫 IP:Port）</summary>
        public string title { get; set; } = string.Empty;

        /// <summary>改遠端路徑擋下時是哪一台、打的字；其他動作是 0 與空的</summary>
        public int path_id { get; set; }

        /// <summary>改遠端路徑擋下時打的字</summary>
        public string path { get; set; } = string.Empty;

        /// <summary>送出、測試連線沒有全部成功時記進日誌的原因（vw_vncscp 的 batch_log）；瀏覽、新增資料夾沒成功時是哪一台、哪一個資料夾、機台回了什麼（browse_log）；其他動作是空的</summary>
        public string reason { get; set; } = string.Empty;
    }

    #endregion
}
