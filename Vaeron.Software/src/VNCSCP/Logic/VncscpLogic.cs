using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using HelixStudio.Contract;
using Models.HelixStudio;
using VNCSCP.Core;
using VNCSCP.Store;

namespace VNCSCP.Logic;

/// <summary>VNCSCP 的邏輯：使用者的一個動作一支方法，查、做、寫回依序寫在裡面</summary>
/// <remarks>
/// 查與寫、讀本機的資料夾交給 VncscpStore；連機台交給 Core.Rfb；封存的月份交給平台的封存；自己不碰資料庫也不碰畫面。
/// 篩選、計數、先後、每一格的字、能不能按、檢查打的字、機台的狀態、沒成功的原因、勾了幾台、不能傳的原因、上次傳的那一批、傳完的結果、上傳之前要建的資料夾都是 vw_vncscp 算好的；
/// 這裡只照 type 挑列、攤成畫面要的形狀，與算出要新增的那幾列。畫面上的值照 <see cref="Ask"/> 交給 vw_vncscp。
/// 只在使用者做事時才連機台（點一台看它的資料夾、上傳、下載、下指令），做完就關；不定時連、不自己去連。
/// 連機台的每一步在背景做（畫面不卡），進度每到一個千分點才交回畫面這一邊。
/// 不在資料庫裡的只有這幾樣：正在傳的那一件的進度（跟著 Rfb 的回報寫在那一台的 <see cref="Live"/> 上）、機台上的資料夾讀到的每一項（<see cref="Peek"/>）、
/// 本機的資料夾讀到的每一項（<see cref="Shelf"/>）、每一台的終端機畫面上的字（<see cref="Term"/>）。
/// 寫入的動作都回 <see cref="Answer"/>，畫面接著再要一次 <see cref="Main"/>。
/// </remarks>
public class VncscpLogic(VncscpStore store, ISecrets secrets, IArchiveReader archive)
{
    #region 這一頁正在做的事

    /// <summary>勾了的每一台的編號（含被搜尋藏起來的）；查的時候交給 vw_vncscp</summary>
    private readonly HashSet<int> picked = [];

    /// <summary>正在上傳或下載的每一台：開始時放進來、那一台結束時拿掉；主畫面照編號掛在那一台上</summary>
    private readonly Dictionary<int, Live> running = [];

    /// <summary>這一批：正在做什麼、哪一批、傳的時候的總進度</summary>
    private readonly Batch batch = new();

    /// <summary>這一次開著時最後傳完的那一批（分頁列右邊寫它的結果）；還沒傳過、或按了全部取消是 null</summary>
    private Guid? last;

    /// <summary>點選的那一台（下面的檔案、終端機對的就是它）；還沒點是 0</summary>
    private int view;

    /// <summary>機台上的資料夾：正在看哪一台、哪一個資料夾、讀到哪一步、讀到的每一項與勾了的；還沒看過是 null</summary>
    private Peek? peek;

    /// <summary>本機的資料夾：哪一個、讀到的每一項、勾了的</summary>
    private readonly Shelf shelf = new();

    /// <summary>本機的資料夾的監看；沒在看是 null</summary>
    private IDisposable? watching;

    /// <summary>本機的資料夾有變動、還沒重讀：1；同一陣變動只叫畫面一次</summary>
    private int dirty;

    /// <summary>下載時本機已有同名的每一個檔（等使用者選蓋掉或略過）；沒有在等是空的</summary>
    private List<string> clash = [];

    /// <summary>每一台的終端機：一台一個，換一台再換回來內容還在</summary>
    private readonly Dictionary<int, Term> terms = [];

    #endregion

    #region 主畫面

    /// <summary>這一頁顯示出來、搜尋、改日期範圍、勾、寫完之後：搜得到的機台、本機與機台上的資料夾、符合搜尋與日期的紀錄（日期範圍涵蓋到封存過的月份就連封存檔一起讀），與跟著正在跑的那一件走的值</summary>
    /// <remarks>畫面上打的（搜尋字、日期框、新增機台那一列打的字與結果、擋下的那一格、要移除的是哪一台、新增資料夾那一格）照畫面上那一份帶回去，其他都是這一刻 vw_vncscp 的樣子。</remarks>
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
            view = view,
            word = typed.log_query,
            from = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            pick = typed.pick_id,
            cell = typed.cell_id > 0 ? new CellAsk { id = typed.cell_id, field = typed.cell_field, value = typed.cell_typed } : null,
            local = shelf.Json(),
            browse = peek?.Json(typed.browse_name, typed.browse_tried),
            clash = clash,
            mode = batch.mode,
            running = [.. running.Keys],
            run = batch.run,
            last = last,
            lower = typed.lower,
            open = typed.add_open,
            removing = typed.remove_id,
        }, archived);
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

        // 機台上的資料夾：正在看的那一個、位置的每一段、裡面的每一項、沒成功的可能原因；還沒點機台時只有清單上那一行
        var remote = rows
            .Where(row => row.type == "browse")
            .Select(row => new BrowseView
            {
                on = true,
                machine_id = row.id ?? 0,
                title = $"{row.title}",
                here = $"{row.here}",
                crumbs = [.. rows.Where(one => one.type == "crumb").Select(one => new CrumbRow { text = $"{one.entry_name}", dir = $"{one.here}", here = one.same_path == true, away = one.away == true, mono = one.mono == true })],
                note = $"{row.browse_note}",
                note_on = row.note_on == true,
                fault_on = row.fault_on == true,
                fault_title = $"{row.fault_title}",
                reply_text = $"{row.reply_text}",
                reply_from = $"{row.reply_from}",
                causes = [.. rows.Where(one => one.type == "reason").Select(one => new CauseRow { n = $"{one.id}", text = $"{one.cause_text}" })],
                adding = typed.browse_adding && row.ready == true,
                name_line = $"{row.name_line}",
                name_bad = row.name_bad == true,
                entries = [.. rows.Where(one => one.type == "entry").Select(one => new EntryRow
                {
                    id = one.id ?? 0,
                    name = $"{one.entry_name}",
                    entry_tip = $"{one.entry_tip}",
                    size_text = $"{one.size_text}",
                    size_sort = one.size_sort,
                    size_ink = one.size_ink,
                    mtime_text = one.mtime_text,
                    mtime_sort = one.mtime_sort,
                    name_sort = one.name_sort ?? 0,
                    picked = one.picked == true,
                    go = one.here,
                })],
                none_text = $"{row.browse_none}",
                can_new = row.can_new == true,
                check_path = row.ready == true && row.drives != true ? "picked" : string.Empty,
                term_title = $"{row.term_title}",
            })
            .DefaultIfEmpty(new BrowseView { none_text = $"{summary.remote_none}", term_title = $"{summary.term_title}" })
            .First();

        // 正在跑的那一批那一行：完成幾台、傳了多少由 vw_vncscp 算，還在傳的那幾台由 Batch 照進度加上去
        batch.head = $"{summary.run_text}";
        batch.done = summary.run_done ?? 0;
        batch.total_kb = $"{summary.run_total_kb}";
        batch.at = $"{summary.run_at}";

        // 畫面綁的還是同一個 Batch：值換了要它重讀那一行，不然停在上一次的字
        batch.Refresh();

        // 機台：正在跑的掛上那一件；正在連過去看資料夾的那一台寫連線中
        var machines = rows.Where(row => row.type == "machine").Select(row => new MachineRow
        {
            id = row.id ?? 0,
            title = $"{row.title}",
            name_text = $"{row.name_text}",
            ip_text = $"{row.ip_text}",
            port_text = $"{row.port_text}",
            path_text = $"{row.path_text}",
            ip_bad = row.ip_bad == true,
            port_bad = row.port_bad == true,
            path_bad = row.path_bad == true,
            path_title = $"{row.path_title}",
            secret_on = row.secret_on == true,
            secret_title = $"{row.secret_title}",
            state_text = $"{row.state_text}",
            state_title = $"{row.state_title}",
            state_ink = row.state_ink,
            state_sort = row.state_sort,
            retry_on = row.retry_on == true,
            retry_title = $"{row.retry_title}",
            stop_title = $"{row.stop_title}",
            picked = row.picked == true,
            linking = peek is { phase: "connect" } && peek.machine == row.id,
            live = running.GetValueOrDefault(row.id ?? 0),
        }).ToList();

        // 點選的那一台的終端機（點它的時候開好的）
        var term = terms.GetValueOrDefault(view);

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
            cell_id = typed.cell_id,
            cell_field = typed.cell_field,
            cell_typed = typed.cell_typed,
            browse_adding = typed.browse_adding,
            browse_name = typed.browse_name,
            browse_tried = typed.browse_tried,
            add_open = typed.add_open,
            remove_id = typed.remove_id,

            // 機台
            machines = machines,
            view_row = machines.FirstOrDefault(row => row.id == view),
            machine_count = summary.machine_count ?? 0,
            has_machines = summary.has_machines == true,
            no_machines = summary.no_machines == true,
            last_count = summary.last_count ?? 0,
            last_title = $"{summary.last_title}",
            has_last = summary.has_last == true,
            hidden_count = summary.hidden_count ?? 0,
            hidden_on = summary.hidden_on == true,
            remove_on = typed.remove_id > 0 && summary.remove_text is not null,
            remove_text = $"{summary.remove_text}",
            act_on = machines.Any(row => row.act_text is not null),
            cell_note = $"{summary.cell_note}",
            cell_bad = summary.cell_note is not null,

            // 新增機台那一列
            add_closed = summary.add_closed == true,
            first_use = summary.first_use == true,

            // 下面那一塊
            lower_files = typed.lower == "files",
            lower_term = typed.lower == "term",
            lower_log = typed.lower == "log",
            tab_note = $"{summary.tab_note}",
            tab_ink = $"{summary.tab_ink}",

            // 本機的資料夾
            folder_text = $"{summary.folder_text}",
            folder_on = summary.folder_on == true,
            local_none = $"{summary.local_none}",
            local = [.. rows.Where(row => row.type == "local").Select(row => new EntryRow
            {
                id = row.id ?? 0,
                name = $"{row.entry_name}",
                entry_tip = $"{row.entry_name}",
                size_text = $"{row.size_text}",
                size_sort = row.size_sort,
                size_ink = row.size_ink,
                mtime_text = row.mtime_text,
                mtime_sort = row.mtime_sort,
                name_sort = row.name_sort ?? 0,
                picked = row.picked == true,
            })],
            clash_on = summary.clash_on == true,
            clash_title = $"{summary.clash_title}",
            clashes = [.. rows.Where(row => row.type == "clash").Select(row => $"{row.entry_name}")],

            // 中間那兩顆
            can_up = summary.can_up == true,
            can_down = summary.can_down == true,
            mid_note = $"{summary.mid_note}",

            // 機台上的資料夾、終端機
            browse = remote,
            term = term,
            term_on = term is not null,

            // 紀錄：符合搜尋與日期的每一筆，清單上選到的是右邊那一筆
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
            archive = archived,
            none_text = $"{summary.none_text}",

            // 跟著正在跑的那一件走的值
            batch = batch,
            locked = locked,
            free = !locked,
            pane_free = !locked && summary.clash_on != true,
            uploading = batch.mode == "up",
            downloading = batch.mode == "down",
        };
    }

    /// <summary>勾或取消一台、按全選：看得到的那幾台照表格寫回的勾記下來；被搜尋藏起來的不動；等著選蓋掉或略過的那一次下載就不等了</summary>
    /// <param name="shown">看得到的每一台，勾已經是表格寫回的</param>
    public Answer Check(IReadOnlyList<MachineRow> shown)
    {
        // 看得到的每一台照表格寫回的勾記下來（正在傳的時候表格的勾選框按不下去）
        foreach (var row in shown)
        {
            if (row.picked) picked.Add(row.id);
            else picked.Remove(row.id);
        }

        // 勾的機台換了：同名的檔要重新看
        clash = [];

        return new Answer { kind = "success" };
    }

    /// <summary>改勾上次的：只勾上次上傳或下載的那一批（畫面先清掉搜尋）</summary>
    public Answer CheckLast()
    {
        // 上次傳的那一批，vw_vncscp 的 summary 列帶著
        var summary = store.QueryItem(new Ask { picked = [.. picked], ids = [], mode = batch.mode }).Single(row => row.type == "summary");

        // 改不了的原因：正在傳
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: $"{summary.lock_text}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 只勾上次傳的那幾台
        if (faults.Count == 0)
        {
            picked.Clear();
            picked.UnionWith(summary.last_ids ?? []);
            clash = [];
        }

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"{summary.last_title}" })
            .First();
    }

    #endregion

    #region 本機的資料夾

    /// <summary>打開這一頁、按了「瀏覽…」選資料夾、本機的資料夾有變動、下載完：讀一次本機的資料夾最上面那一層；換了資料夾就記一列 scan、換一個看它的變動</summary>
    /// <remarks>again 照現在的資料夾再讀一次（還沒選過就讀上次選的那一個，資料庫記著）；folder 是選的那一個，對話框按了取消是空的，就不換。
    /// 讀到的每一項不寫進資料庫，查主畫面時交給 vw_vncscp 排先後、寫成字。</remarks>
    /// <param name="kind">again（再讀一次現在的資料夾）、folder（選了資料夾）</param>
    /// <param name="chosen">選的資料夾；again 是空字串</param>
    /// <param name="changed">本機的資料夾有變動時叫它（在系統的執行緒上）；同一陣變動在重讀之前只叫一次</param>
    public Answer Scan(string kind, string chosen, Action changed)
    {
        // 現在的資料夾：這一次開著時選過的，不然是資料庫記著的最後一次（vw_vncscp 的 summary 列帶著）
        var kept = shelf.folder.Length > 0 ? shelf.folder : $"{store.QueryItem(new Ask { ids = [] }).Single(row => row.type == "summary").scan_folder}";
        Interlocked.Exchange(ref dirty, 0);

        // 這一次讀哪裡：選了就是選的（按了取消就照原本的），不然照原本的
        var where = kind == "folder" && chosen.Length > 0 ? chosen.TrimEnd('\\') + "\\" : kept;
        var moved = kind == "folder" && chosen.Length > 0 && where != kept;

        // 換了資料夾：記一列，勾的清掉
        List<vncscp> scans = moved ? [new vncscp { type = "scan", folder = where }] : [];

        store.InsertVncscpList(scans);

        if (where != shelf.folder)
        {
            shelf.on.Clear();
            clash = [];
        }

        // 讀一次最上面那一層；已經不在的勾拿掉
        shelf.folder = where;
        shelf.gone = where.Length > 0 && !store.QueryFolder(where);
        shelf.entries = store.ReadLocalList(where);
        shelf.on.IntersectWith(shelf.entries.Select(one => one.name));

        // 換一個看：裡面有變動先記下，重讀之前同一陣變動只叫一次
        if (watching is null || moved)
        {
            watching?.Dispose();
            watching = store.WatchLocal(where, () =>
            {
                if (Interlocked.Exchange(ref dirty, 1) == 0) changed();
            });
        }

        return new Answer { kind = "success", message = where };
    }

    /// <summary>勾或取消本機的一項、按全選：照表格寫回的勾記下來</summary>
    /// <param name="shown">本機清單上的每一項，勾已經是表格寫回的</param>
    public Answer CheckLocal(IReadOnlyList<EntryRow> shown)
    {
        // 照表格寫回的勾記下來
        shelf.on.Clear();
        shelf.on.UnionWith(shown.Where(row => row.picked).Select(row => row.name));

        return new Answer { kind = "success" };
    }

    /// <summary>離開這一頁：不再看本機的資料夾的變動；傳到一半的照樣傳完、照樣記下來</summary>
    public Answer Leave()
    {
        // 不再看本機的資料夾
        watching?.Dispose();
        watching = null;

        return new Answer { kind = "success" };
    }

    #endregion

    #region 機台上的資料夾

    /// <summary>點一台機台、再試一次、位置的一段、清單上的資料夾或磁碟、看機台上的這個資料夾：連到那一台，用它的 UltraVNC 檔案傳輸列出那個資料夾，列完就關；記一列 link</summary>
    /// <remarks>下面的檔案、終端機換成對著這一台。走進別的資料夾（follow）而且列得出、能當遠端路徑時，那一台的遠端路徑跟著換成它（記一列 path）。
    /// 那一台正在傳送就不連（同一台同時只用一條連線），寫傳送中、傳完再列。連線中又點了別台，前一次就不等了。</remarks>
    /// <param name="id">那一台的編號；0 是正在看的那一台</param>
    /// <param name="dir">要看的資料夾（以 \ 結尾，空字串是磁碟清單）；null 是從那一台現在的遠端路徑開始，沒填或寫法不對就從磁碟清單開始</param>
    /// <param name="follow">走進去的：列得出的話遠端路徑跟著換</param>
    /// <param name="changed">開始連線、開始讀取時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Browse(int id, string? dir, bool follow, Action changed)
    {
        // 哪一台：給了就是它，沒給是正在看的那一台；它現在的樣子（連哪裡、從哪一個資料夾開始，vw_vncscp 寫好的）
        var which = id > 0 ? id : view;
        var held = store.QueryItem(new Ask { picked = [.. picked], ids = [which] }).Where(row => row.type == "machine").ToList();

        // 看不了的原因
        var faults = new[]
            {
                (Fault: held.Count == 0, Text: "找不到這一台，可能已經移除了"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 下面換成看這一台，它的終端機開好；前一次還在連的就不等了；等著選蓋掉或略過的那一次下載也不等了
        var machine = held[0];
        Open(machine);
        var before = peek;
        before?.cut.Cancel();
        var now = new Peek { machine = which, dir = dir ?? $"{machine.start_dir}", phase = running.ContainsKey(which) ? "busy" : "connect" };
        peek = now;
        view = which;
        clash = [];
        changed();

        // 那一台正在傳送：不連，傳完再列
        if (now.phase == "busy")
        {
            return new Answer { kind = "info", message = "busy" };
        }

        // 連上、登入、打開檔案傳輸，讀那一個資料夾；讀完、讀不到都關掉（連線的每一步在背景做，畫面不卡）
        var started = DateTime.UtcNow;
        int? connected = null;
        var (outcome, step, detail, reply) = ("ok", (string?)null, (string?)null, (string?)null);

        try
        {
            using var session = new Rfb.Session();
            var secret = secrets.Secret($"machine:{which}");
            await Task.Run(() => Rfb.Login(session, $"{machine.ip}", machine.port ?? 0, secret, () => { }, now.cut.Token));
            connected = session.ConnectedMs;
            await Task.Run(() => Rfb.Open(session, now.cut.Token));
            now.phase = "list";
            if (peek == now) changed();
            now.entries = await Task.Run(() => Rfb.List(session, now.dir, now.cut.Token));
            now.phase = "ready";
        }
        catch (OperationCanceledException)
        {
            (now.phase, outcome) = (string.Empty, "cancelled");
        }
        catch (Rfb.Fault fault)
        {
            (now.phase, now.outcome, now.step, now.detail, now.reply) = ("fail", fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            (outcome, step, detail, reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
        }
        catch (Exception error)
        {
            // 其他錯（例：保險箱解不開）：照原文寫在那一塊、記進日誌
            (now.phase, now.outcome, now.step, now.detail, now.reply) = ("fail", "error", null, error.Message, error.Message);
            (outcome, step, detail, reply) = ("error", null, error.Message, error.Message);
        }

        // 記下這一次連線（機台那一列的狀態、紀錄照它寫）
        store.InsertVncscpList([new vncscp
        {
            type = "link",
            machine_id = which,
            ip = machine.ip,
            port = machine.port,
            remote_path = now.dir.Length > 0 ? now.dir : null,
            started_at = started,
            connected_ms = connected,
            outcome = outcome,
            step = step,
            detail = detail,
            reply = reply,
        }]);

        // 這一次看到的事實（vw_vncscp 寫好的）：走進去而且能當遠端路徑、跟現在的不一樣，遠端路徑跟著換
        var said = store.QueryItem(new Ask { picked = [.. picked], ids = [], browse = now.Json(string.Empty, false) }).FirstOrDefault(row => row.type == "browse");
        List<vncscp> paths = follow && said?.follow_path is { Length: > 0 } path && !running.ContainsKey(which) ? [new vncscp { type = "path", machine_id = which, remote_path = path }] : [];

        store.InsertVncscpList(paths);

        return now.phase == "ready"
            ? new Answer { kind = "success", message = $"{now.entries.Count}" }
            : new Answer { kind = outcome == "cancelled" ? "info" : "error", message = outcome, reason = $"{said?.browse_log}" };
    }

    /// <summary>勾或取消機台上的一項、按全選：照表格寫回的勾記下來</summary>
    /// <param name="shown">機台上的資料夾清單上的每一項，勾已經是表格寫回的</param>
    public Answer CheckRemote(IReadOnlyList<EntryRow> shown)
    {
        // 照表格寫回的勾記下來
        peek?.on.Clear();
        peek?.on.UnionWith(shown.Where(row => row.picked).Select(row => row.name));
        clash = [];

        return new Answer { kind = "success" };
    }

    /// <summary>新增資料夾：名稱檢查過（vw_vncscp 照讀到的每一項查）才連過去請機台建，建好留在原來的資料夾、重新列一次看得到它；機台建不出就照實寫收到的回覆；記一列 link</summary>
    /// <param name="name">打的名稱</param>
    /// <param name="changed">開始連線、開始讀取時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> MakeDir(string name, Action changed)
    {
        // 這個名稱能不能建、那一台連哪裡
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [peek?.machine ?? 0], browse = peek?.Json(name, true), mode = batch.mode, running = [.. running.Keys], clash = clash });
        var look = rows.FirstOrDefault(row => row.type == "browse");
        var held = rows.Where(row => row.type == "machine").ToList();

        // 建不成的原因
        var faults = new[]
            {
                (Fault: look?.can_new != true || held.Count == 0, Text: "還沒讀到這個資料夾"),
                (Fault: look?.name_fault is { Length: > 0 }, Text: $"{look?.name_fault}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 連上、登入、打開檔案傳輸，請機台建，再讀一次那個資料夾；做完就關
        var machine = held[0];
        var now = peek!;
        var made = name.Trim();
        var started = DateTime.UtcNow;
        int? connected = null;
        var (outcome, step, detail, reply) = ("ok", (string?)null, (string?)(now.dir + made), (string?)null);
        now.phase = "connect";
        changed();

        try
        {
            using var session = new Rfb.Session();
            var secret = secrets.Secret($"machine:{now.machine}");
            await Task.Run(() => Rfb.Login(session, $"{machine.ip}", machine.port ?? 0, secret, () => { }, now.cut.Token));
            connected = session.ConnectedMs;
            await Task.Run(() => Rfb.Open(session, now.cut.Token));
            await Task.Run(() => Rfb.MakeDir(session, now.dir + made, now.cut.Token));
            now.phase = "list";
            if (peek == now) changed();
            now.entries = await Task.Run(() => Rfb.List(session, now.dir, now.cut.Token));
            now.phase = "ready";
        }
        catch (OperationCanceledException)
        {
            (now.phase, outcome) = (string.Empty, "cancelled");
        }
        catch (Rfb.Fault fault)
        {
            (now.phase, now.outcome, now.step, now.detail, now.reply, now.made) = ("fail", fault.Outcome, fault.Step, fault.Detail, fault.Reply, fault.Outcome == "mkdir" ? made : string.Empty);
            (outcome, step, detail, reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
        }
        catch (Exception error)
        {
            (now.phase, now.outcome, now.step, now.detail, now.reply) = ("fail", "error", null, error.Message, error.Message);
            (outcome, step, detail, reply) = ("error", null, error.Message, error.Message);
        }

        // 記下這一次連線與它建的資料夾
        store.InsertVncscpList([new vncscp
        {
            type = "link",
            machine_id = now.machine,
            ip = machine.ip,
            port = machine.port,
            remote_path = now.dir,
            started_at = started,
            connected_ms = connected,
            outcome = outcome,
            step = step,
            detail = detail,
            reply = reply,
        }]);

        // 沒建成的事實，vw_vncscp 寫好的
        var said = now.phase == "ready" ? null : store.QueryItem(new Ask { picked = [.. picked], ids = [], browse = now.Json(string.Empty, false) }).FirstOrDefault(row => row.type == "browse");

        return now.phase == "ready"
            ? new Answer { kind = "success", message = made }
            : new Answer { kind = "error", message = outcome, reason = $"{said?.browse_log}" };
    }

    #endregion

    #region 上傳與下載

    /// <summary>上傳：左邊勾的檔案與資料夾（資料夾連它本身與裡面的）傳到勾選的每台機台各自的遠端路徑，一台一條連線同時傳；每台開始寫一列 start，結束寫一列 send</summary>
    /// <remarks>勾的有一台沒填遠端路徑、沒勾左邊的項目就不傳（原因 vw_vncscp 寫好）。要傳的每一個檔開始前先寫成 file 列，試過的每一個檔寫成 put 列。
    /// 連不上（等 Windows 回報）、被拒、傳到一半斷掉，照 Rfb 給的事實寫進那一台；按了那一台的取消是 cancelled、全部取消是 stopped，傳到多少照實記下；其他台照傳。
    /// UltraVNC 收檔沒有冪等的認法（同一個檔再傳一次就是再寫一次），所以沒寫完的那一台不自動重傳，由使用者看了結果再按一次。
    /// 點選的那一台也在這一批裡的話，傳完用同一條連線把正在看的資料夾再列一次，右邊看得到剛傳上去的。</remarks>
    /// <param name="changed">開始時與每一台結束時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Upload(Action changed)
    {
        // 能不能傳（vw_vncscp 寫好的原因）、要傳的每一個檔與資料夾
        var summary = store.QueryItem(new Ask { picked = [.. picked], ids = [], local = shelf.Json(), browse = peek?.Json(string.Empty, false), clash = clash, mode = batch.mode }).Single(row => row.type == "summary");
        var sheet = summary.can_up == true ? store.ReadUploadList(shelf.folder, [.. shelf.on]) : [];

        // 傳不成的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: $"{summary.lock_text}"),
                (Fault: summary.lock_text is null && $"{summary.why_up}".Length > 0, Text: $"{summary.why_up}"),
                (Fault: summary.can_up == true && sheet.Count == 0, Text: "勾的項目已經不在本機的資料夾裡"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 這一批要傳的每一個檔與資料夾先記下來（整批每一台傳的都是這一份）
        var group = Guid.NewGuid();
        var total = sheet.Sum(one => one.bytes ?? 0);

        store.InsertVncscpList([.. sheet.Select(one => new vncscp { type = "file", batch = group, local_path = one.local_path, relative = one.relative, bytes = one.bytes, mtime = one.mtime })]);

        // 勾的每一台（不管搜尋）現在的樣子、傳到哪裡、要先建的資料夾
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [.. picked], run = group });
        var files = sheet.Where(one => one.bytes is not null).Select(one => (one.local_path, one.relative)).ToList();

        // 每台一件，先記下開始傳（同一批同一台只能開始一次）
        var jobs = rows
            .Where(row => row.type == "machine")
            .Select(row => (Machine: row, Live: new Live { mode = "up", started = DateTime.UtcNow, total = total }))
            .ToList();

        store.InsertVncscpList([.. jobs.Select(job => new vncscp { type = "start", batch = group, machine_id = job.Machine.id, bytes = total })]);

        // 掛上正在跑的那一件；右邊還沒列出來的那一台寫傳送中
        jobs.ForEach(job => running[job.Machine.id ?? 0] = job.Live);
        batch.mode = "up";
        batch.run = group;
        batch.lives = [.. jobs.Select(job => job.Live)];
        batch.Refresh();
        var seen = peek;

        if (seen is not null && running.ContainsKey(seen.machine) && seen.phase != "ready")
        {
            seen.cut.Cancel();
            seen.phase = "busy";
        }

        changed();

        // 同時傳：一台一條連線；每台結束就寫下結果
        await Task.WhenAll(jobs.Select(async job =>
        {
            using var session = new Rfb.Session();
            var (outcome, step, detail, reply) = ("ok", (string?)null, (string?)null, (string?)null);
            var puts = new List<Rfb.Put>();
            List<Rfb.Entry>? listed = null;
            var moved = 0L;
            var mark = -1L;

            // 進度：連線在背景傳，每傳到一個千分點才交回畫面這一邊更新一次那一台與這一批的字
            IProgress<long> progress = new Progress<long>(sent =>
            {
                job.Live.sent = Math.Max(job.Live.sent, sent);
                batch.Refresh();
                job.Live.Refresh();
            });

            // 用保險箱裡的密碼登入、打開檔案傳輸，傳到這台的遠端路徑；每個檔結束記下它傳到沒有（建不出的跳過、其他照傳，傳到一半的也記）
            try
            {
                var secret = secrets.Secret($"machine:{job.Machine.id}");
                await Task.Run(() => Rfb.Login(session, $"{job.Machine.ip}", job.Machine.port ?? 0, secret, () => { }, job.Live.cut.Token));
                job.Live.connected_ms = session.ConnectedMs;
                await Task.Run(() => Rfb.Open(session, job.Live.cut.Token));
                job.Live.phase = "send";
                job.Live.Refresh();

                try
                {
                    await Task.Run(() => Rfb.Send(session, files, $"{job.Machine.send_root}", job.Machine.send_dirs ?? [], sent =>
                    {
                        var now = total == 0 ? 1000 : sent * 1000 / total;
                        Volatile.Write(ref moved, sent);
                        if (Interlocked.Exchange(ref mark, now) != now) progress.Report(sent);
                    }, puts.Add, job.Live.cut.Token));
                }
                catch (Rfb.Fault fault) when (fault.Outcome == "cannot-create")
                {
                    (outcome, step, detail, reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
                }

                // 傳完把收了檔的每一個資料夾再列一次：UltraVNC 先寫成暫存名稱、收完才改成原名，改不過去（機台上有程式開著同名的檔、同名的是資料夾）它不說。
                // 暫存檔還在、清單裡沒有那個檔、或大小不一樣，就是機台沒放進去：那個檔改記成建不出，留在機台上的暫存檔刪掉（刪不掉就留著）
                foreach (var folder in puts.Where(one => one.Outcome == "ok").GroupBy(one => one.Remote[..(one.Remote.LastIndexOf('\\') + 1)], StringComparer.OrdinalIgnoreCase).ToList())
                {
                    var inside = await Task.Run(() => Rfb.List(session, folder.Key, job.Live.cut.Token));

                    foreach (var one in folder.ToList())
                    {
                        var name = one.Remote[(one.Remote.LastIndexOf('\\') + 1)..];
                        var left = inside.FirstOrDefault(entry => !entry.Folder && entry.Name.Equals(Rfb.Partial + name, StringComparison.OrdinalIgnoreCase));

                        if (left is null && inside.Any(entry => !entry.Folder && entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && entry.Size == one.Bytes)) continue;

                        puts[puts.IndexOf(one)] = one with { Outcome = "cannot-create", Reply = left?.Name };
                        (outcome, step, detail, reply) = outcome == "ok" ? ("cannot-create", "place", one.Remote, left?.Name) : (outcome, step, detail, reply);

                        try
                        {
                            if (left is not null) await Task.Run(() => Rfb.Remove(session, folder.Key + left.Name, job.Live.cut.Token));
                        }
                        catch (Rfb.Fault fault) when (fault.Outcome == "delete")
                        {
                        }
                    }
                }

                // 點選的就是這一台：同一條連線把正在看的資料夾再列一次
                if (seen is not null && seen == peek && seen.machine == job.Machine.id && seen.phase is "ready" or "busy") listed = await Task.Run(() => Rfb.List(session, seen.dir, job.Live.cut.Token));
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
                // 其他錯（例：讀不到本機的檔、保險箱解不開）：照原文記進這一台的結果，紀錄、日誌都查得到
                (outcome, step, detail, reply) = ("error", null, error.Message, error.Message);
            }

            // 寫下這一台傳完的那一列與每一個試過的檔（紀錄照它列，這一台現在的樣子也照它算）；傳到多少照連線那一邊最後數到的
            job.Live.sent = Volatile.Read(ref moved);
            store.InsertVncscpList([new vncscp
            {
                type = "send",
                machine_id = job.Machine.id,
                batch = group,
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

            // 拿掉正在跑的那一件；右邊換成剛列到的（沒列到就是還沒列出來）
            job.Live.end = outcome == "ok" ? "ok" : outcome is "cancelled" or "stopped" ? "stop" : "fail";
            job.Live.cut.Dispose();
            running.Remove(job.Machine.id ?? 0);

            if (seen is not null && seen == peek && seen.machine == job.Machine.id)
            {
                seen.entries = listed ?? seen.entries;
                seen.phase = listed is not null || seen.phase == "ready" ? "ready" : string.Empty;
                seen.on.Clear();
            }

            batch.Refresh();
            changed();
        }));

        // 一批結束：收掉正在做的事；按了全部取消就不留這一批的結果；左邊勾的清掉
        batch.mode = string.Empty;
        batch.run = null;
        batch.Refresh();
        last = jobs.Any(job => job.Live.cancel == "stopped") ? null : group;
        shelf.on.Clear();

        // 這一批的結果：vw_vncscp 的 summary 列帶著；沒全部成功時，每一台沒成功的事實記進日誌
        var after = store.QueryItem(new Ask { picked = [.. picked], ids = [], last = group }).Single(row => row.type == "summary");

        return after.batch_ok == true
            ? new Answer { kind = "success", message = $"{after.batch_text}" }
            : new Answer { kind = "error", message = $"{after.batch_text}", reason = $"{after.batch_log}" };
    }

    /// <summary>下載：右邊勾的檔案與資料夾（資料夾連它本身與裡面的），從勾選的每台機台同一個遠端位置下載到本機的資料夾；勾了不只一台時每台各存進以機台名稱命名的資料夾</summary>
    /// <remarks>先連上勾選的每一台、列出要下載的每一個檔；本機已經有同名的檔就先不下載，列出來等使用者選（mode 是空的時），這一次只記成連線（link）。
    /// 選了蓋掉（over）或略過（skip）、或沒有同名的，才開始下載：每台開始寫一列 start、要傳的每一個檔寫一列 file，結束寫一列 fetch、試過的每一個檔寫一列 get（略過的、機台上沒有的也記）。
    /// 每個檔先下載成暫存檔，收完才換成它的名字（Rfb.Receive），收到一半停了不會蓋掉本機原本的檔。一台失敗不影響其他台；某個檔下載不了就跳過，其他照下載。</remarks>
    /// <param name="mode">本機已有同名的檔時怎麼辦：over 蓋掉、skip 略過；空字串是還沒選（有同名的就先列出來）</param>
    /// <param name="changed">開始時、每一台列完與結束時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Download(string mode, Action changed)
    {
        // 能不能下載（vw_vncscp 寫好的原因；選蓋掉或略過時不算等著選）、勾的每一台、從哪一個資料夾、存到哪裡
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [.. picked], local = shelf.Json(), browse = peek?.Json(string.Empty, false), clash = mode.Length > 0 ? [] : clash, mode = batch.mode });
        var summary = rows.Single(row => row.type == "summary");
        var from = peek?.dir ?? string.Empty;
        var names = peek?.on.ToList() ?? [];
        var many = summary.down_many == true;

        // 下載不成的原因
        var faults = new[]
            {
                (Fault: summary.lock_text is not null, Text: $"{summary.lock_text}"),
                (Fault: summary.lock_text is null && $"{summary.why_down}".Length > 0, Text: $"{summary.why_down}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 每台一件：存到本機的資料夾（勾了不只一台就是它底下以機台名稱命名的資料夾）
        var group = Guid.NewGuid();
        var jobs = rows
            .Where(row => row.type == "machine")
            .Select(row => new Fetch { machine = row, live = new Live { mode = "down", started = DateTime.UtcNow }, into = shelf.folder + (many ? $"{row.save_name}\\" : string.Empty), sub = many ? $"{row.save_name}\\" : string.Empty })
            .ToList();

        jobs.ForEach(job => running[job.machine.id ?? 0] = job.live);
        batch.mode = "down";
        batch.run = group;
        batch.lives = [.. jobs.Select(job => job.live)];
        batch.Refresh();
        clash = [];
        changed();

        // 第一段，同時做：連上每一台、列出那個資料夾，勾的每一項是檔案就是它、是資料夾就把裡面的都列出來、那一台沒有這一項就記成機台上沒有
        await Task.WhenAll(jobs.Select(async job =>
        {
            try
            {
                var secret = secrets.Secret($"machine:{job.machine.id}");
                await Task.Run(() => Rfb.Login(job.session, $"{job.machine.ip}", job.machine.port ?? 0, secret, () => { }, job.live.cut.Token));
                job.live.connected_ms = job.session.ConnectedMs;
                await Task.Run(() => Rfb.Open(job.session, job.live.cut.Token));
                var inside = await Task.Run(() => Rfb.List(job.session, from, job.live.cut.Token));

                foreach (var name in names)
                {
                    var found = inside.FirstOrDefault(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    var under = found is { Folder: true } ? await Task.Run(() => Rfb.Tree(job.session, from + found.Name + "\\", job.live.cut.Token)) : [];

                    if (found is null) job.files.Add(new FetchFile { relative = name, missing = true });
                    if (found is { Folder: false }) job.files.Add(new FetchFile { relative = found.Name, bytes = found.Size ?? 0, written = found.Written });
                    if (found is { Folder: true }) job.folders.Add(job.into + found.Name);
                    if (found is { Folder: true }) job.folders.AddRange(under.Where(one => one.Folder).Select(one => job.into + found.Name + "\\" + one.Name));
                    if (found is { Folder: true }) job.files.AddRange(under.Where(one => !one.Folder).Select(one => new FetchFile { relative = found.Name + "\\" + one.Name, bytes = one.Size ?? 0, written = one.Written }));
                }
            }
            catch (OperationCanceledException)
            {
                job.outcome = job.live.cancel;
            }
            catch (Rfb.Fault fault)
            {
                (job.outcome, job.step, job.detail, job.reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            }
            catch (Exception error)
            {
                (job.outcome, job.step, job.detail, job.reply) = ("error", null, error.Message, error.Message);
            }
        }));

        // 本機已經有同名的檔：哪幾個
        var existing = store.QueryExistingList([.. jobs.SelectMany(job => job.files.Where(one => !one.missing).Select(one => job.into + one.relative))]);

        jobs.ForEach(job => job.files.ForEach(one => one.clash = existing.Contains(job.into + one.relative)));
        var same = jobs.SelectMany(job => job.files.Where(one => one.clash).Select(one => job.sub + one.relative)).ToList();

        // 還沒選蓋掉或略過：先不下載，列出來等使用者選；這一次每一台只記成連線，連線都關掉
        if (same.Count > 0 && mode.Length == 0)
        {
            store.InsertVncscpList([.. jobs.Select(job => new vncscp
            {
                type = "link",
                machine_id = job.machine.id,
                ip = job.machine.ip,
                port = job.machine.port,
                remote_path = from,
                started_at = job.live.started,
                connected_ms = job.live.connected_ms,
                outcome = job.outcome,
                step = job.step,
                detail = job.detail,
                reply = job.reply,
            })]);

            jobs.ForEach(job =>
            {
                job.session.Dispose();
                job.live.cut.Dispose();
                running.Remove(job.machine.id ?? 0);
            });
            batch.mode = string.Empty;
            batch.run = null;
            batch.Refresh();
            clash = same;

            return new Answer { kind = "warning", message = $"本機已有同名的 {same.Count} 個檔，沒有蓋掉" };
        }

        // 選了略過：同名的那幾個不下載
        jobs.ForEach(job => job.files.ForEach(one => one.skip = one.clash && mode == "skip"));
        jobs.ForEach(job => job.live.total = job.files.Where(one => !one.skip && !one.missing).Sum(one => one.bytes));
        batch.Refresh();

        // 每台先記下開始下載與要傳的每一個檔（同一批同一台只能開始一次）
        store.InsertVncscpList([.. jobs.Select(job => new vncscp { type = "start", batch = group, machine_id = job.machine.id, bytes = job.live.total }),
            .. jobs.SelectMany(job => job.files.Select(one => new vncscp { type = "file", batch = group, machine_id = job.machine.id, relative = one.relative, bytes = one.bytes, mtime = one.written }))]);
        changed();

        // 第二段，同時做：每一台用同一條連線一個一個下載；每台結束就寫下結果
        await Task.WhenAll(jobs.Select(async job =>
        {
            var gots = new List<Rfb.Got>();
            var moved = 0L;
            var mark = -1L;
            var whole = job.live.total;
            List<Rfb.Want> wants = [.. job.files.Where(one => !one.skip && !one.missing).Select(one => new Rfb.Want(from + one.relative, job.into + one.relative, one.relative, one.written))];

            // 進度：連線在背景收，每收到一個千分點才交回畫面這一邊更新一次那一台與這一批的字
            IProgress<long> progress = new Progress<long>(got =>
            {
                job.live.sent = Math.Max(job.live.sent, got);
                batch.Refresh();
                job.live.Refresh();
            });

            // 每個檔結束記下它下載到沒有（機台開不了的、本機寫不進去的跳過，其他照下載）
            try
            {
                if (job.outcome == "ok")
                {
                    job.live.phase = "send";
                    job.live.Refresh();
                    await Task.Run(() => Rfb.Receive(job.session, wants, [.. job.folders], got =>
                    {
                        var now = whole == 0 ? 1000 : got * 1000 / whole;
                        Volatile.Write(ref moved, got);
                        if (Interlocked.Exchange(ref mark, now) != now) progress.Report(got);
                    }, gots.Add, job.live.cut.Token));
                }
            }
            catch (OperationCanceledException)
            {
                job.outcome = job.live.cancel;
            }
            catch (Rfb.Fault fault)
            {
                (job.outcome, job.step, job.detail, job.reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
            }
            catch (Exception error)
            {
                // 其他錯（例：本機的資料夾建不出來）：照原文記進這一台的結果
                (job.outcome, job.step, job.detail, job.reply) = ("error", null, error.Message, error.Message);
            }

            job.session.Dispose();
            job.live.sent = Volatile.Read(ref moved);

            // 這一台怎麼結束：連線沒出事的話，有檔機台上沒有是 missing，有檔沒傳成是 failed（帶第一個的檔名與原因）
            var gone = job.files.Where(one => one.missing).Select(one => one.relative).Concat(gots.Where(one => one.Outcome == "missing").Select(one => one.Relative)).ToList();
            var lost = gots.Where(one => one.Outcome is "aborted" or "cannot-write").ToList();

            if (job.outcome == "ok" && gone.Count > 0) (job.outcome, job.step, job.detail) = ("missing", "request", from + gone[0]);
            else if (job.outcome == "ok" && lost.Count > 0) (job.outcome, job.step, job.detail, job.reply) = ("failed", "receive", from + lost[0].Relative, lost[0].Reply);

            // 寫下這一台下載完的那一列與每一個檔的結果（略過的、機台上沒有的也記）
            store.InsertVncscpList([new vncscp
            {
                type = "fetch",
                machine_id = job.machine.id,
                batch = group,
                remote_path = from,
                local_path = job.into,
                ip = job.machine.ip,
                port = job.machine.port,
                started_at = job.live.started,
                connected_ms = job.live.connected_ms,
                sent_bytes = job.live.sent,
                outcome = job.outcome,
                step = job.step,
                detail = job.detail,
                reply = job.reply,
            }, .. job.files.Where(one => one.skip || one.missing).Select(one => new vncscp
            {
                type = "get",
                machine_id = job.machine.id,
                batch = group,
                relative = one.relative,
                bytes = one.bytes,
                sent_bytes = 0,
                outcome = one.missing ? "missing" : "skipped",
            }), .. gots.Select(one => new vncscp
            {
                type = "get",
                machine_id = job.machine.id,
                batch = group,
                relative = one.Relative,
                bytes = one.Bytes,
                sent_bytes = one.Received,
                outcome = one.Outcome,
                reply = one.Reply,
            })]);

            // 拿掉正在跑的那一件
            job.live.end = job.outcome == "ok" ? "ok" : job.outcome is "cancelled" or "stopped" ? "stop" : "fail";
            job.live.cut.Dispose();
            running.Remove(job.machine.id ?? 0);
            batch.Refresh();
            changed();
        }));

        // 一批結束：收掉正在做的事；按了全部取消就不留這一批的結果；右邊勾的清掉，本機的資料夾再讀一次（看得到剛下載的）
        batch.mode = string.Empty;
        batch.run = null;
        batch.Refresh();
        last = jobs.Any(job => job.live.cancel == "stopped") ? null : group;
        peek?.on.Clear();
        shelf.entries = store.ReadLocalList(shelf.folder);
        shelf.on.IntersectWith(shelf.entries.Select(one => one.name));

        // 這一批的結果；沒全部成功時，每一台沒成功的事實記進日誌
        var after = store.QueryItem(new Ask { picked = [.. picked], ids = [], last = group }).Single(row => row.type == "summary");

        return after.batch_ok == true
            ? new Answer { kind = "success", message = $"{after.batch_text}" }
            : new Answer { kind = "error", message = $"{after.batch_text}", reason = $"{after.batch_log}" };
    }

    /// <summary>取消：給了編號只停那一台、其他照傳（記成 cancelled）；給 0 全部停下（記成 stopped）；每一台照它停在哪裡寫下結束（傳了多少、等了多久由 vw_vncscp 寫）</summary>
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
            .Single();
    }

    #endregion

    #region 終端機

    /// <summary>終端機按了 Enter：那一行接在畫面上，交給點選的那一台執行，輸出接在下面、提示字元回來；開始寫一列 start，結束寫一列 term</summary>
    /// <remarks>UltraVNC 沒有執行的訊息，做法是：連上、登入、打開檔案傳輸；在機台上有 ProgramData 的那一個磁碟底下建一個這一行專用的資料夾；
    /// 把工具自帶的 run.cmd、那一行指令（command.txt，照原樣）、從哪一個資料夾開始（cwd.txt）上傳進去；請機台的桌面執行 run.cmd（<see cref="Rfb.Run"/>，機台螢幕上會跳出命令列視窗）；
    /// run.cmd 做的事：記下機台原本的字碼頁、換成 UTF-8 讀那兩個檔、說開始了、換回原本的字碼頁並寫進 codepage.txt、回到 cwd.txt 的資料夾、
    /// 把那一行交給另一個命令提示字元照打字的方式執行（輸出與錯誤訊息寫進 output.txt，提示字元換成認得出來的一行）、說做完了。
    /// 做完把 output.txt、codepage.txt 下載回來，照機台的字碼頁讀成字：最前面是 Windows 自己印的那兩行（第一次才印）、提示字元那一行底下是輸出、最後那一行提示字元是指令結束時所在的資料夾；再把機台上那個資料夾刪掉。
    /// 那一行輸入的東西接不到鍵盤（pause、set /p 這類直接往下走）。使用者按 Ctrl＋C 是對機台按 Ctrl＋C 中斷那一行、照樣收結果（<see cref="Break"/>）。
    /// 連不上、機台不開放檔案傳輸（鎖定中或沒有登入桌面）、桌面沒有反應，都照 vw_vncscp 寫好的那一句印在畫面上，提示字元照樣回來。</remarks>
    /// <param name="id">哪一台</param>
    /// <param name="line">使用者打的那一行，照原樣</param>
    /// <param name="changed">那一行接上去時、機台說開始了時叫一次，畫面重讀主畫面</param>
    public async Task<Answer> Command(int id, string line, Action changed)
    {
        // 那一台現在的樣子、它的終端機
        var held = store.QueryItem(new Ask { picked = [.. picked], ids = [id] }).Where(row => row.type == "machine").ToList();
        var term = held.Select(Open).FirstOrDefault();

        // 下不了的原因
        var faults = new[]
            {
                (Fault: term is null, Text: "找不到這一台，可能已經移除了"),
                (Fault: term?.waiting == true, Text: "上一行還沒做完"),
                (Fault: running.ContainsKey(id), Text: "這一台正在傳送，完成或取消後才能下指令"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        if (faults.Count > 0)
        {
            return new Answer { kind = "error", message = faults[0], reason = faults[0] };
        }

        // 那一行接在畫面上；只按了 Enter（空的一行）就只多一行提示字元
        var machine = held[0];
        var now = term!;
        var from = now.cwd;
        now.Add([$"{from}>{line}"]);

        if (line.Trim().Length == 0)
        {
            now.Refresh();
            changed();
            return new Answer { kind = "info" };
        }

        // 記下開始這一行（同一行只能開始一次），提示字元先收起來
        var group = Guid.NewGuid();
        var started = DateTime.UtcNow;
        int? connected = null;
        var (outcome, step, detail, reply) = ("ok", (string?)null, (string?)null, (string?)null);
        var place = string.Empty;
        var folder = store.InsertCommandFolder(line, from);
        var result = new CommandOutput();

        store.InsertVncscpList([new vncscp { type = "start", batch = group, machine_id = id, command = line }]);
        now.cut = new CancellationTokenSource();
        now.stop = new CancellationTokenSource();
        now.waiting = true;
        now.Refresh();
        changed();

        try
        {
            using var session = new Rfb.Session();
            var secret = secrets.Secret($"machine:{id}");
            await Task.Run(() => Rfb.Login(session, $"{machine.ip}", machine.port ?? 0, secret, () => { }, now.cut.Token));
            connected = session.ConnectedMs;
            await Task.Run(() => Rfb.Open(session, now.cut.Token));

            // 找機台上放這一行的地方：有 ProgramData 的那一個磁碟（讀不到的磁碟跳過）
            foreach (var drive in await Task.Run(() => Rfb.List(session, string.Empty, now.cut.Token)))
            {
                List<Rfb.Entry> inside;

                try
                {
                    inside = await Task.Run(() => Rfb.List(session, drive.Name, now.cut.Token));
                }
                catch (Rfb.Fault fault) when (fault.Outcome == "list")
                {
                    continue;
                }

                if (inside.FirstOrDefault(one => one.Folder && one.Name.Equals(Place, StringComparison.OrdinalIgnoreCase)) is not { } data) continue;

                place = $"{drive.Name}{data.Name}\\{Spot}\\{group:N}\\";
                break;
            }

            if (place.Length == 0) throw new Rfb.Fault("no-place");

            // 上傳那三個檔（資料夾一層一層建）；有一個建不出就不執行
            var parent = place[..place.TrimEnd('\\').LastIndexOf('\\')];
            await Task.Run(() => Rfb.Send(session,
                [(Path.Combine(folder, VncscpStore.WrapperFile), VncscpStore.WrapperFile), (Path.Combine(folder, VncscpStore.CommandFile), VncscpStore.CommandFile), (Path.Combine(folder, VncscpStore.CwdFile), VncscpStore.CwdFile)],
                place, [parent, place.TrimEnd('\\')], _ => { }, _ => { }, now.cut.Token));

            // 請機台的桌面執行 run.cmd（鍵盤輸入接到空的，Ctrl＋C 之後不會停在問要不要終止）；等它說開始了、做完了
            await Task.Run(() => Rfb.Run(session, string.Format(CultureInfo.InvariantCulture, Launch, place + VncscpStore.WrapperFile), place + Started, place + Finished, () => { }, now.stop.Token, now.cut.Token));

            // 輸出與機台的字碼頁下載回來
            await Task.Run(() => Rfb.Receive(session,
                [new Rfb.Want(place + VncscpStore.OutputFile, Path.Combine(folder, VncscpStore.OutputFile), VncscpStore.OutputFile, null), new Rfb.Want(place + VncscpStore.CodepageFile, Path.Combine(folder, VncscpStore.CodepageFile), VncscpStore.CodepageFile, null)],
                [], _ => { }, _ => { }, now.cut.Token));
            result = store.ReadCommandOutput(folder);

            // 機台上那個資料夾刪掉
            await Task.Run(() => Rfb.Remove(session, place.TrimEnd('\\'), now.cut.Token));
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
        }
        catch (Rfb.Fault fault)
        {
            (outcome, step, detail, reply) = (fault.Outcome, fault.Step, fault.Detail, fault.Reply);
        }
        catch (Exception error)
        {
            (outcome, step, detail, reply) = ("error", null, error.Message, error.Message);
        }

        // 本機的暫存資料夾刪掉；寫下這一行的結果
        store.DeleteCommandFolderList([folder]);
        var row = new vncscp
        {
            type = "term",
            machine_id = id,
            batch = group,
            command = line,
            remote_path = from,
            ip = machine.ip,
            port = machine.port,
            started_at = started,
            connected_ms = connected,
            outcome = outcome,
            step = step,
            detail = detail,
            reply = reply,
        };

        store.InsertVncscpList([row]);

        // 輸出照機台的字碼頁讀成字，照認得出來的那幾行提示字元切開：第一行以前是 Windows 自己印的，第一行底下那一行是指令本身（畫面上已經有了），最後一行是指令結束時所在的資料夾
        var text = result.bytes.Length == 0 ? string.Empty : (CodePagesEncodingProvider.Instance.GetEncoding(result.codepage) ?? Encoding.Latin1).GetString(result.bytes);
        var marks = Mark.Matches(text);
        var banner = marks.Count > 0 ? text[..marks[0].Index] : string.Empty;
        var body = marks.Count > 0 ? text[(marks[0].Index + marks[0].Length)..(marks.Count > 1 ? marks[^1].Index : text.Length)] : text;
        var echo = body.IndexOf('\n');
        var output = marks.Count > 0 && echo >= 0 ? body[(echo + 1)..] : marks.Count > 0 ? string.Empty : body;

        // 那一行自己又開了命令提示字元（例：cmd）時，它印的提示字元也是認得出來的那一行：換回平常看到的樣子
        output = Mark.Replace(output, one => $"{one.Groups[1].Value}>\n");

        // 沒成功的那一句（vw_vncscp 寫好的）印在畫面上；成功就印輸出。清除畫面的指令（輸出裡有換頁字元）就從那裡重新印
        var note = outcome == "ok" ? null : store.QueryItem(new Ask { ids = [], pick = row.id }).Where(one => one.type == "pick" && one.id == row.id).Select(one => one.note_text).FirstOrDefault();
        var wiped = output.LastIndexOf('\f');

        if (wiped >= 0) now.Clear();
        if (now.banner.Length == 0 && banner.Trim().Length > 0 && wiped < 0) now.Greet(banner);

        now.Add(note is not null ? [note, string.Empty] : [.. Lines(output[(wiped + 1)..]), string.Empty]);
        now.cwd = outcome == "ok" && marks.Count > 1 ? marks[^1].Groups[1].Value : now.cwd;
        now.waiting = false;
        now.cut.Dispose();
        now.stop.Dispose();
        now.Refresh();

        return outcome == "ok"
            ? new Answer { kind = "success" }
            : new Answer { kind = outcome == "cancelled" ? "info" : "error", message = $"{note}", reason = $"{note} · {string.Join(" · ", new[] { outcome, step, detail, reply }.Where(one => one is not null))}" };
    }

    /// <summary>終端機按了 Ctrl＋C：第一次是對機台按 Ctrl＋C 中斷正在跑的那一行（照樣等它收尾、收結果）；還沒連上、或已經按過一次還沒回來，就不等了（關掉連線，提示字元回來，機台上那一行可能還在跑）</summary>
    /// <param name="id">哪一台</param>
    public Answer Break(int id)
    {
        // 那一台的終端機正在等的那一行
        var waiting = terms.TryGetValue(id, out var term) && term.waiting ? term : null;

        // 中斷不了的原因
        var faults = new[]
            {
                (Fault: waiting is null, Text: "沒有正在跑的指令"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 第一次：請機台中斷；第二次：不等了
        if (waiting is { stop.IsCancellationRequested: true }) waiting.cut.Cancel();

        waiting?.stop.Cancel();

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success" })
            .Single();
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>加入一台：IP 與 Port 都要填、Port 是 1 到 65535、同一個 IP:Port 不能有兩台（vw_vncscp 檢查）；名稱沒填就是空值；密碼照資料庫給的編號鎖進保險箱（有填才記一列 secret）；加入後勾選它</summary>
    /// <remarks>錯的只回第一個，field 是要把游標放回去的那一格；加入了 field 是名稱那一格，好接著加下一台。</remarks>
    /// <param name="data">新增機台那一列打的字</param>
    public Answer Add(MachineInput data)
    {
        // 打的字交給 vw_vncscp 檢查：去掉前後空白、Port 的寫法、同一個 IP:Port
        var summary = store.QueryItem(new Ask { picked = [.. picked], ids = [], add = new AddAsk { name = data.name, ip = data.ip, port = data.port } }).Single(row => row.type == "summary");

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
        store.InsertVncscpList([.. written.Where(_ => $"{data.password}".Length > 0).Select(row => new vncscp { type = "secret", machine_id = row.id, outcome = "set" })]);

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one.Text, field = one.Field, draft = data })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"{summary.add_done}", field = "name", draft = new MachineInput() })
            .First();
    }

    /// <summary>機台那一列的一格改完（Enter 或離開那一格）：名稱、IP、Port、遠端路徑檢查過（vw_vncscp 照順序只寫第一條原因）、跟現在的不一樣才記（名稱、IP、Port 一列 edit，遠端路徑一列 path）；
    /// VNC 密碼鎖進保險箱並記一列 secret。位址或密碼換了，上次連線的結果不再算數（vw_vncscp 算）。那一台正在傳送就不改</summary>
    /// <param name="id">那一台的編號</param>
    /// <param name="field">哪一格：name、ip、port、secret、path</param>
    /// <param name="value">打的字</param>
    public Answer EditCell(int id, string field, string value)
    {
        // 那一台現在的樣子，與這一格能不能存、跟現在的一不一樣（vw_vncscp 寫好的）
        var rows = store.QueryItem(new Ask { picked = [.. picked], ids = [id], cell = new CellAsk { id = id, field = field, value = field == "secret" ? string.Empty : value } });
        var held = rows.Where(row => row.type == "machine").ToList();
        var summary = rows.Single(row => row.type == "summary");
        var free = held.Count > 0 && !running.ContainsKey(id);

        // 存不成的原因：寫法擋下，那一句是 vw_vncscp 寫好的
        var faults = new[]
            {
                (Fault: free && field != "secret" && summary.cell_fault is not null, Text: $"{summary.cell_note}"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 有改的才記：名稱、IP、Port 整列帶著現在的值，換掉改的那一格；遠端路徑清空了記空值；密碼先鎖進保險箱
        var changed = free && faults.Count == 0 && (field == "secret" || summary.cell_changed == true);
        List<vncscp> written = !changed ? []
            : field == "path" ? [new vncscp { type = "path", machine_id = id, remote_path = summary.cell_value }]
            : field == "secret" ? [new vncscp { type = "secret", machine_id = id, outcome = value.Length > 0 ? "set" : "cleared" }]
            : [new vncscp
            {
                type = "edit",
                machine_id = id,
                name = field == "name" ? summary.cell_value : held[0].name,
                ip = field == "ip" ? summary.cell_value : held[0].ip,
                port = field == "port" ? summary.cell_port : held[0].port,
            }];

        if (changed && field == "secret") secrets.Keep($"machine:{id}", value);

        store.InsertVncscpList(written);

        // 等著選蓋掉或略過的那一次下載不等了（存到哪個資料夾可能跟著名稱變）
        if (written.Count > 0) clash = [];

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one, cell_id = id, cell_field = field, cell_typed = value })
            .DefaultIfEmpty(new Answer { kind = written.Count > 0 ? "success" : "info", title = held.Select(row => $"{row.title}").FirstOrDefault() ?? string.Empty })
            .First();
    }

    /// <summary>要移除一台（右鍵的「移除」）：先問一次，工具列寫是哪一台；那一台正在傳送不能移除</summary>
    /// <param name="id">那一台的編號</param>
    public Answer AskRemove(int id)
    {
        // 那一台現在的樣子
        var held = store.QueryItem(new Ask { picked = [.. picked], ids = [id] }).Where(row => row.type == "machine").ToList();

        // 移不了的原因
        var faults = new[]
            {
                (Fault: running.ContainsKey(id), Text: "傳送完成或取消後才能移除"),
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

    /// <summary>移除一台：記一列 remove，不再列在機台表、不再勾，VNC 密碼從保險箱拿掉，它的終端機收掉；正在看的就是它，下面就不對著哪一台；紀錄留著</summary>
    /// <param name="id">那一台的編號</param>
    public Answer Remove(int id)
    {
        // 那一台現在的樣子
        var held = store.QueryItem(new Ask { picked = [.. picked], ids = [id] }).Where(row => row.type == "machine").ToList();

        // 移不了的原因
        var faults = new[]
            {
                (Fault: running.ContainsKey(id), Text: "傳送完成或取消後才能移除"),
                (Fault: terms.TryGetValue(id, out var busy) && busy.waiting, Text: "這一台的指令做完後才能移除"),
                (Fault: held.Count == 0, Text: "找不到這一台，可能已經移除了"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 記下移除，不再勾它，VNC 密碼從保險箱拿掉，終端機收掉
        var removed = held.Where(_ => faults.Count == 0).ToList();

        store.InsertVncscpList([.. removed.Select(_ => new vncscp { type = "remove", machine_id = id })]);
        removed.ForEach(_ =>
        {
            picked.Remove(id);
            secrets.Forget($"machine:{id}");
            terms.Remove(id);
            clash = [];
        });

        // 正在看的就是它：下面不對著哪一台
        if (removed.Count > 0 && view == id)
        {
            peek?.cut.Cancel();
            peek = null;
            view = 0;
        }

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success", message = string.Join(string.Empty, removed.Select(row => row.title)) })
            .First();
    }

    /// <summary>新增機台那一列打字：打的是填錯的那一格，那一格的錯就拿掉；剛加入的那一句換回說明</summary>
    /// <param name="shown">那一列底下現在的結果；沒有是 null</param>
    /// <param name="field">打字的那一格：name、ip、port、password</param>
    public Answer? Typed(Answer? shown, string field) =>
        shown is not null && ((shown.field == field && shown.kind == "error") || shown.kind == "success") ? null : shown;

    #endregion

    #region 共用的小工具

    /// <summary>一台機台的終端機：開過的就是那一個（內容還在）；還沒開過的新開一個，從它的遠端路徑開始（沒填或寫法不對就從 C:\）</summary>
    /// <param name="machine">vw_vncscp 的 machine 列</param>
    private Term Open(vw_vncscp machine)
    {
        var id = machine.id ?? 0;

        if (!terms.TryGetValue(id, out var term))
        {
            var start = $"{machine.start_dir}".TrimEnd('\\');
            term = new Term { machine = id, cwd = start.Length == 0 ? Root : start.Length == 2 ? start + "\\" : start };
            terms[id] = term;
        }

        term.label = $"{machine.title}的指令";

        return term;
    }

    /// <summary>一段輸出切成一行一行：換行不管是哪一種都認，最後多出來的空行拿掉</summary>
    /// <param name="text">輸出</param>
    private static List<string> Lines(string text) =>
        [.. text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n').SkipWhile((one, at) => at == 0 && one.Length == 0)];

    #endregion

    #region 對照

    /// <summary>日期框收得下的寫法：- 或 /，月與日一位數也可以（跟日誌同一種寫法）</summary>
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d", "yyyy-M/d", "yyyy/M-d"];

    /// <summary>VNCSCP 這一張紀錄表的名稱：封存檔裡照它找</summary>
    private const string Records = "vncscp";

    /// <summary>終端機在機台上放檔的地方：有這個資料夾的那一個磁碟（每一台 Windows 的系統磁碟都有，一般使用者可以在裡面建資料夾），底下 VNCSCP\{這一行的編號}\</summary>
    private const string Place = "ProgramData";
    private const string Spot = "VNCSCP";

    /// <summary>還沒填遠端路徑的機台，終端機從哪裡開始</summary>
    private const string Root = "C:\\";

    /// <summary>貼進機台「執行」視窗的那一行：用命令提示字元執行 run.cmd，鍵盤輸入接到空的（{0} 是 run.cmd 在機台上的完整路徑，只有英數）</summary>
    private const string Launch = "cmd /c {0} <nul";

    /// <summary>run.cmd 放進機台剪貼簿的那兩句：它所在的資料夾後面接這兩個字</summary>
    private const string Started = " started";
    private const string Finished = " done";

    /// <summary>run.cmd 把提示字元換成的那一行：#vncscp-cwd#所在的資料夾#</summary>
    private static readonly Regex Mark = new(@"^#vncscp-cwd#(.*)#\r?$\n?", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>終端機畫面上最多留幾行（跟 Windows 命令提示字元預設的緩衝區一樣）</summary>
    private const int Kept = 9001;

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

        /// <summary>點選的那一台；0 是還沒點</summary>
        public int view { get; set; }

        /// <summary>紀錄的搜尋字；空的是全部</summary>
        [StringLength(200)]
        public string word { get; set; } = string.Empty;

        /// <summary>紀錄從哪一天起（含，yyyy-MM-dd）；null 不限</summary>
        public string? from { get; set; }

        /// <summary>到哪一天（含，yyyy-MM-dd）；null 不限</summary>
        public string? to { get; set; }

        /// <summary>右邊選過的那一筆（send／fetch／link／term 的流水號）；0 是沒選</summary>
        public int pick { get; set; }

        /// <summary>正在改的那一格（擋下了的、要存的）；沒有是 null</summary>
        public CellAsk? cell { get; set; }

        /// <summary>本機的資料夾（<see cref="Shelf.Json"/>）；用不到時是 null</summary>
        public LocalAsk? local { get; set; }

        /// <summary>機台上的資料夾（<see cref="Peek.Json"/>）；沒在看是 null</summary>
        public BrowseAsk? browse { get; set; }

        /// <summary>下載時本機已有同名的每一個檔</summary>
        public List<string> clash { get; set; } = [];

        /// <summary>正在做的事：空的、up、down</summary>
        public string mode { get; set; } = string.Empty;

        /// <summary>正在傳的每一台</summary>
        public List<int> running { get; set; } = [];

        /// <summary>正在跑的那一批；沒在跑是 null</summary>
        public Guid? run { get; set; }

        /// <summary>這一次開著時最後傳完的那一批；沒有是 null</summary>
        public Guid? last { get; set; }

        /// <summary>下面看哪一個分頁：files、term、log</summary>
        public string lower { get; set; } = "files";

        /// <summary>新增機台那一列開著</summary>
        public bool open { get; set; }

        /// <summary>正在問要不要移除哪一台；0 是沒有在問</summary>
        public int removing { get; set; }

        /// <summary>新增機台那一列打的字（要檢查時才給）</summary>
        public AddAsk? add { get; set; }
    }

    /// <summary>交給 vw_vncscp 檢查的那一格</summary>
    public class CellAsk
    {
        /// <summary>哪一台</summary>
        public int id { get; set; }

        /// <summary>哪一格：name、ip、port、path</summary>
        public string field { get; set; } = string.Empty;

        /// <summary>打的字；長度照資料表欄位的定義（遠端路徑最長）</summary>
        [StringLength(32767)]
        public string value { get; set; } = string.Empty;
    }

    /// <summary>交給 vw_vncscp 檢查的新增機台那一列打的字</summary>
    public class AddAsk
    {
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

    /// <summary>交給 vw_vncscp 的本機的資料夾</summary>
    public class LocalAsk
    {
        /// <summary>哪一個資料夾，以 \ 結尾；還沒選是空字串</summary>
        public string folder { get; set; } = string.Empty;

        /// <summary>那個資料夾不在了</summary>
        public bool gone { get; set; }

        /// <summary>最上面那一層讀到的每一項</summary>
        public List<EntryAsk> entries { get; set; } = [];

        /// <summary>勾了的每一項的名稱</summary>
        public List<string> on { get; set; } = [];
    }

    /// <summary>交給 vw_vncscp 的機台上的資料夾</summary>
    public class BrowseAsk
    {
        /// <summary>哪一台</summary>
        public int machine { get; set; }

        /// <summary>哪一個資料夾（以 \ 結尾）；空字串是磁碟清單</summary>
        public string dir { get; set; } = string.Empty;

        /// <summary>讀到哪一步：connect、list、ready、fail、busy</summary>
        public string phase { get; set; } = string.Empty;

        /// <summary>沒成功時怎麼結束的</summary>
        public string? outcome { get; set; }

        /// <summary>沒成功時停在哪一步</summary>
        public string? step { get; set; }

        /// <summary>沒成功時的原文或對象</summary>
        public string? detail { get; set; }

        /// <summary>沒成功時收到的回覆原文</summary>
        public string? reply { get; set; }

        /// <summary>建不出的那個資料夾名稱</summary>
        public string made { get; set; } = string.Empty;

        /// <summary>新增資料夾那一格打的字</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>按過建立</summary>
        public bool tried { get; set; }

        /// <summary>從 UltraVNC 讀到的每一項</summary>
        public List<EntryAsk> entries { get; set; } = [];

        /// <summary>勾了的每一項的名稱</summary>
        public List<string> on { get; set; } = [];
    }

    /// <summary>資料夾裡讀到的一項（本機的、機台上的都是這個樣子）</summary>
    public class EntryAsk
    {
        /// <summary>名稱；磁碟是「C:\」</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>是資料夾（磁碟也算）</summary>
        public bool dir { get; set; }

        /// <summary>是磁碟</summary>
        public bool drive { get; set; }

        /// <summary>檔案大小；資料夾、磁碟是 null</summary>
        public long? size { get; set; }

        /// <summary>修改時間（UTC，ISO 8601）；磁碟是 null</summary>
        public string? mtime { get; set; }
    }

    /// <summary>本機的資料夾：不在資料庫裡，跟著讀到的走（哪一個資料夾記在資料庫的 scan 列）</summary>
    public class Shelf
    {
        /// <summary>哪一個資料夾，以 \ 結尾；還沒選是空字串</summary>
        public string folder { get; set; } = string.Empty;

        /// <summary>那個資料夾不在了</summary>
        public bool gone { get; set; }

        /// <summary>最上面那一層讀到的每一項</summary>
        public List<EntryAsk> entries { get; set; } = [];

        /// <summary>勾了的每一項的名稱</summary>
        public HashSet<string> on { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>交給 vw_vncscp 的樣子（ask.local）</summary>
        public LocalAsk Json() => new() { folder = folder, gone = gone, entries = entries, on = [.. on] };
    }

    /// <summary>機台上的資料夾正在看的那一個：不在資料庫裡，跟著 UltraVNC 讀到的走</summary>
    public class Peek
    {
        /// <summary>哪一台</summary>
        public int machine { get; set; }

        /// <summary>哪一個資料夾（以 \ 結尾）；空字串是磁碟清單</summary>
        public string dir { get; set; } = string.Empty;

        /// <summary>讀到哪一步：connect 連線中、list 讀取中、ready 讀到了、fail 沒成功、busy 那一台正在傳送</summary>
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

        /// <summary>勾了的每一項的名稱</summary>
        public HashSet<string> on { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>這一次連線的取消（又點了別台、移除了這一台）</summary>
        public CancellationTokenSource cut { get; } = new();

        /// <summary>交給 vw_vncscp 的樣子（ask.browse）：正在看的那一個、讀到哪一步、沒成功的事實、從 UltraVNC 讀到的每一項、勾了的，與新增資料夾那一格</summary>
        /// <param name="name">新增資料夾那一格打的字</param>
        /// <param name="tried">按過建立</param>
        public BrowseAsk Json(string name, bool tried) => new()
        {
            machine = machine,
            dir = dir,
            phase = phase,
            outcome = outcome,
            step = step,
            detail = detail,
            reply = reply,
            made = made,
            name = name,
            tried = tried,
            entries = [.. entries.Select(one => new EntryAsk { name = one.Name, dir = one.Folder, drive = one.Drive, size = one.Size, mtime = one.Written?.ToString("o", CultureInfo.InvariantCulture) })],
            on = [.. on],
        };
    }

    /// <summary>一台機台的終端機：畫面上的每一行、現在在哪一個資料夾、正在等的那一行；不在資料庫裡（每一行指令另外記成 term 列）</summary>
    public class Term : Notify
    {
        private readonly List<string> lines = [];

        /// <summary>哪一台</summary>
        public int machine { get; set; }

        /// <summary>現在在機台上的哪一個資料夾（提示字元寫它）</summary>
        public string cwd { get; set; } = string.Empty;

        /// <summary>輸入框給輔助工具念的名稱：這一台的指令</summary>
        public string label { get; set; } = string.Empty;

        /// <summary>Windows 自己印的那兩行（第一行指令回來才知道）；還不知道是空字串</summary>
        public string banner { get; private set; } = string.Empty;

        /// <summary>正在等機台做完那一行：提示字元先收起來</summary>
        public bool waiting { get; set; }

        /// <summary>中斷正在跑的那一行（對機台按 Ctrl＋C）</summary>
        public CancellationTokenSource stop { get; set; } = new();

        /// <summary>不等了（關掉連線）</summary>
        public CancellationTokenSource cut { get; set; } = new();

        /// <summary>畫面上的字：每一行接起來</summary>
        public string text => string.Join(Environment.NewLine, lines);

        /// <summary>提示字元：所在的資料夾後面一個 ></summary>
        public string prompt => cwd + ">";

        /// <summary>提示字元看得到：沒有在等</summary>
        public bool ready => !waiting;

        /// <summary>接上幾行；超過留得下的行數，最舊的拿掉</summary>
        /// <param name="more">要接上的每一行</param>
        public void Add(IReadOnlyList<string> more)
        {
            lines.AddRange(more);
            lines.RemoveRange(0, Math.Max(0, lines.Count - Kept));
        }

        /// <summary>清掉畫面上的字</summary>
        public void Clear() => lines.Clear();

        /// <summary>Windows 自己印的那兩行放到最上面，後面空一行</summary>
        /// <param name="said">那兩行</param>
        public void Greet(string said)
        {
            banner = said.Trim();
            lines.InsertRange(0, [.. Lines(banner), string.Empty]);
        }
    }

    /// <summary>下載時的一台：連線、要下載的每一個檔、要先建的本機資料夾、怎麼結束</summary>
    public class Fetch
    {
        /// <summary>vw_vncscp 的 machine 列</summary>
        public vw_vncscp machine { get; set; } = null!;

        /// <summary>正在跑的那一件</summary>
        public Live live { get; set; } = null!;

        /// <summary>這一台的連線：列完接著下載，做完就關</summary>
        public Rfb.Session session { get; } = new();

        /// <summary>存到本機的哪一個資料夾，以 \ 結尾</summary>
        public string into { get; set; } = string.Empty;

        /// <summary>那個資料夾在本機的資料夾底下叫什麼（機台名稱\）；只下載一台是空字串</summary>
        public string sub { get; set; } = string.Empty;

        /// <summary>要下載的每一個檔</summary>
        public List<FetchFile> files { get; } = [];

        /// <summary>要先在本機建的每一個資料夾</summary>
        public List<string> folders { get; } = [];

        /// <summary>怎麼結束的</summary>
        public string outcome { get; set; } = "ok";

        /// <summary>停在哪一步</summary>
        public string? step { get; set; }

        /// <summary>原文或對象</summary>
        public string? detail { get; set; }

        /// <summary>收到的回覆原文</summary>
        public string? reply { get; set; }
    }

    /// <summary>下載時要傳的一個檔</summary>
    public class FetchFile
    {
        /// <summary>從勾的那一項起的相對路徑</summary>
        public string relative { get; set; } = string.Empty;

        /// <summary>大小</summary>
        public long bytes { get; set; }

        /// <summary>機台上的修改時間（UTC）</summary>
        public DateTime? written { get; set; }

        /// <summary>這一台沒有勾的這一項</summary>
        public bool missing { get; set; }

        /// <summary>本機已經有同名的檔</summary>
        public bool clash { get; set; }

        /// <summary>使用者選了略過，這個檔不下載</summary>
        public bool skip { get; set; }
    }

    /// <summary>終端機一行指令下載回來的輸出</summary>
    public class CommandOutput
    {
        /// <summary>output.txt 的位元組（機台自己的字碼頁）</summary>
        public byte[] bytes { get; set; } = [];

        /// <summary>機台的字碼頁（codepage.txt 寫的）；讀不到是 0</summary>
        public int codepage { get; set; }
    }

    /// <summary>紀錄右邊選到的那一筆：結果整句、時間、機台、動作、內容、耗時、收到的回覆、可能的原因、每個檔</summary>
    public class PickView
    {
        /// <summary>send／fetch／link／term 那一列的流水號；沒有是 0</summary>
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

    /// <summary>選到的那一次上傳或下載的一個檔</summary>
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

        /// <summary>結果：成功、建不出、機台上沒有、傳到一半 · N%、沒傳、略過，本機已有同名的檔</summary>
        public string state_text { get; set; } = string.Empty;

        /// <summary>照結果排用的值：有問題的在前</summary>
        public long state_sort { get; set; }

        /// <summary>結果的字色</summary>
        public string? state_ink { get; set; }
    }

    /// <summary>右邊機台上的資料夾那一塊</summary>
    public class BrowseView
    {
        /// <summary>點了一台了</summary>
        public bool on { get; set; }

        /// <summary>看的是哪一台</summary>
        public int machine_id { get; set; }

        /// <summary>那一台怎麼認；還沒點是「機台」</summary>
        public string title { get; set; } = "機台";

        /// <summary>正在看的資料夾；空字串是磁碟清單</summary>
        public string here { get; set; } = string.Empty;

        /// <summary>位置的每一段</summary>
        public List<CrumbRow> crumbs { get; set; } = [];

        /// <summary>位置後面那一句：正在看的資料夾不能當遠端路徑的原因</summary>
        public string note { get; set; } = string.Empty;

        /// <summary>有那一句</summary>
        public bool note_on { get; set; }

        /// <summary>連不上、列不出、建不出：紅色那一塊</summary>
        public bool fault_on { get; set; }

        /// <summary>那一塊第一行</summary>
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

        /// <summary>右鍵有「新增資料夾」</summary>
        public bool can_new { get; set; }

        /// <summary>清單的勾選框綁哪一個屬性：讀到了資料夾是 picked；磁碟清單、還沒讀到是空字串（沒有勾選框）</summary>
        public string check_path { get; set; } = string.Empty;

        /// <summary>終端機標題列的字</summary>
        public string term_title { get; set; } = string.Empty;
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

    /// <summary>資料夾裡的一項（本機的清單、機台上的清單都用它）</summary>
    public class EntryRow : Notify
    {
        private bool tick;

        /// <summary>第幾項</summary>
        public int id { get; set; }

        /// <summary>名稱</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>名稱那一格滑過看到的字（vw_vncscp 寫好的）：磁碟、資料夾是打開＋名稱，檔案是名稱</summary>
        public string entry_tip { get; set; } = string.Empty;

        /// <summary>大小；資料夾寫「資料夾」、磁碟寫「磁碟」</summary>
        public string size_text { get; set; } = string.Empty;

        /// <summary>照大小排用的值</summary>
        public long? size_sort { get; set; }

        /// <summary>大小的字色（平台的顏色名稱）；空值照列的字色</summary>
        public string? size_ink { get; set; }

        /// <summary>修改時間</summary>
        public string? mtime_text { get; set; }

        /// <summary>照修改時間排用的值</summary>
        public DateTime? mtime_sort { get; set; }

        /// <summary>照名稱排用的值：資料夾在前</summary>
        public long name_sort { get; set; }

        /// <summary>勾了沒；表格的勾選框寫回這裡</summary>
        public bool picked { get => tick; set { tick = value; Refresh(); } }

        /// <summary>按名稱進到哪裡；檔案、本機的項目是 null（名稱不是連結）</summary>
        public string? go { get; set; }
    }

    /// <summary>主畫面（這一頁綁的那一份）：機台、本機與機台上的資料夾、終端機、紀錄，跟著正在跑的那一件走的值，與畫面上打的；固定的字在 Board.xaml 照這裡的值換</summary>
    public class Board
    {
        /// <summary>下面那一塊看哪一個分頁：files 檔案、term 終端機、log 紀錄</summary>
        public string lower { get; set; } = "files";

        /// <summary>看檔案</summary>
        public bool lower_files { get; set; } = true;

        /// <summary>看終端機</summary>
        public bool lower_term { get; set; }

        /// <summary>看紀錄</summary>
        public bool lower_log { get; set; }

        /// <summary>分頁列右邊那一行（vw_vncscp 寫好的；傳送中換成 batch.text）</summary>
        public string tab_note { get; set; } = string.Empty;

        /// <summary>那一行的字色</summary>
        public string tab_ink { get; set; } = string.Empty;

        /// <summary>紀錄在右邊看哪一筆（畫面上點的）；0 是沒點，看最新的那一筆失敗</summary>
        public int pick_id { get; set; }

        /// <summary>剛按過複製</summary>
        public bool copied { get; set; }

        /// <summary>右邊選到的那一筆</summary>
        public PickView pick { get; set; } = new();

        /// <summary>清單上選到的那一列：右邊那一筆（表格照 id 對回清單上的那一列）</summary>
        public LogRow? pick_row { get; set; }

        /// <summary>機台那一列擋下的是哪一台；0 是沒有</summary>
        public int cell_id { get; set; }

        /// <summary>擋下的是哪一格：name、ip、port、path</summary>
        public string cell_field { get; set; } = string.Empty;

        /// <summary>擋下時打的字（格子留著它）</summary>
        public string cell_typed { get; set; } = string.Empty;

        /// <summary>表格正上方那一句：擋下的原因（vw_vncscp 寫好的）；沒擋下時那一句寫在 XAML</summary>
        public string cell_note { get; set; } = string.Empty;

        /// <summary>有擋下：那一句紅字</summary>
        public bool cell_bad { get; set; }

        /// <summary>機台上的資料夾</summary>
        public BrowseView browse { get; set; } = new();

        /// <summary>新增資料夾那一列開著</summary>
        public bool browse_adding { get; set; }

        /// <summary>新增資料夾那一格打的字</summary>
        [StringLength(255)]
        public string browse_name { get; set; } = string.Empty;

        /// <summary>按過建立（名稱不能建時紅字）</summary>
        public bool browse_tried { get; set; }

        /// <summary>點選的那一台的終端機；還沒點是 null</summary>
        public Term? term { get; set; }

        /// <summary>點了一台：終端機有提示字元</summary>
        public bool term_on { get; set; }

        /// <summary>機台的搜尋字；搜尋框綁著它</summary>
        [StringLength(200)]
        public string query { get; set; } = string.Empty;

        /// <summary>紀錄的搜尋字；表格的工具列交出來</summary>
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

        /// <summary>新增機台那一列開著</summary>
        public bool add_open { get; set; }

        /// <summary>問要不要移除的是哪一台；0 是沒有在問</summary>
        public int remove_id { get; set; }

        /// <summary>正在問要不要移除：工具列寫那一句、多「移除」「取消」</summary>
        public bool remove_on { get; set; }

        /// <summary>那一句：移除 X？這台的 VNC 密碼一起刪掉，紀錄留著</summary>
        public string remove_text { get; set; } = string.Empty;

        /// <summary>搜得到的每一台，照登錄的先後</summary>
        public List<MachineRow> machines { get; set; } = [];

        /// <summary>點選的那一台那一列（表格照 id 標出來）；還沒點、被搜尋藏起來是 null</summary>
        public MachineRow? view_row { get; set; }

        /// <summary>現在有幾台（不管搜尋）</summary>
        public int machine_count { get; set; }

        /// <summary>有機台：顯示搜尋與機台表</summary>
        public bool has_machines { get; set; }

        /// <summary>還沒有機台</summary>
        public bool no_machines { get; set; }

        /// <summary>上次傳的那一批現在還有幾台；沒傳過是 0</summary>
        public int last_count { get; set; }

        /// <summary>上次傳的那幾台，以頓號隔開</summary>
        public string last_title { get; set; } = string.Empty;

        /// <summary>有上次傳的：顯示改勾上次的</summary>
        public bool has_last { get; set; }

        /// <summary>勾了、但被搜尋藏起來的有幾台</summary>
        public int hidden_count { get; set; }

        /// <summary>有勾了但被搜尋藏起來的：工具列寫「搜尋外還勾了 N 台」</summary>
        public bool hidden_on { get; set; }

        /// <summary>有一台正在傳或上一次連不上：機台表多一欄「動作」（取消、再試一次）</summary>
        public bool act_on { get; set; }

        /// <summary>新增機台那一列收著、有機台：顯示「新增機台」那一條</summary>
        public bool add_closed { get; set; }

        /// <summary>還沒有機台、新增機台那一列收著：顯示第一次使用的說明</summary>
        public bool first_use { get; set; }

        /// <summary>本機那一行寫的資料夾；還沒選是破折號</summary>
        public string folder_text { get; set; } = "—";

        /// <summary>選了本機的資料夾（路徑用等寬字）</summary>
        public bool folder_on { get; set; }

        /// <summary>本機的清單沒有列時那一行</summary>
        public string local_none { get; set; } = string.Empty;

        /// <summary>本機的資料夾最上面那一層的每一項</summary>
        public List<EntryRow> local { get; set; } = [];

        /// <summary>下載時本機已有同名的檔，等著選蓋掉或略過</summary>
        public bool clash_on { get; set; }

        /// <summary>那一塊第一行：本機已有同名的 N 個檔，沒有蓋掉</summary>
        public string clash_title { get; set; } = string.Empty;

        /// <summary>同名的每一個檔</summary>
        public List<string> clashes { get; set; } = [];

        /// <summary>上傳按得下去</summary>
        public bool can_up { get; set; }

        /// <summary>下載按得下去</summary>
        public bool can_down { get; set; }

        /// <summary>那兩顆鈕下面那一行</summary>
        public string mid_note { get; set; } = string.Empty;

        /// <summary>符合搜尋與日期的紀錄，新的在前</summary>
        public List<LogRow> log { get; set; } = [];

        /// <summary>日期範圍涵蓋到的封存（vw_archive 寫好的）：表格照它在工具列底下寫讀不到的月份、資料夾讀不到時最上面畫一條、選日期裡讀不到的月份不能點</summary>
        public ArchiveRead? archive { get; set; }

        /// <summary>紀錄沒有列時那一行：還沒有紀錄，或沒有符合的紀錄</summary>
        public string none_text { get; set; } = string.Empty;

        /// <summary>這一批：正在做什麼與傳的時候的總進度</summary>
        public Batch batch { get; set; } = new();

        /// <summary>正在傳：勾、改勾上次的、瀏覽、走資料夾都按不下去</summary>
        public bool locked { get; set; }

        /// <summary>沒在傳</summary>
        public bool free { get; set; }

        /// <summary>沒在傳、也沒有等著選蓋掉或略過：本機與機台上的清單可以勾</summary>
        public bool pane_free { get; set; }

        /// <summary>正在上傳：上傳那一顆留在原處轉圈</summary>
        public bool uploading { get; set; }

        /// <summary>正在下載：下載那一顆留在原處轉圈</summary>
        public bool downloading { get; set; }
    }

    /// <summary>機台表的一列：vw_vncscp 的 machine 列，加上正在跑的那一件</summary>
    public class MachineRow : Notify
    {
        private Live? job;

        private bool tick;

        /// <summary>機台的編號</summary>
        public int id { get; set; }

        /// <summary>認這一台的字：名稱，沒填寫 IP:Port</summary>
        public string title { get; set; } = string.Empty;

        /// <summary>名稱那一格的字；表格裡打字就寫回這裡；長度照資料表欄位的定義</summary>
        [StringLength(50)]
        public string name_text { get; set; } = string.Empty;

        /// <summary>IP 那一格的字（擋下了是打的那一個）；長度照資料表欄位的定義</summary>
        [StringLength(45)]
        public string ip_text { get; set; } = string.Empty;

        /// <summary>Port 那一格的字（擋下了是打的那一個）</summary>
        [StringLength(5)]
        public string port_text { get; set; } = string.Empty;

        /// <summary>遠端路徑那一格的字（擋下了是打的那一個）；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string path_text { get; set; } = string.Empty;

        /// <summary>IP 擋下了：格子留著打的字、框線轉紅</summary>
        public bool ip_bad { get; set; }

        /// <summary>Port 擋下了</summary>
        public bool port_bad { get; set; }

        /// <summary>遠端路徑擋下了</summary>
        public bool path_bad { get; set; }

        /// <summary>遠端路徑那一格滑過看到的字</summary>
        public string path_title { get; set; } = string.Empty;

        /// <summary>設了 VNC 密碼：格子裡寫圓點（內容不在這裡）</summary>
        public bool secret_on { get; set; }

        /// <summary>VNC 密碼那一格滑過看到的字</summary>
        public string secret_title { get; set; } = string.Empty;

        /// <summary>平常的狀態（vw_vncscp 寫好的）</summary>
        public string state_text { get; set; } = string.Empty;

        /// <summary>平常的狀態滑過看到的字</summary>
        public string state_title { get; set; } = string.Empty;

        /// <summary>平常的狀態的字色（平台的顏色名稱）；空值照列的字色</summary>
        public string? state_ink { get; set; }

        /// <summary>照狀態排用的值</summary>
        public long? state_sort { get; set; }

        /// <summary>上一次連不上</summary>
        public bool retry_on { get; set; }

        /// <summary>「再試一次」滑過看到的字</summary>
        public string retry_title { get; set; } = string.Empty;

        /// <summary>「取消」滑過看到的字</summary>
        public string stop_title { get; set; } = string.Empty;

        /// <summary>正在連過去看它的資料夾：狀態寫連線中</summary>
        public bool linking { get; set; }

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

        /// <summary>狀態那一格：正在跑寫進度，正在連寫連線中，平常寫 vw_vncscp 的狀態</summary>
        public string state => live?.text ?? (linking ? "連線中" : state_text);

        /// <summary>狀態那一格滑過看到的字</summary>
        public string state_tip => live?.text ?? (linking ? "連線中" : state_title);

        /// <summary>狀態那一格的字色：正在跑、正在連照列的字色</summary>
        public string? ink => live is null && !linking ? state_ink : null;

        /// <summary>狀態那一格的進度條 0～100：傳送中而且傳了一點才有</summary>
        public double? bar => live?.bar;

        /// <summary>這一列的格子暫時不能改：這一台正在傳送</summary>
        public bool off => live is not null;

        /// <summary>這一台正在傳送：右鍵選單多「取消」、「移除」按不下去</summary>
        public bool running => live is not null;

        /// <summary>動作那一欄的連結字：正在傳是「取消」（只停這一台），上一次連不上是「再試一次」，其他沒有</summary>
        public string? act_text => live is not null ? "取消" : retry_on && !linking ? "再試一次" : null;

        /// <summary>動作那一欄滑過看到的字</summary>
        public string? act_tip => live is not null ? stop_title : retry_on && !linking ? retry_title : null;
    }

    /// <summary>紀錄的一列：vw_vncscp 的 event 列（右邊那一筆是 pick 列）</summary>
    public class LogRow
    {
        /// <summary>send／fetch／link／term 那一列的編號</summary>
        public int id { get; set; }

        /// <summary>結束的時刻</summary>
        public string at_text { get; set; } = string.Empty;

        /// <summary>照時間排用的值</summary>
        public DateTime? at_sort { get; set; }

        /// <summary>機台</summary>
        public string machine_title { get; set; } = string.Empty;

        /// <summary>上傳、下載、連線、終端機</summary>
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

    /// <summary>一台正在上傳或下載的那一件：不在資料庫裡，跟著 Rfb 的回報走；開始時寫一列 start，結束時寫成一列 send／fetch</summary>
    public class Live : Notify
    {
        /// <summary>up 或 down</summary>
        public string mode { get; set; } = string.Empty;

        /// <summary>connect（連線中）或 send（傳送中）</summary>
        public string phase { get; set; } = "connect";

        /// <summary>開始連線的時刻（UTC）</summary>
        public DateTime started { get; set; }

        /// <summary>從開始連線到登入成功花了幾毫秒；還沒登入成功是 null</summary>
        public int? connected_ms { get; set; }

        /// <summary>要傳的總位元組</summary>
        public long total { get; set; }

        /// <summary>已經傳了多少位元組</summary>
        public long sent { get; set; }

        /// <summary>按了取消時記成什麼：cancelled（只停這一台）、stopped（全部取消）</summary>
        public string cancel { get; set; } = "cancelled";

        /// <summary>這一台的取消：關掉它的連線</summary>
        public CancellationTokenSource cut { get; } = new();

        /// <summary>結束了沒：空的還在跑；ok 成功、fail 失敗、stop 取消（結束了的傳了多少由 vw_vncscp 算，不再從這裡加）</summary>
        public string end { get; set; } = string.Empty;

        /// <summary>傳了幾成 0～100</summary>
        public double pct => total == 0 ? 100 : sent * 100.0 / total;

        /// <summary>進度條：傳送中而且傳了一點才有</summary>
        public double? bar => phase == "send" && sent > 0 ? pct : null;

        /// <summary>狀態那一格的字：連線中（連不上時等 Windows 回報，不寫秒數），或傳了幾成、傳了多少</summary>
        public string text =>
            phase == "connect" ? "連線中"
            : string.Format(CultureInfo.InvariantCulture, "{0}% · {1:#,##0.0} / {2:#,##0.0} KB", Math.Floor(pct), sent / 1024.0, total / 1024.0);
    }

    /// <summary>這一批：正在做什麼、哪一批、傳的時候這一批一共傳了多少</summary>
    /// <remarks>完成幾台、失敗與取消的台數、結束了的那幾台傳了多少、一共要傳多少、幾點開始，由 vw_vncscp 照這一批的 start、send／fetch 列算好（主畫面每查一次就換上）；
    /// 這裡只把還在傳的那幾台這一刻傳到的位元組加上去，進度一動就重寫那一行，不必再查。</remarks>
    public class Batch : Notify
    {
        /// <summary>正在做的事：空的、up、down</summary>
        public string mode { get; set; } = string.Empty;

        /// <summary>正在跑的那一批；沒在跑是 null</summary>
        public Guid? run { get; set; }

        /// <summary>這一批的每一台：結束了也留著（還在跑的照 <see cref="Live.end"/> 認）</summary>
        public List<Live> lives { get; set; } = [];

        /// <summary>那一行的前半：完成 N/M 台 · 失敗 K 台 · 取消 J 台（vw_vncscp 的 run_text）</summary>
        public string head { get; set; } = string.Empty;

        /// <summary>結束了而且成功的那幾台一共傳了幾位元組（vw_vncscp 的 run_done）</summary>
        public long done { get; set; }

        /// <summary>一共要傳多少 KB（vw_vncscp 的 run_total_kb）</summary>
        public string total_kb { get; set; } = string.Empty;

        /// <summary>那一行的後半：HH:mm 上傳、HH:mm 下載（vw_vncscp 的 run_at）</summary>
        public string at { get; set; } = string.Empty;

        /// <summary>正在傳：分頁列右邊換成總進度</summary>
        public bool on => mode.Length > 0 && head.Length > 0;

        /// <summary>傳的時候那一行：完成幾台／幾台、失敗與取消的台數、一共傳了多少／要傳多少、幾點開始的（寫死的時刻，不跳秒；花多久等每一台做完寫在紀錄的耗時）</summary>
        public string text =>
            string.Format(CultureInfo.InvariantCulture, "{0} · {1:#,##0.0} / {2} KB · {3}", head, (done + lives.Where(one => one.end.Length == 0).Sum(one => one.sent)) / 1024.0, total_kb, at);
    }

    /// <summary>要上傳的一個檔或資料夾：VncscpStore 讀、這裡寫成 file 列</summary>
    public class LocalFile
    {
        /// <summary>本機完整路徑</summary>
        public string local_path { get; set; } = string.Empty;

        /// <summary>傳到遠端路徑底下的相對路徑：從勾的那一項起（第一層是它的名稱）</summary>
        public string relative { get; set; } = string.Empty;

        /// <summary>大小；資料夾是 null</summary>
        public long? bytes { get; set; }

        /// <summary>修改時間（UTC）</summary>
        public DateTime mtime { get; set; }
    }

    /// <summary>新增機台那一列打的字</summary>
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
        /// <summary>success、error、warning（要使用者再選一次）或 info（沒有改到什麼）</summary>
        public string kind { get; set; } = string.Empty;

        /// <summary>結果的那一句；新增機台那一列底下寫它（加入了綠字、填錯紅字）</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>新增機台：游標要放回去的那一格（name、ip、port）；填錯時那一格紅框；其他動作是空的</summary>
        public string field { get; set; } = string.Empty;

        /// <summary>新增機台：那一列接著要擺的字；填錯照打的留著，加入了是空的</summary>
        public MachineInput draft { get; set; } = new();

        /// <summary>改一格、移除對著的那一台怎麼認（名稱，沒填寫 IP:Port）</summary>
        public string title { get; set; } = string.Empty;

        /// <summary>改一格擋下時是哪一台；其他動作是 0</summary>
        public int cell_id { get; set; }

        /// <summary>改一格擋下時是哪一格</summary>
        public string cell_field { get; set; } = string.Empty;

        /// <summary>改一格擋下時打的字</summary>
        public string cell_typed { get; set; } = string.Empty;

        /// <summary>沒成功時記進日誌的原因：上傳、下載是每一台沒成功的事實（vw_vncscp 的 batch_log），看資料夾、新增資料夾是哪一台、哪一個資料夾、機台回了什麼（browse_log），指令是那一句與結束的代碼；其他動作是空的</summary>
        public string reason { get; set; } = string.Empty;
    }

    #endregion
}
