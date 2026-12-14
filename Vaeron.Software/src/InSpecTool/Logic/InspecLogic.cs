using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HelixStudio.Contract;
using InSpecTool.Core;
using InSpecTool.Store;
using Models.HelixStudio;

namespace InSpecTool.Logic;

/// <summary>InSpecTool 的邏輯：使用者的一個動作一支方法，查、做、寫回依序寫在裡面；看的動作交回那個畫面綁的整份 Model，寫的動作交回 <see cref="Answer"/></summary>
/// <remarks>查與寫交給 InspecStore，已封存的月份交給平台的封存（<see cref="IArchiveReader"/>），自己不碰資料庫、檔案，也不碰畫面。每一列 inspec 是一件發生過的事，這裡只新增。
/// 判斷、篩選、計數、排序、字的寫法都在 vw_inspec：畫面上的值（打的條碼、每一格、搜尋的字、InSpec 問的提示、讀到的檔…）交給它，它算好要顯示的每一列與要記的每一件事（deed），這裡只照 type 挑出來、攤成畫面綁的 Model、照它寫。
/// Model 的屬性名照 vw_inspec 的欄位名，畫面的 {Binding} 照 Model 的屬性名，中間不轉換。
/// 資料庫碰不到的那幾步在這裡：日期框的字看不看得懂（封存要日子）、InSpec 的行程與對話框（Windows 呼叫在 Core）。標籤、標題、圖示與顏色是設計圖上固定的樣子，寫在 XAML。</remarks>
/// <param name="store">這支工具唯一碰資料庫與檔案的型別</param>
/// <param name="archive">平台的封存：最近執行的日期範圍涵蓋到已封存的月份時，從它讀</param>
public class InspecLogic(InspecStore store, IArchiveReader archive)
{
    /// <summary>最近執行的日期框收的寫法：年-月-日或年/月/日，月、日可以是一位數</summary>
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d"];

    /// <summary>這一次執行在用的那一支 InSpec（開跑時開起來的，或已經開著、接上的那一個）：停止只關它；沒有在跑是 null</summary>
    private Process? running;

    #region 量測

    /// <summary>量測頁打開（第一次打開、切回這支工具）：上次開跑之後平台被關掉、沒有收尾的那幾次記下沒有收尾，InSpec 寫入的檔所在的資料夾要在</summary>
    public Answer Open()
    {
        // 這一刻的樣子：還沒收尾的那幾次、InSpec 寫入的檔
        var rows = store.QueryItem(new AskItem());

        // 還沒收尾的那幾次：正在跑時不會打開這一頁，所以留著的都是上次開跑之後平台被關掉，記下沒有收尾
        store.InsertInspecList([.. rows.Where(row => row.type == "open").Select(row => new inspec { type = "lost", ref_id = row.id })]);

        // InSpec 寫入的檔所在的資料夾要在，才看得到它寫入
        store.InsertInputFolder($"{rows.First(row => row.type == "state").input_file}");

        return new Answer { kind = "success" };
    }

    /// <summary>照 vw_inspec 擺一次量測頁：每一項設定、左邊每一個欄位、符合料號的量測程式與選中的那一支、看的那幾天裡的最近執行（涵蓋到已封存的月份就連封存檔一起讀）、等著歸檔的第一筆；跑完的那一次寫在清單上方、照要不要蓋上來給結果</summary>
    /// <remarks>每一個動作做完都走這裡：讀的永遠是這一刻 vw_inspec 的樣子，設定改過的馬上就是新的。最近執行只在它會變的時候重讀（打開、跑完、InSpec 寫入、歸檔、換了搜尋或日子），掃條碼、改欄位不重讀。
    /// how 決定左邊每一格與條碼怎麼來：空字串照畫面；barcode 照條碼框的字填欄位（含 _ 擋下，第一欄料號整理過）；fields 條碼跟著每一格的值（格子不重畫，點下一格一次就進得去）；scan 剛掃完。
    /// 照條碼、欄位、掃完重找時，清單上只有一支才選好；照畫面時選著的那一支還在就留著。</remarks>
    /// <param name="typed">畫面上現在的那一份；第一次打開是 null</param>
    /// <param name="how">空字串、barcode、fields、scan</param>
    /// <param name="barcode">條碼框換成的字（清除是空字串）；null 照畫面上的</param>
    /// <param name="recent">重讀最近執行；false 時最近執行照畫面上的那一份</param>
    /// <param name="ran">跑完的那一次（執行交回的）；不是跑完是 null</param>
    public MeasureModel Page(MeasureModel? typed, string how, string? barcode, bool recent, Answer? ran)
    {
        var now = typed ?? new MeasureModel();

        // 開不了的那一次（沒有編號）不重讀最近執行
        var reread = recent && ran?.id != 0;

        // 最近執行的日子：看得懂才拿來篩，空的那一邊不限，看不懂的那一邊不篩（框標紅、寫原因是共用表格做的）
        DateOnly? start = DateOnly.TryParseExact(now.from.Trim(), Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ? first : null;
        DateOnly? end = DateOnly.TryParseExact(now.to.Trim(), Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ? last : null;

        // 日期範圍涵蓋到的封存月份：讀得到的檔讀出來交給資料庫，讀不到的月份交給共用表格照實寫；不重讀最近執行就不讀
        var archived = reread ? archive.Read("inspec", start, end) : null;

        // 這一刻 vw_inspec 照畫面上的值算好的每一列
        var rows = store.QueryItems(new AskItem
        {
            values = now.fields,
            mode = how,
            barcode = barcode ?? now.barcode,
            blocked = now.blocked,
            selected = now.selected?.id,
            recent = reread,
            keyword = now.keyword,
            from = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            id = ran?.id,
        }, archived);
        var state = rows.First(row => row.type == "state");
        var fields = rows.Where(row => row.type == "field").ToList();
        List<ProgramItem> programs = [.. rows.Where(row => row.type == "program")
            .Select(row => new ProgramItem { id = row.id ?? 0, program_name = $"{row.program_name}", path = $"{row.path}", folder = $"{row.folder}", changed_text = $"{row.changed_text}" })];
        var outcome = rows.FirstOrDefault(row => row.type == "run");
        var result = rows.FirstOrDefault(row => row.type == "result");

        // 攤成量測頁：設定、條碼、左邊每一格、最近執行的欄（每一個欄位一欄，共用表格照 path 一格一格往下取值）
        var page = now.Copy();
        page.input_file = $"{state.input_file}";
        page.search_folder = $"{state.search_folder}";
        page.interval = (double)(state.interval ?? 80);
        page.left_width = (double)(state.left_width ?? 380);
        page.recent_layout = $"{state.recent_layout}";
        page.barcode = $"{state.barcode}";
        page.blocked = state.blocked == true;
        page.barcode_fault = $"{state.barcode_fault}";
        page.fields = how == "fields" ? now.fields : [.. fields.Select(row => new FieldItem
        {
            id = row.id ?? 0,
            name = $"{row.name}",
            prompt = $"{row.prompt}",
            mode = $"{row.mode}",
            editable = row.editable == true,
            value = $"{row.value}",
        })];
        page.columns = [.. fields.Select(row => new ColumnItem { key = $"{row.key}", header = $"{row.name}", path = $"{row.path}" })];

        // 量測程式清單、選中的那一支（vw_inspec 給第幾支）、清單是空的為什麼、找的字
        page.programs = programs;
        page.selected = programs.ElementAtOrDefault(state.chosen_at ?? -1);
        page.hint = $"{state.hint}";
        page.tokens_text = $"{state.tokens_text}";
        page.scanning = how != "scan" && now.scanning;

        // 最近執行：重讀了才換；每一個欄位的值一格接一格（vw_inspec 串好的）
        page.archive = archived ?? now.archive;
        page.run_count = archived is null ? now.run_count : state.run_count ?? 0;
        page.recent = archived is null ? now.recent : [.. rows.Where(row => row.type == "recent").Select(row => new RecentItem
        {
            id = row.id ?? 0,
            time_text = $"{row.time_text}",
            program_name = $"{row.program_name}",
            values = JsonSerializer.Deserialize<ValueCell>(row.values ?? "null"),
            seconds_text = $"{row.seconds_text}",
            archive_mark = $"{row.archive_mark}",
            archive_ink = row.archive_ink,
        })];
        page.pending = state.pending ?? 0;

        // 跑完：左邊可以改了；開不了的原因蓋在整頁上；跑了的那一次寫在清單上方，要蓋上來的給結果與問過的每一個提示
        page.running = ran is null && now.running;
        page.status = ran is null ? now.status : outcome is null ? null : new StatusItem { archived = outcome.archived == true, status_text = $"{outcome.status_text}" };
        page.result = ran is null ? now.result : ran.id == 0 ? new RunItem { shown = true, title = ran.message } : result is null ? null : new RunItem
        {
            ran = true,
            shown = true,
            archived = result.archived == true,
            enabled = result.enabled == true,
            title = $"{result.title}",
            elapsed_text = $"{result.elapsed_text}",
            archive_text = $"{result.archive_text}",
            started_text = $"{result.started_text}",
            note = result.note,
            aborted = result.aborted == true,
            prompts = [.. rows.Where(row => row.type == "prompt").Select(row => new PromptItem { name = $"{row.name}", value_text = $"{row.value_text}" })],
        };

        return page;
    }

    /// <summary>開始重新查找（打開量測頁、改了設定時也掃一次）：清單先寫查找中、不能再按重新查找</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Scanning(MeasureModel typed)
    {
        var scanning = typed.Copy();
        scanning.scanning = true;
        scanning.programs = [];

        return scanning;
    }

    /// <summary>重新查找：在背景掃搜尋資料夾，記下掃了一次、這一次掃到的新的或改過的量測程式與不見的（比對是 vw_inspec 做的）</summary>
    public async Task<Answer> Scan()
    {
        // 搜尋資料夾照這一刻的設定（設定頁剛改過也是新的），與要記的那一次 scan
        var rows = store.QueryItem(new AskItem { save = "scan" });
        var folder = $"{rows.First(row => row.type == "state").search_folder}";
        List<inspec> scan = [.. rows.Where(row => row.type == "deed").Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)];

        // 在背景掃，畫面不卡
        var found = await Task.Run(() => store.QueryProgramList(folder));

        // 記下掃了一次
        store.InsertInspecList(scan);

        // 掃到的整份交給 vw_inspec，照它列的記：新的或改過的記 program，不見的記 gone，都指向這一次 scan
        store.InsertInspecList([.. store.QueryItem(new AskItem { save = "found", id = scan[0].id, files = found })
            .Where(row => row.type == "deed")
            .Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        return new Answer { kind = "success", id = scan[0].id };
    }

    /// <summary>最近執行那張表的工具列換了搜尋或日子（打字、從日曆選了日子、清除搜尋），或封存資料夾連不到時按了重試：記下工具列上的字（接著照它們再擺一次）</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="keyword">搜尋框的字</param>
    /// <param name="from">開始日期框的字（原樣）</param>
    /// <param name="to">結束日期框的字（原樣）</param>
    public MeasureModel Search(MeasureModel typed, string keyword, string from, string to)
    {
        var asked = typed.Copy();
        asked.keyword = keyword;
        asked.from = from;
        asked.to = to;

        return asked;
    }

    /// <summary>拖完中間的分隔、調了最近執行那張表：記下這一項改成什麼（下次打開照這樣）</summary>
    /// <param name="key">leftWidth（量測頁左欄寬）／recentLayout（最近執行那張表的版面）</param>
    /// <param name="number">新的數字；不是數字是 null</param>
    /// <param name="value">新的文字；不是文字是 null</param>
    public Answer Remember(string key, decimal? number, string? value)
    {
        // 記下這一項改成什麼
        store.InsertInspecList([new inspec { type = "setting", setting_key = key, number = number, value = value }]);

        return new Answer { kind = "success", saved = [key] };
    }

    /// <summary>開始執行：左邊不能改、清單上選中的那一支寫執行中，上一次的結果拿掉</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Running(MeasureModel typed)
    {
        var running = typed.Copy();
        running.running = true;
        running.result = null;
        running.status = null;

        return running;
    }

    /// <summary>InSpec 問到「先確認再填」的欄位、或在確認視窗裡打字：確認視窗蓋上來，值是條碼帶出來的（打字時是打的），框下面的原因拿掉</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="name">欄位名稱</param>
    /// <param name="prompt">InSpec 的提示文字</param>
    /// <param name="value">條碼帶出來的值，或打的字</param>
    public MeasureModel Asking(MeasureModel typed, string name, string prompt, string value)
    {
        var asking = typed.Copy();
        asking.confirm = new ConfirmItem { name = name, prompt = prompt, value = value };

        return asking;
    }

    /// <summary>確認填入（按鈕、在值上按 Enter）：值是空的不送，原因寫在框下面；有值就照這個值填（歸檔也用這個值）</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Confirm(MeasureModel typed)
    {
        var value = (typed.confirm?.value ?? string.Empty).Trim();
        var confirmed = typed.Copy();
        confirmed.confirm = typed.confirm is null ? null : new ConfirmItem { name = typed.confirm.name, prompt = typed.confirm.prompt, value = typed.confirm.value, empty = value.Length == 0, done = value.Length > 0 };

        return confirmed;
    }

    /// <summary>確認填入了、或按了停止：確認視窗拿掉</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Asked(MeasureModel typed)
    {
        var asked = typed.Copy();
        asked.confirm = null;

        return asked;
    }

    /// <summary>執行量測（選中那一支的「執行」、點兩下、在清單上按 Enter）：先確認開得了，記一次執行，開副本、自動填提示，InSpec 跑完讀回結果才歸檔（系統紀錄資料夾寫不進去就寫到備份輸出路徑）；按了停止就不歸檔</summary>
    /// <remarks>交回的 Answer：開不了、InSpec 寫入的檔被別的程式開著收不下來是 error、原因（沒有編號）；跑了是這一次的編號，歸檔了是 success，沒有歸檔是 error，
    /// message 是記進日誌的那一句（vw_inspec 寫好的：量測程式上方那一行，接上寫不進去的檔系統回報的原文）。</remarks>
    /// <param name="typed">按下執行那一刻畫面上的那一份</param>
    /// <param name="program">選的那一支量測程式</param>
    /// <param name="confirm">「先確認再填」時問操作員：欄位名稱、提示文字、條碼帶出來的值 → 確認後的值；按了停止是 null</param>
    public async Task<Answer> Run(MeasureModel typed, ProgramItem program, Func<string, string, string, string?> confirm)
    {
        // 這一次每一格的值另存一份：跑的途中改欄位不影響這一次
        List<FieldItem> snapshot = [.. typed.fields.Select(one => one.With(one.value))];

        // 量測程式原檔的內容，與 InSpec 寫入的檔現在的內容（還沒記下來的，開跑清空那個檔之前先記下來）
        var content = store.QueryText(program.path) ?? string.Empty;
        var input = store.QueryInput(typed.input_file);

        // vw_inspec 照畫面上的值算：開不了的原因、執行副本的內容、這一次每一格的值、InSpec 寫入的每一筆
        var rows = store.QueryItem(new AskItem { values = snapshot, program = program.program_name, text = content, input = input.Content, window = Native.TitleOf("InSpec") });
        var state = rows.First(row => row.type == "state");

        // 開不了（直接填的欄位空著、程式檔不在或是空程式）：原因交回，蓋在整頁上
        if (state.fault is not null) return new Answer { kind = "error", message = state.fault };

        // 開跑要清空 InSpec 寫入的檔：被別的程式開著、清不掉就不開跑，什麼都還沒記，系統回報的原文交回
        var held = store.QueryHeld(typed.input_file);
        if (held is not null) return new Answer { kind = "error", message = held };

        // InSpec 寫進去、還沒記下來的每一筆記成 InSpec 自己寫入，帶著寫入當下每一格的值；記下來再清空那個檔
        store.InsertInspecList([.. rows.Where(row => row.type == "block")
            .Select(row => new inspec { type = "write", title = row.title, export = row.export, fields = state.fields, file_at = input.At })]);
        if (state.blank == true) store.InsertBlankInput(typed.input_file);

        // 記一次執行，帶著這一次每一格的值
        var run = new inspec { type = "run", path = program.path, fields = state.fields };
        store.InsertInspecList([run]);

        // 執行副本放在 InSpec 寫入的檔旁邊（vw_inspec 取好名字、改好內容：自動匯出指到那個檔、打開、分隔、Unicode、CRLF），並清空那個檔；原檔不動
        var copy = $"{store.QueryItem(new AskItem { id = run.id }).First(row => row.type == "run").copy_path}";
        store.InsertCopy(copy, $"{state.copy_text}", typed.input_file);

        // InSpec 裝在哪裡：讀它自己的安裝資訊，不寫死；找不到就記下沒有執行
        var home = Native.InstallFolder("InSpec", "iscmd.exe");
        if (home.Length == 0) store.InsertInspecList([new inspec { type = "absent", ref_id = run.id }]);

        if (home.Length > 0)
        {
            // InSpec 沒開就開起來，記住這一次在用的就是它（iscmd 交給它跑、對話框只聽它、停止也只關它），等它能接受操作（Windows 通知，不輪詢）
            var inspec = Process.GetProcessesByName("InSpec").FirstOrDefault()
                         ?? Process.Start(new ProcessStartInfo(Path.Combine(home, "InSpec.exe")) { UseShellExecute = true, WorkingDirectory = home })!;
            running = inspec;
            await Task.Run(() => inspec.WaitForInputIdle(60000));

            // 等 InSpec 開起來的時候按了停止：不再開跑
            var halted = store.QueryItem(new AskItem { id = run.id }).First(row => row.type == "run").stopped == true;

            // 交給 iscmd 跑這一份副本：InSpec 有對話框出現就交過來，iscmd 跑完或 InSpec 不見就收
            using var dialogs = new Dialogs(inspec, halted ? null : new ProcessStartInfo(Path.Combine(home, "iscmd.exe"), $"/run \"{copy}\"") { UseShellExecute = false, CreateNoWindow = true });
            var seen = new List<inspec>();
            await foreach (var dialog in dialogs.Shown.ReadAllAsync())
            {
                // 不是提示（沒有提示文字 1278）：多半是錯誤或警告，記下它說什麼
                var label = Native.GetDlgItem(dialog, 1278);
                var words = label == IntPtr.Zero ? Native.Words(dialog) : string.Empty;
                if (words.Length > 0) seen.Add(new inspec { type = "alert", ref_id = run.id, message = words });
                if (label == IntPtr.Zero) continue;

                // 提示文字相同（不分大小寫）的那一欄、它這一次的值、要不要先讓操作員確認（vw_inspec 對好的）
                var ask = Native.TextOf(label).Trim();
                var match = store.QueryItem(new AskItem { prompt = ask, values = snapshot }).First(row => row.type == "match");

                // 「先確認再填」先讓操作員看一次、可以改；確認的時候按了停止就不填
                var value = match.confirm == true ? confirm($"{match.name}", ask, $"{match.value}") : $"{match.value}";
                if (value is null) continue;

                // 有值才填；問了什麼、填了什麼都記下來
                if (value.Length > 0) Native.Answer(dialog, value);
                seen.Add(new inspec { type = "prompt", ref_id = run.id, prompt = ask, value = value });
            }
            running = null;

            // 問過的每一個提示、跳出的訊息，與跑完或中途不見
            store.InsertInspecList([.. seen, new inspec { type = dialogs.Finished ? "finish" : "abort", ref_id = run.id, exit_code = dialogs.ExitCode }]);
        }

        // InSpec 寫出的這一次結果讀回來（vw_inspec 照 :BEGIN、:END 切好），記在這一次底下，清空那個檔
        var output = store.QueryInput(typed.input_file);
        var back = store.QueryItem(new AskItem { values = typed.fields, input = output.Content, window = Native.TitleOf("InSpec") });
        var written = back.First(row => row.type == "state");

        // 有要收的、那個檔卻被別的程式開著清不掉：先不收（內容留在檔裡，放開之後照 InSpec 自己寫入收下來），系統回報的原文交回
        var busy = written.blank == true ? store.QueryHeld(typed.input_file) : null;
        if (busy is not null) return new Answer { kind = "error", message = busy };

        store.InsertInspecList([.. back.Where(row => row.type == "block")
            .Select(row => new inspec { type = "write", ref_id = run.id, title = row.title, export = row.export, fields = written.fields, file_at = output.At })]);
        if (written.blank == true) store.InsertBlankInput(typed.input_file);

        // 自動歸檔：vw_inspec 照料號、批號、壓合算好可以寫的檔（主要的在前、備份在後），寫進第一個寫得進去的，記下寫到哪裡與寫不進去的原文；都寫不進去也記下來；按了停止、沒寫出東西不歸檔
        var done = store.QueryItem(new AskItem { id = run.id }).First(row => row.type == "run");
        var archived = done.archiving == true ? store.InsertArchive(done.targets!, $"{done.export}") : null;
        if (archived is not null) store.InsertInspecList([new inspec { type = archived.Path is null ? "miss" : "archive", ref_id = done.write_id, path = archived.Path, message = archived.Refused }]);

        // 這一次的結果：歸檔了沒有、記進日誌的那一句（vw_inspec 寫好的）
        var outcome = store.QueryItem(new AskItem { id = run.id }).First(row => row.type == "run");

        return new Answer { kind = $"{outcome.kind}", message = $"{outcome.fault}", id = run.id };
    }

    /// <summary>停止（執行中那一列的「停止」、確認視窗的「停止」）：還沒收尾的那一次記下按了停止（不歸檔），關掉這一次執行在用的那一支 InSpec（這台電腦上其他的 InSpec 不動）。執行那一支看到它不見就收尾</summary>
    public Answer Stop()
    {
        // 記下按了停止：還沒收尾的每一次
        store.InsertInspecList([.. store.QueryItem(new AskItem()).Where(row => row.type == "open").Select(row => new inspec { type = "stop", ref_id = row.id })]);

        // 關掉這一次執行在用的那一支 InSpec：開跑時記住的那一個行程（不照名稱找，別的 InSpec 不會被關）；已經結束了就不用關
        if (running is { HasExited: false }) running.Kill();

        return new Answer { kind = "success" };
    }

    /// <summary>關掉這次的結果</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Close(MeasureModel typed)
    {
        var closed = typed.Copy();
        closed.result = null;

        return closed;
    }

    /// <summary>勾了或取消結果左下角的勾選框：記下下次跑完要不要顯示結果（跟設定頁的「跑完顯示結果」是同一項）；跟存著的不一樣（vw_inspec 比的）才記</summary>
    /// <param name="typed">畫面上現在的那一份（結果上勾選框現在的樣子）</param>
    public Answer Display(MeasureModel typed)
    {
        // 跟存著的不一樣，vw_inspec 才列出要記的那一件
        var deeds = store.QueryItem(new AskItem { save = "setting", setting = new SettingItem { setting_key = "showResult", enabled = typed.result?.enabled } })
            .Where(row => row.type == "deed")
            .ToList();
        store.InsertInspecList([.. deeds.Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        return new Answer { kind = "success", saved = [.. deeds.Select(row => $"{row.saved_key}")] };
    }

    /// <summary>InSpec 寫入了（操作員自己用 InSpec 跑、平台關著時寫的）：每一筆記成一件 InSpec 自己寫入，清空那個檔；那個檔被別的程式開著、清不掉就先不收</summary>
    /// <remarks>程式的自動匯出有開分隔時，InSpec 每跑一次前後各寫一行 :BEGIN、:END；vw_inspec 照這兩行切成一次一筆，沒有就整段當一筆，有一筆寫了 :BEGIN 還沒寫 :END（InSpec 還在寫）就先不收。
    /// 每一筆的欄位值（內容裡的回答、開跑時的值、寫入當下左邊填的值）與它屬於哪一次執行，由 vw_inspec 算。</remarks>
    /// <remarks>交回的 Answer：收下了（或沒有要收的）是 success；收不下來是 error 與系統回報的原文，什麼都沒記，內容留在檔裡等下一次。</remarks>
    /// <param name="typed">畫面上現在的那一份（InSpec 寫入的檔、左邊每一格的值）</param>
    public Answer Receive(MeasureModel typed)
    {
        // InSpec 寫入的檔現在的內容；還不在或還是空的就沒有
        var input = store.QueryInput(typed.input_file);

        // vw_inspec 切好的每一筆，屬於標題列上開著的那一支量測程式；寫入當下左邊每一格的值
        var rows = store.QueryItem(new AskItem { values = typed.fields, input = input.Content, window = Native.TitleOf("InSpec") });
        var state = rows.First(row => row.type == "state");

        // 有要收的、那個檔卻被別的程式開著清不掉：先不收（記了又清不掉，下一次會再記一遍），系統回報的原文交回
        var held = state.blank == true ? store.QueryHeld(typed.input_file) : null;
        if (held is not null) return new Answer { kind = "error", message = held };

        // 每一筆記成一件寫入；記下來再清空那個檔，之後 InSpec 再寫、視窗或平台被關，這些都還在
        store.InsertInspecList([.. rows.Where(row => row.type == "block")
            .Select(row => new inspec { type = "write", title = row.title, export = row.export, fields = state.fields, file_at = input.At })]);
        if (state.blank == true) store.InsertBlankInput(typed.input_file);

        return new Answer { kind = "success" };
    }

    /// <summary>InSpec 寫入的檔收不下來：系統回報的原文蓋在整頁上，看完按關閉；正在跑的照樣在跑</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="answer">收下那一步交回的</param>
    public MeasureModel Refused(MeasureModel typed, Answer answer)
    {
        var refused = typed.Copy();
        refused.result = new RunItem { shown = true, title = answer.message };

        return refused;
    }

    #endregion

    #region 歸檔視窗

    /// <summary>打開歸檔視窗、InSpec 又寫入了、不歸檔換下一筆：等著歸檔的第一筆（先寫入的在前）；換了一筆就換成它的路徑與料號，同一筆留著畫面上打的；沒有了 item 是 null</summary>
    /// <param name="typed">歸檔視窗上現在的那一份；剛打開、換下一筆是 null</param>
    public ManualModel Pending(ManualModel? typed)
    {
        // 等著歸檔的第一筆
        var item = store.QueryItem(new AskItem())
            .Where(row => row.type == "pending")
            .Select(row => new PendingItem
            {
                id = row.id ?? 0,
                written_text = $"{row.written_text}",
                program_name = $"{row.program_name}",
                pending_count = row.pending_count ?? 0,
                target = $"{row.target}",
                part = $"{row.part}",
                export = $"{row.export}",
            })
            .FirstOrDefault();

        // 還是畫面上那一筆：打的路徑、料號留著
        var same = typed is not null && typed.item?.id == item?.id;

        return new ManualModel
        {
            item = item,
            target = same ? typed!.target : item?.target ?? string.Empty,
            part = same ? typed!.part : item?.part ?? string.Empty,
            how = same ? typed!.how : "auto",
            answer = same ? typed!.answer : null,
            copied = same && typed!.copied,
            saved = same ? typed!.saved : string.Empty,
        };
    }

    /// <summary>歸檔視窗打著料號：原因拿掉；路徑還是照料號算的，就照 vw_inspec 算出料號改成這樣時的路徑（只看，不記下來，按下歸檔才記）</summary>
    /// <param name="typed">歸檔視窗上現在的那一份（料號框裡的字）</param>
    public ManualModel Part(ManualModel typed)
    {
        // 假如料號改成這樣，vw_inspec 算的路徑
        var draft = store.QueryItem(new AskItem { item = typed.item?.id ?? 0, draft = "part", part = typed.part })
            .Where(row => row.type == "pending")
            .Select(row => $"{row.target}")
            .FirstOrDefault();

        var typedPart = typed.Copy();
        typedPart.answer = null;
        typedPart.target = typed.how == "auto" ? draft ?? typed.target : typed.target;

        return typedPart;
    }

    /// <summary>歸檔視窗自己改了路徑：之後改料號不再動它，原因拿掉；按下歸檔才記下來</summary>
    /// <param name="typed">歸檔視窗上現在的那一份（路徑框裡的字）</param>
    public ManualModel Where(ManualModel typed)
    {
        var where = typed.Copy();
        where.how = "typed";
        where.answer = null;

        return where;
    }

    /// <summary>歸檔視窗選了檔（選擇檔案…，Windows 的另存新檔）：路徑就是選的檔，料號照 vw_inspec 從檔名 {料號}_{批號}.txt 帶出來，只看，不記下來；按下歸檔才記</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    /// <param name="file">選的檔</param>
    public ManualModel Pick(ManualModel typed, string file)
    {
        // 假如選了這個檔，vw_inspec 算的路徑與料號
        var draft = store.QueryItem(new AskItem { item = typed.item?.id ?? 0, draft = "pick", target = file }).FirstOrDefault(row => row.type == "pending");

        var picked = typed.Copy();
        picked.how = "picked";
        picked.answer = null;
        picked.target = draft is null ? file : $"{draft.target}";
        picked.part = draft is null ? typed.part : $"{draft.part}";

        return picked;
    }

    /// <summary>歸檔到路徑（按鈕、在路徑或料號框按 Enter）：先記下操作員確認的事（選了哪一個檔或自己打的路徑、確認的料號），再附加到路徑那個檔，那個檔寫不進去（磁碟或網路資料夾不在、沒有權限、被鎖住）、或有一層超過 255 字，
    /// 就改存到備份輸出路徑底下同樣的相對路徑；記下寫到哪裡與寫不進去的原文</summary>
    /// <remarks>交回的 Answer：寫不成是 error 與原因；寫成了是 success，message 是改存到備份的原因與存到哪裡（沒有是空字串），都是 vw_inspec 寫好的；id 是這一筆。</remarks>
    /// <param name="typed">歸檔視窗上現在的那一份（路徑、料號框裡的字與路徑怎麼來的）</param>
    public Answer Export(ManualModel typed)
    {
        var id = typed.item?.id ?? 0;

        // 操作員確認的事（vw_inspec 照路徑怎麼來的列好）：選了檔或自己打了路徑，與確認的料號
        store.InsertInspecList([.. store.QueryItem(new AskItem { item = id, save = "export", how = typed.how, target = typed.target, part = typed.part })
            .Where(row => row.type == "deed")
            .Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        // 那一筆與 vw_inspec 算好可以寫的檔
        var held = store.QueryItem(new AskItem { item = id }).FirstOrDefault(row => row.type == "pending");

        // 寫進第一個寫得進去的，記下寫到哪裡與寫不進去的原文；都寫不進去也記下來
        var written = held?.archiving == true ? store.InsertArchive(held.targets!, $"{held.export}") : null;
        if (written is not null) store.InsertInspecList([new inspec { type = written.Path is null ? "miss" : "archive", ref_id = id, path = written.Path, message = written.Refused }]);

        // 寫不成：原因（vw_inspec 寫好的）
        if (written?.Path is null) return new Answer { kind = "error", message = $"{store.QueryItem(new AskItem { item = id }).FirstOrDefault(row => row.type == "pending")?.fault}", id = id };

        // 寫成了：改存到備份的原因與存到哪裡（vw_inspec 寫好的）
        var outcome = store.QueryItem(new AskItem { id = id }).First(row => row.type == "run");

        return new Answer { kind = "success", message = $"{outcome.saved_note}", id = id };
    }

    /// <summary>按下歸檔之後：寫不成就留在這一筆、寫上原因；寫成了換下一筆，改存到備份的原因與存到哪裡寫出來，沒有下一筆而且改存到備份，視窗留著讓人看到、只剩關閉，標題下那一行寫待歸檔 0 筆</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    /// <param name="answer">歸檔交回的</param>
    public ManualModel Exported(ManualModel typed, Answer answer)
    {
        // 這一筆歸檔之後還有幾筆等著歸檔、要不要留著（vw_inspec 算好的），與等著歸檔的下一筆
        var rows = store.QueryItem(new AskItem { id = answer.id });
        var outcome = rows.FirstOrDefault(row => row.type == "run");
        var next = rows.Where(row => row.type == "pending")
            .Select(row => new PendingItem
            {
                id = row.id ?? 0,
                written_text = $"{row.written_text}",
                program_name = $"{row.program_name}",
                pending_count = row.pending_count ?? 0,
                target = $"{row.target}",
                part = $"{row.part}",
                export = $"{row.export}",
            })
            .FirstOrDefault();

        // 寫不成：原因放在這一筆上
        var failed = typed.Copy();
        failed.answer = new Answer { kind = answer.kind, message = answer.message };

        // 沒有下一筆而且改存到備份：視窗留著，只剩關閉
        var stay = typed.Copy();
        stay.item = typed.item is null ? null : new PendingItem
        {
            id = typed.item.id,
            written_text = typed.item.written_text,
            program_name = typed.item.program_name,
            pending_count = outcome?.pending_count ?? 0,
            target = typed.item.target,
            part = typed.item.part,
            export = typed.item.export,
        };
        stay.answer = null;
        stay.saved = answer.message;
        stay.finished = true;

        // 換下一筆（沒有了 item 是 null）
        var moved = new ManualModel { item = next, target = next?.target ?? string.Empty, part = next?.part ?? string.Empty, saved = answer.message };

        return answer.kind == "error" ? failed : outcome?.finished == true ? stay : moved;
    }

    /// <summary>複製內容：按鈕換成「已複製」，之後不會自己換回來</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public ManualModel Copied(ManualModel typed)
    {
        var copied = typed.Copy();
        copied.copied = true;

        return copied;
    }

    /// <summary>不歸檔：這一筆記下操作員不歸檔（留在最近執行裡，沒有歸檔）</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public Answer Skip(ManualModel typed)
    {
        // 記下這一筆不歸檔
        if (typed.item is not null) store.InsertInspecList([new inspec { type = "skip", ref_id = typed.item.id }]);

        return new Answer { kind = "success" };
    }

    #endregion

    #region 設定

    /// <summary>照 vw_inspec 擺一次設定這一節：每一項設定現在的值、欄位結構的每一列；這次打開存過的那幾項旁邊寫已儲存</summary>
    /// <remarks>改一項設定、改一個欄位時，欄位結構的每一列還是畫面上那幾列（不重畫，按 Tab 到下一格不會掉），只把存好的編號與能不能上下移（vw_inspec 給的）換上去；上下移、移除、鎖定前存完照 vw_inspec 重畫。</remarks>
    /// <param name="typed">設定這一節現在的那一份；剛顯示出來是 null（這次打開還沒存過）</param>
    /// <param name="answer">剛剛存的那一個動作交回的（存了哪幾項）；沒有是 null</param>
    /// <param name="keep">欄位結構留著畫面上那幾列</param>
    public SetupModel Setup(SetupModel? typed, Answer? answer, bool keep)
    {
        // 這一刻的每一項設定、每一個欄位，與畫面上每一列能不能上下移
        var rows = store.QueryItem(new AskItem { rows = typed?.rows });
        var marks = rows.Where(row => row.type == "row").ToList();

        // 畫面上那幾列：能不能上下移照 vw_inspec（跟畫面上的先後一樣）
        for (var at = 0; keep && at < marks.Count; at++)
        {
            typed!.rows[at].up_id = marks[at].up_id;
            typed.rows[at].down_id = marks[at].down_id;
        }

        return new SetupModel
        {
            settings = rows.Where(row => row.type == "setting").ToDictionary(
                row => $"{row.setting_key}",
                row => new SettingItem
                {
                    setting_key = $"{row.setting_key}",
                    enabled = row.enabled,
                    number = row.number,
                    path = $"{row.path}",
                    saved_text = $"{row.saved_text}",
                    saved = answer?.saved.Contains($"{row.setting_key}") == true || typed?.settings.GetValueOrDefault($"{row.setting_key}")?.saved == true,
                }),
            field_saved = $"{rows.First(row => row.type == "state").field_saved}",
            field_shown = typed?.field_shown == true || answer?.saved.Contains("fields") == true,
            rows = keep ? typed!.rows : [.. rows
                .Where(row => row.type == "field")
                .Select(row => new RowItem { id = row.id ?? 0, position = row.position ?? 0, name = $"{row.name}", prompt = $"{row.prompt}", mode = $"{row.mode}", editable = row.editable == true, up_id = row.up_id, down_id = row.down_id })],
            shown = typed?.shown ?? [],
            found = typed?.found ?? 0,
        };
    }

    /// <summary>平台設定的搜尋字換了（點進這一節、打字、清除搜尋）：vw_inspec 照每一項的名稱、說明、所在那一群的標題、現在的值，不分大小寫算好每一項、每一群看不看得到與搜到幾項（沒打字是一共幾項）</summary>
    /// <remarks>名稱、說明、群組標題是設計圖上固定的字，寫在 XAML（vw_inspec 沒有這些字），由畫面交進來；現在的值照這一份（路徑框裡還沒離開的字也算）。</remarks>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="query">平台交來的搜尋字；空字串是不篩</param>
    /// <param name="words">畫面上每一項與每一群寫死的字，照設定代碼或群組代碼（例：searchFolder、paths）</param>
    public SetupModel Find(SetupModel typed, string query, IReadOnlyDictionary<string, string> words)
    {
        // 每一項、每一群看不看得到，搜到幾項
        var rows = store.QueryItem(new AskItem { query = query, words = words, settings = typed.settings, rows = typed.rows });

        var filtered = typed.Copy();
        filtered.shown = rows.Where(row => row.type == "find").ToDictionary(row => $"{row.setting_key}", row => row.shown == true);
        filtered.found = rows.First(row => row.type == "state").found ?? 0;

        return filtered;
    }

    /// <summary>改一項設定（路徑框離開、選了資料夾、選了條碼解析間隔、勾跑完顯示結果）：跟存著的不一樣（vw_inspec 比的）才記下這一項改成畫面上的值</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="key">哪一項</param>
    /// <param name="picked">從選資料夾視窗選的路徑；沒有選是 null，照畫面上的值</param>
    public Answer Change(SetupModel typed, string key, string? picked)
    {
        // 畫面上這一項的值（路徑、間隔或開關）
        var now = typed.settings.GetValueOrDefault(key) ?? new SettingItem();

        // 跟存著的不一樣，vw_inspec 才列出要記的那一件
        var deeds = store.QueryItem(new AskItem { save = "setting", setting = new SettingItem { setting_key = key, enabled = now.enabled, number = now.number, path = picked ?? now.path } })
            .Where(row => row.type == "deed")
            .ToList();
        store.InsertInspecList([.. deeds.Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        return new Answer { kind = "success", saved = [.. deeds.Select(row => $"{row.saved_key}")] };
    }

    /// <summary>新增一個欄位：最下面多一列（還沒存，填了名稱離開才存）</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public SetupModel Add(SetupModel typed)
    {
        var added = typed.Copy();
        added.rows = [.. typed.rows, new RowItem { position = typed.rows.Count + 1 }];

        return added;
    }

    /// <summary>改了一個欄位（名稱、提示離開那一格，切了量測頁可改，換了填法）：整個欄位寫下來（vw_inspec 列好：新的排在最後，名稱清空就是移除）；寫進去的編號記回那一列</summary>
    /// <param name="row">改了的那一列</param>
    public Answer Save(RowItem row)
    {
        // vw_inspec 列好要記的：名稱有字就寫下整個欄位，名稱清空、而且已經存過就是移除
        var deeds = store.QueryItem(new AskItem { save = "row", rows = [row] }).Where(one => one.type == "deed").ToList();
        List<inspec> written = [.. deeds.Select(one => JsonSerializer.Deserialize<inspec>($"{one.deed}")!)];
        store.InsertInspecList(written);

        // 寫進去的那一欄的編號記回那一列；移除了就是還沒存過的新的一列
        row.id = written.Where(one => one.type == "field").Select(one => one.ref_id ?? one.id).FirstOrDefault();

        return new Answer { kind = "success", id = row.id, saved = [.. deeds.Select(one => $"{one.saved_key}")] };
    }

    /// <summary>上移或下移一個欄位：跟上面（或下面）那一欄換先後，兩欄都整個寫下來（vw_inspec 列好）；條碼分段的順序跟著換</summary>
    /// <param name="id">那一欄的編號</param>
    /// <param name="up">上移；false 是下移</param>
    public Answer Move(int id, bool up)
    {
        // vw_inspec 列好的兩欄
        var deeds = store.QueryItem(new AskItem { save = "move", move = id, up = up }).Where(row => row.type == "deed").ToList();
        store.InsertInspecList([.. deeds.Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        return new Answer { kind = "success", saved = [.. deeds.Select(row => $"{row.saved_key}")] };
    }

    /// <summary>移除一個欄位：記下移除；條碼分段的順序跟著往前補</summary>
    /// <param name="id">那一欄的編號；還沒存過的是 0，不用記</param>
    public Answer Drop(int id)
    {
        // vw_inspec 列好的移除
        var deeds = store.QueryItem(new AskItem { save = "drop", drop = id }).Where(row => row.type == "deed").ToList();
        store.InsertInspecList([.. deeds.Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        return new Answer { kind = "success", saved = ["fields"] };
    }

    /// <summary>時間到自動鎖定（或按了鎖定）之前：路徑框裡還沒離開的字、欄位名稱與提示還沒存的，照離開那一格時一樣存起來（跟存著的不一樣的，vw_inspec 列好）</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public Answer Flush(SetupModel typed)
    {
        // vw_inspec 列好要記的：路徑跟存著的不一樣、欄位名稱或提示跟存著的不一樣（新的一列有名稱才算，名稱清空的是移除）
        var deeds = store.QueryItem(new AskItem { save = "flush", settings = typed.settings, rows = typed.rows }).Where(row => row.type == "deed").ToList();
        store.InsertInspecList([.. deeds.Select(row => JsonSerializer.Deserialize<inspec>($"{row.deed}")!)]);

        return new Answer { kind = "success", saved = [.. deeds.Select(row => $"{row.saved_key}")] };
    }

    #endregion

    #region 模型

    /// <summary>量測頁綁的那一份：這一刻 vw_inspec 的樣子，加上畫面上打著還沒送出的（條碼、欄位值、最近執行的搜尋與日子）</summary>
    public class MeasureModel
    {
        /// <summary>InSpec 寫入的檔（量測程式的自動匯出指到這裡）</summary>
        [StringLength(32767)]
        public string input_file { get; set; } = string.Empty;

        /// <summary>搜尋資料夾；還沒選是空字串</summary>
        [StringLength(32767)]
        public string search_folder { get; set; } = string.Empty;

        /// <summary>條碼解析間隔：條碼停止輸入多久後開始解析，毫秒</summary>
        public double interval { get; set; } = 80;

        /// <summary>左欄上次拖到多寬，px</summary>
        public double left_width { get; set; } = 380;

        /// <summary>最近執行那張表上次調成的版面；沒調過是空字串</summary>
        public string recent_layout { get; set; } = string.Empty;

        /// <summary>條碼框的字：掃進來的原樣，改了欄位是每一格的值接起來</summary>
        public string barcode { get; set; } = string.Empty;

        /// <summary>條碼含不允許的字元，擋下：XAML 照它在條碼下面顯示 barcode_fault</summary>
        public bool blocked { get; set; }

        /// <summary>條碼擋下時寫在條碼下面的那一句（vw_inspec 寫好的）；沒擋下是空字串</summary>
        public string barcode_fault { get; set; } = string.Empty;

        /// <summary>左邊的每一個欄位，照順序</summary>
        public List<FieldItem> fields { get; set; } = [];

        /// <summary>最近執行裡每一個欄位那一欄，照欄位順序</summary>
        public List<ColumnItem> columns { get; set; } = [];

        /// <summary>符合的每一支量測程式，新的在上；查找中是空的</summary>
        public List<ProgramItem> programs { get; set; } = [];

        /// <summary>選中的那一支：只有一支就是它；沒選是 null</summary>
        public ProgramItem? selected { get; set; }

        /// <summary>清單是空的為什麼：part（第一個欄位還沒有值）／none（搜尋資料夾裡沒有符合的檔）／空字串（有結果）；XAML 照它寫那一行</summary>
        public string hint { get; set; } = string.Empty;

        /// <summary>用來找量測程式的字，以「」或「」接起來（沒有符合的檔時那一行寫它）</summary>
        public string tokens_text { get; set; } = string.Empty;

        /// <summary>正在掃搜尋資料夾：清單寫查找中、幾支寫破折號、不能再按重新查找</summary>
        public bool scanning { get; set; }

        /// <summary>正在跑一次：左邊不能改、清單上選中的那一支寫執行中與停止</summary>
        public bool running { get; set; }

        /// <summary>上一次跑完的結果：量測程式標題旁那一行；這次打開還沒跑過、跑的時候是 null</summary>
        public StatusItem? status { get; set; }

        /// <summary>最近執行的搜尋框</summary>
        public string keyword { get; set; } = string.Empty;

        /// <summary>最近執行的開始日期框的字（原樣，YYYY-MM-DD）；空的是不限</summary>
        public string from { get; set; } = string.Empty;

        /// <summary>最近執行的結束日期框的字（原樣，YYYY-MM-DD）；空的是不限</summary>
        public string to { get; set; } = string.Empty;

        /// <summary>日期範圍涵蓋到的封存（平台的封存讀好的）：共用表格照它在工具列底下寫讀不到的月份、資料夾連不到時最上面畫一條、選日期裡讀不到的月份不能點；還沒讀過是 null</summary>
        public ArchiveRead? archive { get; set; }

        /// <summary>一共有幾次執行與 InSpec 自己寫入：零時最近執行那一行寫還沒有執行紀錄</summary>
        public int run_count { get; set; }

        /// <summary>最近執行：看的那幾天裡搜得到的每一次，新的在上</summary>
        public List<RecentItem> recent { get; set; } = [];

        /// <summary>蓋在整頁上的這一次結果；沒有是 null</summary>
        public RunItem? result { get; set; }

        /// <summary>先確認再填那一個視窗；沒有是 null</summary>
        public ConfirmItem? confirm { get; set; }

        /// <summary>等著歸檔的第一筆的編號；沒有是 0</summary>
        public int pending { get; set; }

        /// <summary>同一份再拿一份，動作只換它要換的那幾樣</summary>
        public MeasureModel Copy() => (MeasureModel)MemberwiseClone();
    }

    /// <summary>左邊的一個欄位</summary>
    public class FieldItem
    {
        /// <summary>這個欄位的編號</summary>
        public int id { get; set; }

        /// <summary>欄位名稱；長度照資料表欄位的定義</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>對應的 InSpec 提示文字；長度照資料表欄位的定義</summary>
        [StringLength(255)]
        public string prompt { get; set; } = string.Empty;

        /// <summary>fill（直接填）／confirm（先確認再填）；XAML 照它寫量測頁不能改的那一格下面那一行</summary>
        [StringLength(7)]
        public string mode { get; set; } = string.Empty;

        /// <summary>量測頁上可以改：false 時 XAML 變成唯讀、灰底，下面寫為什麼</summary>
        public bool editable { get; set; }

        /// <summary>目前的值（畫面上打的）</summary>
        public string value { get; set; } = string.Empty;

        /// <summary>同一個欄位換成這個值</summary>
        /// <param name="value">新的值</param>
        public FieldItem With(string value) =>
            new() { id = id, name = name, prompt = prompt, mode = mode, editable = editable, value = value };
    }

    /// <summary>最近執行裡一個欄位的那一欄：共用表格照 path 取每一列的值</summary>
    public class ColumnItem
    {
        /// <summary>存版面用的代碼：field{欄位編號}，改了名稱版面還對得上</summary>
        public string key { get; set; } = string.Empty;

        /// <summary>表頭：欄位名稱</summary>
        [StringLength(50)]
        public string header { get; set; } = string.Empty;

        /// <summary>取值的路徑：第幾個欄位就從 values 往下走幾步 next，最後取 value</summary>
        public string path { get; set; } = string.Empty;
    }

    /// <summary>最近執行的一列</summary>
    public class RecentItem
    {
        /// <summary>那一次執行（或 InSpec 自己寫入）的編號</summary>
        public int id { get; set; }

        /// <summary>時刻 YYYY-MM-DD HH:MI</summary>
        [StringLength(16)]
        public string time_text { get; set; } = string.Empty;

        /// <summary>量測程式的檔名</summary>
        public string program_name { get; set; } = string.Empty;

        /// <summary>這一次每一個欄位的值，照欄位順序一格接一格（共用表格只認屬性名稱，取第幾格就往下走幾步）</summary>
        public ValueCell? values { get; set; }

        /// <summary>從按下執行到跑完幾秒；沒有收尾是空字串（表格寫破折號）</summary>
        [StringLength(16)]
        public string seconds_text { get; set; } = string.Empty;

        /// <summary>已歸檔／沒有歸檔／沒有歸檔 · 已停止</summary>
        [StringLength(16)]
        public string archive_mark { get; set; } = string.Empty;

        /// <summary>歸檔那一格的字色（平台的顏色名稱）；跟著那一列是 null</summary>
        public string? archive_ink { get; set; }
    }

    /// <summary>一個欄位的值與下一個欄位的那一格</summary>
    public class ValueCell
    {
        /// <summary>這一欄的值；沒有是空字串（表格寫破折號）</summary>
        public string value { get; set; } = string.Empty;

        /// <summary>下一個欄位；最後一個是 null</summary>
        public ValueCell? next { get; set; }
    }

    /// <summary>找到的一支量測程式</summary>
    public class ProgramItem
    {
        /// <summary>掃到它的那一列</summary>
        public int id { get; set; }

        /// <summary>檔名</summary>
        public string program_name { get; set; } = string.Empty;

        /// <summary>完整路徑</summary>
        [StringLength(32767)]
        public string path { get; set; } = string.Empty;

        /// <summary>所在的資料夾（完整路徑），寫在檔名下面</summary>
        [StringLength(32767)]
        public string folder { get; set; } = string.Empty;

        /// <summary>修改時刻 YYYY-MM-DD HH:MI</summary>
        [StringLength(16)]
        public string changed_text { get; set; } = string.Empty;
    }

    /// <summary>掃到的一個量測程式檔</summary>
    public class ProgramFile
    {
        /// <summary>完整路徑</summary>
        [StringLength(32767)]
        public string Path { get; set; } = string.Empty;

        /// <summary>位元組數</summary>
        public long Size { get; set; }

        /// <summary>修改時刻（UTC）</summary>
        public DateTime At { get; set; }
    }

    /// <summary>歸檔檔落地的結果</summary>
    public class ArchivedFile
    {
        /// <summary>寫進去的那一個檔；都寫不進去是 null</summary>
        [StringLength(32767)]
        public string? Path { get; set; }

        /// <summary>寫不進去的每一個檔系統回報的原文，以；接起來；都寫得進去是 null</summary>
        public string? Refused { get; set; }
    }

    /// <summary>InSpec 寫入的檔現在的樣子</summary>
    public class InputFile
    {
        /// <summary>內容；不在是空字串</summary>
        public string Content { get; set; } = string.Empty;

        /// <summary>寫入的時刻（UTC）；不在是 null</summary>
        public DateTime? At { get; set; }
    }

    /// <summary>量測程式標題旁那一行：上一次跑完的結果</summary>
    public class StatusItem
    {
        /// <summary>歸檔了：XAML 照它用綠字，否則紅字</summary>
        public bool archived { get; set; }

        /// <summary>已歸檔 {檔名}，沒有歸檔是原因</summary>
        public string status_text { get; set; } = string.Empty;
    }

    /// <summary>蓋在整頁上的結果：跑完的這一次，或開不了的原因</summary>
    public class RunItem
    {
        /// <summary>真的跑了一次：XAML 照它擺出結果的每一列</summary>
        public bool ran { get; set; }

        /// <summary>要不要蓋上來</summary>
        public bool shown { get; set; }

        /// <summary>歸檔了：XAML 照它把記號換成綠勾，否則是紅色警示</summary>
        public bool archived { get; set; }

        /// <summary>「跑完顯示結果」現在開著沒有：左下角的勾選框照它勾，勾或取消就換它</summary>
        public bool enabled { get; set; }

        /// <summary>標題：已歸檔／沒有歸檔，開不了是原因</summary>
        public string title { get; set; } = string.Empty;

        /// <summary>標題旁的秒數；沒跑完是空字串</summary>
        public string elapsed_text { get; set; } = string.Empty;

        /// <summary>歸檔檔；沒歸檔是破折號</summary>
        public string archive_text { get; set; } = string.Empty;

        /// <summary>按下執行的時刻</summary>
        public string started_text { get; set; } = string.Empty;

        /// <summary>備註；沒有是 null，XAML 照它藏起那一列；InSpec 中途被關掉時是原因那一列</summary>
        public string? note { get; set; }

        /// <summary>InSpec 中途被關掉：XAML 照它只擺原因與時間</summary>
        public bool aborted { get; set; }

        /// <summary>每個提示填了什麼，照 InSpec 問的先後</summary>
        public List<PromptItem> prompts { get; set; } = [];
    }

    /// <summary>結果那一塊的一個提示</summary>
    public class PromptItem
    {
        /// <summary>提示相同的那一個欄位的名稱，沒有就是提示文字</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>填了什麼；沒填是破折號</summary>
        public string value_text { get; set; } = string.Empty;
    }

    /// <summary>先確認再填那一個視窗</summary>
    public class ConfirmItem
    {
        /// <summary>欄位名稱</summary>
        public string name { get; set; } = string.Empty;

        /// <summary>InSpec 的提示文字</summary>
        public string prompt { get; set; } = string.Empty;

        /// <summary>要填進去的值：條碼帶出來的，操作員可以改</summary>
        public string value { get; set; } = string.Empty;

        /// <summary>按了確認填入、值卻是空的：XAML 照它把框標紅、下面寫原因</summary>
        public bool empty { get; set; }

        /// <summary>確認了：畫面照它讓 InSpec 接著跑</summary>
        public bool done { get; set; }
    }

    /// <summary>歸檔視窗綁的那一份</summary>
    public class ManualModel
    {
        /// <summary>等著歸檔的那一筆；沒有了是 null，視窗關掉</summary>
        public PendingItem? item { get; set; }

        /// <summary>路徑框</summary>
        [StringLength(32767)]
        public string target { get; set; } = string.Empty;

        /// <summary>料號框</summary>
        public string part { get; set; } = string.Empty;

        /// <summary>路徑框的字怎麼來的：auto 照料號算、typed 自己打的、picked 選的檔；按下歸檔才記下來</summary>
        public string how { get; set; } = "auto";

        /// <summary>歸檔不了的原因：路徑框標紅、下面那一行換成原因；沒有是 null</summary>
        public Answer? answer { get; set; }

        /// <summary>上一筆改存到備份的原因與存到哪裡，寫在按鈕左邊；沒有是空字串</summary>
        public string saved { get; set; } = string.Empty;

        /// <summary>最後一筆改存到備份了：視窗留著讓人看到，只剩關閉</summary>
        public bool finished { get; set; }

        /// <summary>按過複製：按鈕換成已複製</summary>
        public bool copied { get; set; }

        /// <summary>同一份再拿一份，動作只換它要換的那幾樣</summary>
        public ManualModel Copy() => (ManualModel)MemberwiseClone();
    }

    /// <summary>等著歸檔的一筆</summary>
    public class PendingItem
    {
        /// <summary>那一筆寫入的編號</summary>
        public int id { get; set; }

        /// <summary>InSpec 寫入的時刻 HH:MI:SS</summary>
        [StringLength(8)]
        public string written_text { get; set; } = string.Empty;

        /// <summary>InSpec 開著的量測程式；不知道是空字串</summary>
        public string program_name { get; set; } = string.Empty;

        /// <summary>一共有幾筆等著歸檔</summary>
        public int pending_count { get; set; }

        /// <summary>照料號算的路徑</summary>
        [StringLength(32767)]
        public string target { get; set; } = string.Empty;

        /// <summary>帶出來的料號</summary>
        public string part { get; set; } = string.Empty;

        /// <summary>InSpec 寫的內容</summary>
        public string export { get; set; } = string.Empty;
    }

    /// <summary>設定這一節綁的那一份</summary>
    public class SetupModel
    {
        /// <summary>每一項設定，照 setting_key 取（例：settings[searchFolder].path）</summary>
        public Dictionary<string, SettingItem> settings { get; set; } = [];

        /// <summary>欄位結構標題旁那一句：已儲存 N 個欄位 · 時:分</summary>
        [StringLength(40)]
        public string field_saved { get; set; } = string.Empty;

        /// <summary>這次打開存過欄位結構：XAML 照它寫 field_saved</summary>
        public bool field_shown { get; set; }

        /// <summary>欄位結構的每一列，照順序（新增還沒存的那一列也在）</summary>
        public List<RowItem> rows { get; set; } = [];

        /// <summary>平台設定的搜尋篩過之後每一項、每一群看不看得到，照設定代碼或群組代碼（例：shown[searchFolder]、shown[paths]）；還沒篩過是空的，XAML 照預設全部看得到；改了哪一項也留著，等下一次換字才重篩</summary>
        public Dictionary<string, bool> shown { get; set; } = [];

        /// <summary>這一次搜到幾項：沒打字是一共幾項，一項都沒搜到是 0；交給平台算「N 項設定」與左邊列不列這支工具</summary>
        public int found { get; set; }

        /// <summary>同一份再拿一份，動作只換它要換的那幾樣</summary>
        public SetupModel Copy() => (SetupModel)MemberwiseClone();
    }

    /// <summary>一項設定</summary>
    public class SettingItem
    {
        /// <summary>哪一項</summary>
        public string setting_key { get; set; } = string.Empty;

        /// <summary>開關類的值（showResult）</summary>
        public bool? enabled { get; set; }

        /// <summary>數字類的值（interval 毫秒）</summary>
        public decimal? number { get; set; }

        /// <summary>路徑類的值；清掉是空字串</summary>
        [StringLength(32767)]
        public string path { get; set; } = string.Empty;

        /// <summary>已儲存 時:分</summary>
        public string saved_text { get; set; } = string.Empty;

        /// <summary>這次打開存過這一項：XAML 照它寫 saved_text</summary>
        public bool saved { get; set; }
    }

    /// <summary>欄位結構的一列：存了之後編號與能不能上下移會換，畫面上那一列跟著換（不重畫整排）</summary>
    public class RowItem : INotifyPropertyChanged
    {
        private int idValue;

        private int? upValue;

        private int? downValue;

        /// <summary>編號或能不能上下移換了</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>這個欄位的編號；還沒存過是 0</summary>
        public int id
        {
            get => idValue;
            set => Set(ref idValue, value);
        }

        /// <summary>第幾欄，也是條碼的第幾段</summary>
        public int position { get; set; }

        /// <summary>欄位名稱；長度照資料表欄位的定義</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>對應的 InSpec 提示文字；長度照資料表欄位的定義</summary>
        [StringLength(255)]
        public string prompt { get; set; } = string.Empty;

        /// <summary>fill（直接填）／confirm（先確認再填）；新增的一列是直接填</summary>
        [StringLength(7)]
        public string mode { get; set; } = "fill";

        /// <summary>量測頁上可否改；新增的一列可以改</summary>
        public bool editable { get; set; } = true;

        /// <summary>上面那一欄的編號；第一欄與還沒存過的新的一列是 null（不能上移）</summary>
        public int? up_id
        {
            get => upValue;
            set => Set(ref upValue, value);
        }

        /// <summary>下面那一欄的編號；最後一欄與還沒存過的新的一列是 null（不能下移）</summary>
        public int? down_id
        {
            get => downValue;
            set => Set(ref downValue, value);
        }

        /// <summary>換了就通知畫面</summary>
        private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>畫面上的值：查 vw_inspec 之前在同一個交易裡交給資料庫（set_config('inspec.ask', …, true)），每一個屬性是 vw_inspec 讀的一個鍵；沒給的是 null，不交（vw_inspec 用預設）</summary>
    public class AskItem
    {
        /// <summary>照編號看的那一次執行或 InSpec 自己寫入（跑完的結果、問過的提示、自動歸檔、改存到備份的原因）；掃到的量測程式指向的那一次 scan</summary>
        public int? id { get; set; }

        /// <summary>歸檔視窗那一筆；0 是等著歸檔的第一筆</summary>
        public int? item { get; set; }

        /// <summary>左邊每一格（照順序）：編號、名稱、值</summary>
        public List<FieldItem>? values { get; set; }

        /// <summary>左邊每一格與條碼怎麼來：空字串照畫面；barcode 照條碼框的字填；fields 條碼跟著每一格；scan 剛掃完</summary>
        public string? mode { get; set; }

        /// <summary>條碼框的字</summary>
        public string? barcode { get; set; }

        /// <summary>畫面上現在擋著（條碼含 _）</summary>
        public bool? blocked { get; set; }

        /// <summary>清單上選中的那一支的編號</summary>
        public int? selected { get; set; }

        /// <summary>要最近執行</summary>
        public bool? recent { get; set; }

        /// <summary>最近執行的搜尋字</summary>
        public string? keyword { get; set; }

        /// <summary>最近執行從哪一天 YYYY-MM-DD；不限是 null</summary>
        [StringLength(10)]
        public string? from { get; set; }

        /// <summary>最近執行到哪一天 YYYY-MM-DD；不限是 null</summary>
        [StringLength(10)]
        public string? to { get; set; }

        /// <summary>InSpec 問的提示文字</summary>
        [StringLength(255)]
        public string? prompt { get; set; }

        /// <summary>要執行的量測程式檔名</summary>
        public string? program { get; set; }

        /// <summary>那一支量測程式原檔的內容</summary>
        public string? text { get; set; }

        /// <summary>InSpec 寫入的檔現在的內容</summary>
        public string? input { get; set; }

        /// <summary>InSpec 的標題列</summary>
        public string? window { get; set; }

        /// <summary>這一次掃到的每一支量測程式</summary>
        public List<ProgramFile>? files { get; set; }

        /// <summary>歸檔視窗還沒按下歸檔的：part 改了料號、pick 選了檔</summary>
        public string? draft { get; set; }

        /// <summary>要 vw_inspec 列出要記的事（deed）：setting、row、flush、move、drop、export、scan、found</summary>
        public string? save { get; set; }

        /// <summary>改的那一項設定（畫面上的值）</summary>
        public SettingItem? setting { get; set; }

        /// <summary>設定頁上每一項現在的值，照設定代碼</summary>
        public Dictionary<string, SettingItem>? settings { get; set; }

        /// <summary>設定頁上欄位結構的每一列（畫面上的先後）</summary>
        public List<RowItem>? rows { get; set; }

        /// <summary>上移或下移的那一欄</summary>
        public int? move { get; set; }

        /// <summary>上移；false 是下移</summary>
        public bool? up { get; set; }

        /// <summary>移除的那一欄</summary>
        public int? drop { get; set; }

        /// <summary>平台設定的搜尋字</summary>
        public string? query { get; set; }

        /// <summary>設定頁上每一項、每一群寫死的字，照設定代碼或群組代碼</summary>
        public IReadOnlyDictionary<string, string>? words { get; set; }

        /// <summary>歸檔視窗的路徑怎麼來的：auto、typed、picked</summary>
        public string? how { get; set; }

        /// <summary>歸檔視窗的路徑框（選檔時是選的檔）</summary>
        [StringLength(32767)]
        public string? target { get; set; }

        /// <summary>歸檔視窗的料號框</summary>
        public string? part { get; set; }
    }

    /// <summary>寫的動作交回畫面的結果</summary>
    public class Answer
    {
        /// <summary>success／error／warning／info，XAML 照它決定字色</summary>
        public string kind { get; set; } = string.Empty;

        /// <summary>寫什麼</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>寫的是哪一筆：執行的那一次、歸檔的那一筆、掃的那一次、存好的欄位；開不了、沒有是 0</summary>
        public int id { get; set; }

        /// <summary>存了哪幾項（設定代碼，欄位結構是 fields），旁邊寫已儲存</summary>
        public List<string> saved { get; set; } = [];
    }

    #endregion
}
