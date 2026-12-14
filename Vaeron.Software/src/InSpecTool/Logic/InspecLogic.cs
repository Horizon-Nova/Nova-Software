using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using HelixStudio.Contract;
using InSpecTool.Core;
using InSpecTool.Store;
using Models.HelixStudio;

namespace InSpecTool.Logic;

/// <summary>InSpecTool 的邏輯：使用者的一個動作一支方法，查、做、寫回依序寫在裡面，最後交回那個畫面綁的整份 Model</summary>
/// <remarks>查與寫交給 InspecStore，已封存的月份交給平台的封存（<see cref="IArchiveReader"/>），自己不碰資料庫、檔案，也不碰畫面。每一列 inspec 是一件發生過的事，這裡只新增；
/// 欄位的先後、前三欄是料號批號壓合、量測程式符不符合、時間與秒數的字、歸檔路徑、備註、量測程式上方那一行、等著歸檔的是哪幾筆，都是 vw_inspec 從這些事算好的，這裡只把列攤成畫面綁的 Model。
/// Model 的屬性名照 vw_inspec 的欄位名，畫面的 {Binding} 照 Model 的屬性名，中間不轉換。
/// 資料庫碰不到的那幾步在這裡：InSpec 的行程、對話框（Windows 呼叫在 Core/Native）。標籤、標題、圖示與顏色是設計圖上固定的樣子，寫在 XAML。</remarks>
/// <param name="store">這支工具唯一碰資料庫與檔案的型別</param>
/// <param name="archive">平台的封存：最近執行的日期範圍涵蓋到已封存的月份時，從它讀</param>
public class InspecLogic(InspecStore store, IArchiveReader archive)
{
    /// <summary>最近執行的日期框收的寫法：年-月-日或年/月/日，月、日可以是一位數</summary>
    private static readonly string[] Days = ["yyyy-M-d", "yyyy/M/d"];

    /// <summary>設定這一節的每一項（照設定代碼，欄位結構是 fields）在哪一群底下：路徑 paths、條碼與結果 barcode、欄位結構 fields；照設計圖的版面</summary>
    private static readonly Dictionary<string, string> Groups = new()
    {
        ["searchFolder"] = "paths",
        ["logFolder"] = "paths",
        ["backupFolder"] = "paths",
        ["interval"] = "barcode",
        ["showResult"] = "barcode",
        ["fields"] = "fields",
    };

    /// <summary>這一次執行在用的那一支 InSpec（開跑時開起來的，或已經開著、接上的那一個）：停止只關它；沒有在跑是 null</summary>
    private Process? running;

    #region 量測

    /// <summary>量測頁顯示出來（第一次打開、切回這支工具）：上次開跑之後平台被關掉、沒有收尾的那幾次記下沒有收尾，InSpec 寫入的檔所在的資料夾要在，再照 vw_inspec 擺一次</summary>
    /// <param name="typed">畫面上現在的那一份（打過的欄位值、最近執行的搜尋與日子留著）；第一次打開是 null，最近執行不限日子</param>
    public MeasureModel Measure(MeasureModel? typed)
    {
        // 還沒收尾的那幾次：正在跑時不會擺這一頁，所以留著的都是上次開跑之後平台被關掉
        store.InsertInspecList([.. store.QueryItems(string.Empty, string.Empty, string.Empty, null, null, null)
            .Where(row => row.type == "open")
            .Select(row => new inspec { type = "lost", ref_id = row.id })]);

        // InSpec 寫入的檔所在的資料夾要在，才看得到它寫入
        var held = store.QueryItem(0, string.Empty).Where(row => row.type == "setting").ToList();
        store.InsertInputFolder($"{held.FirstOrDefault(row => row.setting_key == "inputFile")?.path}".Trim());

        return Page(typed ?? new MeasureModel());
    }

    /// <summary>照 vw_inspec 擺一次量測頁：每一項設定、左邊每一個欄位（打過的值照畫面上的帶回去）、符合料號的量測程式、看的那幾天裡的最近執行（涵蓋到已封存的月份就連封存檔一起讀）、等著歸檔的第一筆</summary>
    /// <remarks>每一個動作做完都走這裡：讀的永遠是這一刻 vw_inspec 的樣子，設定改過的馬上就是新的。最近執行只在它會變的時候重讀（跑完、InSpec 寫入、歸檔、換了搜尋或日子），掃條碼、改欄位不重讀。</remarks>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="recent">重讀最近執行；false 時最近執行照畫面上的那一份</param>
    public MeasureModel Page(MeasureModel typed, bool recent = true)
    {
        // 用哪幾個字找量測程式：第一個欄位（料號）打的字轉大寫，與整理過的（最後一個 - 之後只留開頭的連續字母，AB1-C45 → AB1-C）
        var upper = typed.fields.Take(1).Select(one => one.value.Trim().ToUpperInvariant()).FirstOrDefault() ?? string.Empty;
        var dash = upper.LastIndexOf('-');
        var letters = dash < 0 ? string.Empty : new string(upper[(dash + 1)..].TakeWhile(char.IsLetter).ToArray());
        var normal = letters.Length == 0 ? upper : upper[..(dash + 1)] + letters;
        var tokens = new[] { upper, normal }.Where(one => one.Length > 0).Distinct().ToList();

        // 最近執行的日子：看得懂才拿來篩，空的那一邊不限，看不懂的那一邊不篩（框標紅、寫原因是共用表格做的）
        var start = new[] { typed.from.Trim() }.Where(one => DateOnly.TryParseExact(one, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).Select(one => (DateOnly?)DateOnly.ParseExact(one, Days, CultureInfo.InvariantCulture)).FirstOrDefault();
        var end = new[] { typed.to.Trim() }.Where(one => DateOnly.TryParseExact(one, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).Select(one => (DateOnly?)DateOnly.ParseExact(one, Days, CultureInfo.InvariantCulture)).FirstOrDefault();

        // 日期範圍涵蓋到的封存月份：讀得到的檔讀出來交給資料庫，讀不到的月份交給共用表格照實寫；不重讀最近執行就不讀
        var archived = recent ? archive.Read("inspec", start, end) : null;

        // 這一刻的每一項設定、欄位、符合的量測程式、最近執行與等著歸檔的
        var rows = store.QueryItems(tokens.ElementAtOrDefault(0) ?? string.Empty, tokens.ElementAtOrDefault(1) ?? string.Empty, typed.keyword.Trim(),
            start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), archived);
        var setting = rows.Where(row => row.type == "setting").ToDictionary(row => $"{row.setting_key}");
        var programs = rows.Where(row => row.type == "program")
            .Select(row => new ProgramItem { id = row.id ?? 0, program_name = $"{row.program_name}", path = $"{row.path}", folder = $"{row.folder}", changed_text = $"{row.changed_text}" })
            .ToList();

        var page = typed.Copy();
        page.input_file = $"{setting.GetValueOrDefault("inputFile")?.path}".Trim();
        page.search_folder = $"{setting.GetValueOrDefault("searchFolder")?.path}".Trim();
        page.interval = (double)(setting.GetValueOrDefault("interval")?.number ?? 80);
        page.left_width = (double)(setting.GetValueOrDefault("leftWidth")?.number ?? 380);
        page.recent_layout = $"{setting.GetValueOrDefault("recentLayout")?.value}";
        page.fields = [.. rows.Where(row => row.type == "field").Select(row => new FieldItem
        {
            id = row.id ?? 0,
            name = $"{row.name}",
            prompt = $"{row.prompt}",
            mode = $"{row.mode}",
            editable = row.editable == true,
            value = typed.fields.Where(one => one.id == row.id).Select(one => one.value).FirstOrDefault() ?? string.Empty,
        })];

        // 最近執行的欄：時間、量測程式之後是每一個欄位（照欄位順序，跟著設定增減），共用表格照 path 一格一格往下取值
        page.columns = [.. rows.Where(row => row.type == "field").Select((row, at) => new ColumnItem
        {
            key = $"field{row.id}",
            header = $"{row.name}",
            path = $"values.{string.Concat(Enumerable.Repeat("next.", at))}value",
        })];
        page.programs = programs;
        page.selected = programs.FirstOrDefault(one => one.id == typed.selected?.id) ?? (programs.Count == 1 ? programs[0] : null);
        page.hint = tokens.Count == 0 ? "part" : programs.Count == 0 ? "none" : string.Empty;
        page.tokens_text = string.Join("」或「", tokens);
        page.archive = archived ?? typed.archive;
        page.run_count = archived is null ? typed.run_count : rows.Where(row => row.type == "total").Select(row => row.run_count ?? 0).FirstOrDefault();
        page.recent = archived is null ? typed.recent : [.. rows.Where(row => row.type == "run").Select(row => new RecentItem
        {
            id = row.id ?? 0,
            time_text = $"{row.time_text}",
            program_name = $"{row.program_name}",
            values = (row.field_values ?? []).AsEnumerable().Reverse().Aggregate((ValueCell?)null, (next, one) => new ValueCell { value = one, next = next }),
            seconds_text = $"{row.seconds_text}",
            archive_mark = $"{row.archive_mark}",
            archive_ink = row.archive_ink,
        })];
        page.pending = rows.Where(row => row.type == "pending").Select(row => row.id ?? 0).FirstOrDefault();

        return page;
    }

    /// <summary>條碼停手（條碼解析間隔）後解析（barcode 是條碼框的字）、或改了一個欄位離開那一格（barcode 是 null）：條碼開頭的 | 去掉、含 _ 就擋下（每一欄清空），以 | 分段依序填入每一個欄位，第一欄（料號）整理過；
    /// 改了欄位就是條碼跟著每一格的值；再照 vw_inspec 擺一次（量測程式照新的料號找，只有一支就選好）</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="barcode">條碼框裡的字；改了欄位是 null</param>
    public MeasureModel Fill(MeasureModel typed, string? barcode)
    {
        // 條碼：開頭的 | 去掉，含 _ 就擋下；改了欄位：每一格現在的值
        var text = (barcode ?? string.Empty).Trim().TrimStart('|');
        var blocked = barcode is not null && text.Contains('_');
        string[] parts = barcode is null ? [.. typed.fields.Select(one => one.value)] : blocked || text.Length == 0 ? [] : [.. text.Split('|').Select(one => one.Trim())];
        var given = typed.fields.Select((one, at) => at < parts.Length ? parts[at] : string.Empty).ToList();

        // 掃進來的第一欄（料號）換成整理過的：轉大寫，最後一個 - 之後只留開頭的連續字母
        var values = given.Select((one, at) =>
        {
            var upper = one.ToUpperInvariant();
            var dash = upper.LastIndexOf('-');
            var letters = dash < 0 ? string.Empty : new string(upper[(dash + 1)..].TakeWhile(char.IsLetter).ToArray());
            return barcode is not null && at == 0 && one.Length > 0 ? (letters.Length == 0 ? upper : upper[..(dash + 1)] + letters) : one;
        }).ToList();

        // 條碼跟著欄位：每一格的值依序以 | 接起來，後面沒填的不補 |，全空就是空的
        var joined = string.Join("|", values.Select(one => one.Trim())).TrimEnd('|');
        var filled = typed.Copy();
        filled.barcode = barcode ?? (joined.Length == 0 ? string.Empty : $"|{joined}");
        filled.blocked = blocked;
        filled.selected = null;
        filled.fields = [.. typed.fields.Select((one, at) => one.With(values[at]))];

        // 改了欄位：欄位格子就是畫面上那幾格，不重畫，點下一格一次就進得去
        var page = Page(filled, false);
        page.fields = barcode is null ? typed.fields : page.fields;

        return page;
    }

    /// <summary>清除：條碼與每一個欄位都清空，再照 vw_inspec 擺一次</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Clear(MeasureModel typed) =>
        Fill(typed, string.Empty);

    /// <summary>開始重新查找（打開量測頁、改了設定時也掃一次）：清單先寫查找中、不能再按重新查找</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Scanning(MeasureModel typed)
    {
        var scanning = typed.Copy();
        scanning.scanning = true;
        scanning.programs = [];

        return scanning;
    }

    /// <summary>重新查找：在背景掃搜尋資料夾，記下這一次掃到的新的或改過的量測程式與不見的，再照 vw_inspec 擺一次（照欄位現在的值找，只有一支就選好）</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public async Task<MeasureModel> Scan(MeasureModel typed)
    {
        // 搜尋資料夾照這一刻的設定（設定頁剛改過也是新的）
        var folder = store.QueryItem(0, string.Empty).Where(row => row.type == "setting" && row.setting_key == "searchFolder").Select(row => $"{row.path}".Trim()).FirstOrDefault() ?? string.Empty;

        // 在背景掃，畫面不卡
        var found = await Task.Run(() => store.ReadProgramList(folder));

        // 掃了一次：整份交給資料庫，由它只記新的或改過的、不見的記下不見了
        store.InsertScanList(folder, found);

        var done = typed.Copy();
        done.scanning = false;
        done.selected = null;

        return Page(done);
    }

    /// <summary>最近執行那張表的工具列換了搜尋或日子（打字、從日曆選了日子、清除搜尋），或封存資料夾連不到時按了重試：照它們再擺一次（封存也重讀）</summary>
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

        return Page(asked);
    }

    /// <summary>拖完中間的分隔、調了最近執行那張表：記下這一項改成什麼（下次打開照這樣），再照 vw_inspec 擺一次</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    /// <param name="key">leftWidth（量測頁左欄寬）／recentLayout（最近執行那張表的版面）</param>
    /// <param name="number">新的數字；不是數字是 null</param>
    /// <param name="value">新的文字；不是文字是 null</param>
    public MeasureModel Remember(MeasureModel typed, string key, decimal? number, string? value)
    {
        store.InsertInspecList([new inspec { type = "setting", setting_key = key, number = number, value = value }]);

        return Page(typed, false);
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

    /// <summary>確認填入了：確認視窗拿掉</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Asked(MeasureModel typed)
    {
        var asked = typed.Copy();
        asked.confirm = null;

        return asked;
    }

    /// <summary>執行量測（選中那一支的「執行」、點兩下、在清單上按 Enter）：先確認直接填的欄位都有值，記一次執行，開副本、自動填提示，InSpec 跑完讀回結果才歸檔；按了停止就不歸檔；
    /// 再照 vw_inspec 擺一次，清單上方寫這一次的結果，照要不要蓋上來給這一次的結果</summary>
    /// <param name="typed">按下執行那一刻畫面上的那一份</param>
    /// <param name="program">選的那一支量測程式</param>
    /// <param name="confirm">「先確認再填」時問操作員：欄位名稱、提示文字、條碼帶出來的值 → 確認後的值；按了停止是 null</param>
    public async Task<MeasureModel> Run(MeasureModel typed, ProgramItem program, Func<string, string, string, string?> confirm)
    {
        var fields = typed.fields;
        var after = typed.Copy();
        after.running = false;

        // 開不了的原因：先說「直接填」卻空著的欄位，再說程式檔不在或是空程式
        var content = store.ReadText(program.path) ?? string.Empty;
        var missing = fields.Where(one => one.mode == "fill" && one.value.Trim().Length == 0).Select(one => one.name).ToList();
        var faults = new[]
            {
                (Fault: missing.Count > 0, Text: $"請先填好 {string.Join("、", missing)}"),
                (Fault: content.Length <= 2, Text: $"「{program.program_name}」不存在或是空的程式"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 開不了就把原因蓋在整頁上
        if (faults.Count > 0)
        {
            after.result = new RunItem { shown = true, title = faults[0] };

            return Page(after, false);
        }

        // InSpec 寫進去、還沒記下來的先記下來，開跑清空那個檔時它才不會不見
        Receive(typed, null);

        // 記一次執行：這一次的欄位值另存一份，跑的途中改欄位不影響這一次
        var snapshot = fields.Select(one => one.value.Trim()).ToList();
        var run = new inspec
        {
            type = "run",
            path = program.path,
            fields = JsonSerializer.Serialize(fields.Select((one, at) => (one.name, Value: snapshot[at])).Aggregate(new Dictionary<string, string>(), (all, one) => { all[one.name] = one.Value; return all; })),
        };
        store.InsertInspecList([run]);

        // 執行副本放在 InSpec 寫入的檔旁邊（vw_inspec 取好名字）：自動匯出指到那個檔（跟操作員自己跑同一個出口）、打開、分隔、Unicode、CRLF；原檔不動
        var copy = store.QueryItem(run.id, string.Empty).Where(row => row.type == "run").Select(row => $"{row.copy_path}").First();
        var lines = Regex.Replace(content, "\r?\n", "\r\n");
        var pointed = Regex.Replace(lines, "\\(AutoExpFile \"[^\"]*\"\\)", $"(AutoExpFile \"{typed.input_file}\")");
        var enabled = Regex.Replace(pointed, "\\(AutoExpFileInf \\(\\(Enab \\d\\)", "(AutoExpFileInf ((Enab 1)");
        var separated = Regex.Replace(enabled, "(\\(AutoExpFileInf \\(\\(Enab 1\\) \\(ReTm \\d\\) \\(Conf \\d\\) \\(FrmInf \\(\\()RunSep \\d\\)", "$1RunSep 1)");
        var prepared = Regex.Replace(separated, "(\\(AutoExpFileInf \\(\\(Enab 1\\) \\(ReTm \\d\\) \\(Conf \\d\\) \\(FrmInf \\(\\(RunSep \\d\\) )\\(Unicode \\d\\)", "$1(Unicode 1)");
        store.InsertCopy(copy, prepared, typed.input_file);

        // InSpec 裝在哪裡：讀它自己的安裝資訊，不寫死；找不到就記下沒有執行
        var home = Native.InstallFolder("InSpec", "iscmd.exe");
        store.InsertInspecList([.. new[] { new inspec { type = "absent", ref_id = run.id } }.Where(_ => home.Length == 0)]);

        if (home.Length > 0)
        {
            // InSpec 沒開就開起來，等它能接受操作（Windows 通知，不輪詢）
            var inspec = Process.GetProcessesByName("InSpec").FirstOrDefault()
                         ?? Process.Start(new ProcessStartInfo(Path.Combine(home, "InSpec.exe")) { UseShellExecute = true, WorkingDirectory = home })!;

            // 記住這一次在用的就是它：iscmd 交給它跑、對話框只聽它、等它結束，按了停止也只關它
            running = inspec;
            await Task.Run(() => inspec.WaitForInputIdle(60000));

            // 等 InSpec 開起來的時候按了停止：不再開跑
            var halted = store.QueryItem(run.id, string.Empty).Any(row => row.type == "run" && row.stopped == true);

            // InSpec 有對話框出現就通知：提示文字跟哪一個欄位的提示相同（不分大小寫）就填那一欄這一次的值，其他對話框記下它說什麼
            var handled = new HashSet<IntPtr>();
            var seen = new List<inspec>();
            Native.WinEventProc shown = (hook, kind, hwnd, idObject, idChild, thread, time) =>
            {
                if (idObject != 0 || hwnd == IntPtr.Zero || Native.ClassOf(hwnd) != "#32770" || !handled.Add(hwnd)) return;

                // 不是提示（沒有提示文字 1278）：多半是錯誤或警告，記下它說什麼
                var label = Native.GetDlgItem(hwnd, 1278);
                var words = label == IntPtr.Zero ? string.Join(" ", Native.Words(hwnd).Where(one => one.Length > 0)) : string.Empty;
                seen.AddRange(new[] { new inspec { type = "alert", ref_id = run.id, message = words } }.Where(_ => words.Length > 0));
                if (label == IntPtr.Zero) return;

                // 提示文字相同的那一欄，與它這一次的值；「先確認再填」先讓操作員看一次、可以改；確認的時候按了停止就不填
                var ask = Native.TextOf(label).Trim();
                var field = store.QueryItem(0, ask).Where(row => row.type == "field").Select(row => (Name: $"{row.name}", Mode: $"{row.mode}", At: (row.position ?? 0) - 1)).FirstOrDefault();
                var given = field.Name is null ? string.Empty : snapshot.ElementAtOrDefault(field.At) ?? string.Empty;
                var value = field.Mode == "confirm" && given.Length > 0 ? confirm(field.Name!, ask, given) : given;
                if (value is null) return;

                // 有值才填；問了什麼、填了什麼都記下來
                new[] { value }.Where(one => one.Length > 0).ToList().ForEach(one => Native.Answer(hwnd, one));
                seen.Add(new inspec { type = "prompt", ref_id = run.id, prompt = ask, value = value });
            };
            var hooks = new[] { Native.ObjectShow, Native.DialogStart }
                .Where(_ => !halted)
                .Select(kind => Native.SetWinEventHook(kind, kind, IntPtr.Zero, shown, (uint)inspec.Id, 0, 0))
                .ToList();

            // iscmd /run 不加 /nowait：它結束就是 InSpec 跑完；InSpec 在跑完之前就不見了（按了停止、被關掉或當掉），iscmd 會一直等，這時結束它。兩個都等 Windows 的結束通知
            var ended = new TaskCompletionSource<bool>();
            var go = new Process
            {
                StartInfo = new ProcessStartInfo(Path.Combine(home, "iscmd.exe"), $"/run \"{copy}\"") { UseShellExecute = false, CreateNoWindow = true },
                EnableRaisingEvents = true,
            };
            go.Exited += (_, _) => ended.TrySetResult(true);
            inspec.EnableRaisingEvents = true;
            inspec.Exited += (_, _) => ended.TrySetResult(false);
            new[] { go }.Where(_ => !halted).ToList().ForEach(one => one.Start());
            new[] { inspec }.Where(one => halted || one.HasExited).ToList().ForEach(_ => ended.TrySetResult(false));
            var finished = await ended.Task;
            new[] { go }.Where(one => !halted && !finished && !one.HasExited).ToList().ForEach(one => one.Kill());

            hooks.Where(one => one != IntPtr.Zero).ToList().ForEach(one => Native.UnhookWinEvent(one));
            GC.KeepAlive(shown);
            running = null;

            // 問過的每一個提示、跳出的訊息，與跑完或中途不見
            store.InsertInspecList([.. seen, new inspec { type = finished ? "finish" : "abort", ref_id = run.id, exit_code = finished ? go.ExitCode : null }]);
        }

        // InSpec 寫出的這一次結果讀回來，記在這一次底下
        Receive(typed, run.id);

        // 自動歸檔：vw_inspec 照料號、批號、壓合算好可以寫的檔（主要的在前、備份在後），寫進第一個找得到的，記下寫到哪裡；都找不到也記下來；按了停止不歸檔
        var done = store.QueryItem(run.id, string.Empty).Where(row => row.type == "run" && row.write_id is not null && row.stopped != true).ToList();
        var targets = done.SelectMany(row => row.targets ?? []).ToList();
        var written = targets.Count > 0 ? store.InsertArchive(targets, done.Select(row => $"{row.export}").First()) : null;
        store.InsertInspecList([.. done
            .Where(_ => targets.Count > 0)
            .Select(row => new inspec { type = written is null ? "miss" : "archive", ref_id = row.write_id, path = written })]);

        // 這一次的結果：清單上方那一行，與要不要蓋上來（按了停止不蓋；沒歸檔一定蓋，歸檔了照「跑完顯示結果」）、問過的每一個提示
        var rows = store.QueryItem(run.id, string.Empty);
        var outcome = rows.Where(row => row.type == "run").First();
        after.status = new StatusItem { archived = outcome.archived == true, status_text = $"{outcome.status_text}" };
        after.result = new[] { outcome }
            .Where(row => row.shown == true)
            .Select(row => new RunItem
            {
                ran = true,
                shown = true,
                archived = row.archived == true,
                title = $"{row.title}",
                elapsed_text = $"{row.elapsed_text}",
                archive_text = $"{row.archive_text}",
                started_text = $"{row.started_text}",
                note = row.note,
                aborted = row.aborted == true,
                prompts = [.. rows.Where(one => one.type == "prompt").Select(one => new PromptItem { name = $"{one.name}", value_text = $"{one.value_text}" })],
            })
            .FirstOrDefault();

        return Page(after);
    }

    /// <summary>停止（執行中那一列的「停止」、確認視窗的「停止」）：還沒收尾的那一次記下按了停止（不歸檔），關掉這一次執行在用的那一支 InSpec（這台電腦上其他的 InSpec 不動）；確認視窗拿掉。執行那一支看到它不見就收尾</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Stop(MeasureModel typed)
    {
        // 記下按了停止：還沒收尾的每一次
        store.InsertInspecList([.. store.QueryItems(string.Empty, string.Empty, string.Empty, null, null, null)
            .Where(row => row.type == "open")
            .Select(row => new inspec { type = "stop", ref_id = row.id })]);

        // 關掉這一次執行在用的那一支 InSpec：開跑時記住的那一個行程（不照名稱找，別的 InSpec 不會被關）；已經結束了就不用關
        new[] { running }.OfType<Process>().Where(one => !one.HasExited).ToList().ForEach(one => one.Kill());

        var stopped = typed.Copy();
        stopped.confirm = null;

        return stopped;
    }

    /// <summary>關掉這次的結果</summary>
    /// <param name="typed">畫面上現在的那一份</param>
    public MeasureModel Close(MeasureModel typed)
    {
        var closed = typed.Copy();
        closed.result = null;

        return Page(closed, false);
    }

    /// <summary>InSpec 寫入了（操作員自己用 InSpec 跑、平台關著時寫的，或 InSpecTool 跑完）：每一筆記成一件寫入，清空那個檔，再照 vw_inspec 擺一次（等著歸檔的第一筆在 pending）</summary>
    /// <remarks>程式的自動匯出有開分隔時，InSpec 每跑一次前後各寫一行 :BEGIN、:END；照這兩行切成一次一筆，沒有就整段當一筆。
    /// 每一筆的欄位值（內容裡的回答、開跑時的值、寫入當下左邊填的值）與它屬於哪一次執行，由 vw_inspec 算。</remarks>
    /// <param name="typed">畫面上現在的那一份（InSpec 寫入的檔、左邊每一格的值）</param>
    /// <param name="runId">InSpecTool 跑完讀回來的那一次；InSpec 自己寫入是 null</param>
    public MeasureModel Receive(MeasureModel typed, int? runId)
    {
        // InSpec 寫入的檔現在的內容；還不在或還是空的就沒有
        var input = store.ReadInput(typed.input_file);

        // InSpec 開著的量測程式：標題列「InSpec 視窗版 - 檔名」第一個「 - 」之後就是檔名（檔名自己也可能有「 - 」）
        var title = Process.GetProcessesByName("InSpec").Select(one => one.MainWindowTitle).FirstOrDefault(one => one.Length > 0) ?? string.Empty;
        var name = title.Contains(" - ") ? title[(title.IndexOf(" - ", StringComparison.Ordinal) + 3)..].Trim() : string.Empty;

        // 切成一次一筆
        var marked = Regex.Matches(input.Content, @"^:BEGIN\r?\n(.*?)^:END\r?$", RegexOptions.Singleline | RegexOptions.Multiline).Select(one => one.Groups[1].Value).ToList();
        // 有一筆寫了 :BEGIN 還沒寫 :END（InSpec 還在寫）就等它寫完的那一次通知
        var writing = Regex.Matches(input.Content, "^:BEGIN\r?$", RegexOptions.Multiline).Count > marked.Count;
        List<string> blocks = input.Content.Trim().Length == 0 || writing ? [] : marked.Count > 0 ? marked : [input.Content];

        // 每一筆記成一件寫入，帶著寫入當下左邊每一格的值；記下來再清空那個檔，之後 InSpec 再寫、視窗或平台被關，這些都還在
        var values = JsonSerializer.Serialize(typed.fields.Aggregate(new Dictionary<string, string>(), (all, one) => { all[one.name] = one.value.Trim(); return all; }));
        store.InsertInspecList([.. blocks.Select(block => new inspec { type = "write", ref_id = runId, title = name.Length > 0 ? name : null, export = block, fields = values, file_at = input.At })]);
        new[] { typed.input_file }.Where(_ => blocks.Count > 0).ToList().ForEach(store.InsertBlankInput);

        return Page(typed);
    }

    #endregion

    #region 歸檔視窗

    /// <summary>打開歸檔視窗、InSpec 又寫入了、歸檔了或不歸檔換下一筆：等著歸檔的第一筆（先寫入的在前）；換了一筆就換成它的路徑與料號，同一筆留著畫面上打的；沒有了 item 是 null</summary>
    /// <param name="typed">歸檔視窗上現在的那一份；剛打開、換下一筆是 null</param>
    public ManualModel Pending(ManualModel? typed)
    {
        var item = store.QueryItems(string.Empty, string.Empty, string.Empty, null, null, null)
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
        var id = typed.item?.id ?? 0;
        var draft = store.QueryItem(id, string.Empty, new inspec { type = "part", ref_id = id, value = typed.part.Trim() })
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
        var id = typed.item?.id ?? 0;
        var draft = store.QueryItem(id, string.Empty, new inspec { type = "pick", ref_id = id, path = file })
            .Where(row => row.type == "pending")
            .FirstOrDefault();
        var picked = typed.Copy();
        picked.how = "picked";
        picked.answer = null;
        picked.target = draft is null ? file : $"{draft.target}";
        picked.part = draft is null ? typed.part : $"{draft.part}";

        return picked;
    }

    /// <summary>歸檔到路徑（按鈕、在路徑或料號框按 Enter）：先記下操作員確認的事（選了哪一個檔或自己打的路徑、確認的料號），再附加到路徑那個檔，那個檔所在的磁碟或網路資料夾找不到、或有一層超過 255 字，
    /// 就改存到備份輸出路徑底下同樣的相對路徑；記下寫到哪裡。寫不成回原因、留在這一筆；寫成了換下一筆，改存到備份的原因與存到哪裡寫出來，沒有下一筆時視窗留著讓人看到</summary>
    /// <param name="typed">歸檔視窗上現在的那一份（路徑、料號框裡的字與路徑怎麼來的）</param>
    public ManualModel Export(ManualModel typed)
    {
        var id = typed.item?.id ?? 0;

        // 操作員確認的事：選了檔或自己打了路徑，與確認的料號
        store.InsertInspecList([.. new[]
            {
                new inspec { type = "pick", ref_id = id, path = typed.target.Trim() },
                new inspec { type = "path", ref_id = id, path = typed.target.Trim() },
            }
            .Where(one => (one.type == "pick" && typed.how == "picked") || (one.type == "path" && typed.how == "typed")),
            new inspec { type = "part", ref_id = id, value = typed.part.Trim() }]);

        // 那一筆與 vw_inspec 算好可以寫的檔
        var held = store.QueryItem(id, string.Empty).Where(row => row.type == "pending").ToList();
        var targets = held.SelectMany(row => row.targets ?? []).ToList();

        // 寫進第一個找得到的，記下寫到哪裡；都找不到也記下來
        var written = targets.Count > 0 ? store.InsertArchive(targets, held.Select(row => $"{row.export}").First()) : null;
        store.InsertInspecList([.. held
            .Where(_ => targets.Count > 0)
            .Select(_ => new inspec { type = written is null ? "miss" : "archive", ref_id = id, path = written })]);

        // 寫不成：原因（vw_inspec 寫好的）放在這一筆上
        var fault = store.QueryItem(id, string.Empty).Where(row => row.type == "pending").Select(row => $"{row.fault}").FirstOrDefault() ?? string.Empty;
        var failed = typed.Copy();
        failed.answer = new Answer { kind = "error", message = fault };

        // 寫成了：改存到備份的原因與存到哪裡、現在還有幾筆等著歸檔（vw_inspec 寫好的）；有下一筆就換它，沒有了而且改存到備份，視窗留著、只剩關閉，標題下那一行寫待歸檔 0 筆
        var after = store.QueryItem(id, string.Empty).Where(row => row.type == "run").Select(row => (Saved: $"{row.saved_note}", Count: row.pending_count ?? 0)).FirstOrDefault();
        var saved = after.Saved ?? string.Empty;
        var next = Pending(null);
        next.saved = saved;
        var stay = typed.Copy();
        stay.item = new[] { typed.item }.OfType<PendingItem>()
            .Select(one => new PendingItem { id = one.id, written_text = one.written_text, program_name = one.program_name, pending_count = after.Count, target = one.target, part = one.part, export = one.export })
            .FirstOrDefault();
        stay.answer = null;
        stay.saved = saved;
        stay.finished = true;

        return written is null ? failed : next.item is null && saved.Length > 0 ? stay : next;
    }

    /// <summary>複製內容：按鈕換成「已複製」，之後不會自己換回來</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public ManualModel Copied(ManualModel typed)
    {
        var copied = typed.Copy();
        copied.copied = true;

        return copied;
    }

    /// <summary>不歸檔：這一筆記下操作員不歸檔（留在最近執行裡，沒有歸檔），有下一筆就換下一筆，沒有 item 是 null</summary>
    /// <param name="typed">歸檔視窗上現在的那一份</param>
    public ManualModel Skip(ManualModel typed)
    {
        store.InsertInspecList([.. new[] { typed.item }.OfType<PendingItem>().Select(one => new inspec { type = "skip", ref_id = one.id })]);

        return Pending(null);
    }

    #endregion

    #region 設定

    /// <summary>設定這一節顯示出來：照 vw_inspec 擺一次每一項設定現在的值與欄位結構的每一列；這次打開還沒存過，每一列旁邊不寫已儲存</summary>
    public SetupModel Setup()
    {
        var rows = store.QueryItem(0, string.Empty);

        return new SetupModel
        {
            settings = rows.Where(row => row.type == "setting").ToDictionary(
                row => $"{row.setting_key}",
                row => new SettingItem { setting_key = $"{row.setting_key}", enabled = row.enabled, number = row.number, path = $"{row.path}", saved_text = $"{row.saved_text}" }),
            field_saved = rows.Where(row => row.type == "field").Select(row => $"{row.field_saved}").FirstOrDefault() ?? string.Empty,
            rows = [.. rows
                .Where(row => row.type == "field")
                .Select(row => new RowItem { id = row.id ?? 0, position = row.position ?? 0, name = $"{row.name}", prompt = $"{row.prompt}", mode = $"{row.mode}", editable = row.editable == true, up_id = row.up_id, down_id = row.down_id })],
        };
    }

    /// <summary>平台設定的搜尋字換了（點進這一節、打字、清除搜尋）：跟平台那幾項一樣不分大小寫，每一項的名稱、說明、所在那一群的標題、現在的值有一個含這個字就算搜到；
    /// 只留搜到的那幾項（那一群一項都沒留就連標題收起來），一項都沒搜到或沒打字就整頁留著；記下搜到幾項（沒打字是一共幾項）交回平台</summary>
    /// <remarks>名稱、說明、群組標題是設計圖上固定的字，寫在 XAML（vw_inspec 沒有這些字），由畫面交進來；現在的值照這一份（vw_inspec 擺的值，路徑框裡還沒離開的字也算）。</remarks>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="query">平台交來的搜尋字；空字串是不篩</param>
    /// <param name="words">畫面上每一項與每一群寫死的字，照設定代碼或群組代碼（例：searchFolder、paths）</param>
    public SetupModel Find(SetupModel typed, string query, IReadOnlyDictionary<string, string> words)
    {
        // 每一項比對的字：這一項與它那一群寫死的字，加上現在的值（路徑、條碼解析間隔、每一個欄位的名稱與提示）
        var word = query.Trim().ToLower();
        var texts = Groups.ToDictionary(
            one => one.Key,
            one => string.Join(" ",
                words.GetValueOrDefault(one.Key) ?? string.Empty,
                words.GetValueOrDefault(one.Value) ?? string.Empty,
                typed.settings.GetValueOrDefault(one.Key)?.path ?? string.Empty,
                $"{typed.settings.GetValueOrDefault(one.Key)?.number}",
                one.Key == "fields" ? string.Join(" ", typed.rows.Select(row => $"{row.name} {row.prompt}")) : string.Empty).ToLower());

        // 搜到的那幾項；一項都沒搜到（或沒打字）就整頁留著
        var found = Groups.Keys.Where(key => word.Length > 0 && texts[key].Contains(word)).ToList();
        var kept = found.Count > 0 ? found : [.. Groups.Keys];

        // 每一項、每一群看不看得到；搜到幾項
        var filtered = typed.Copy();
        filtered.shown = Groups.Keys.Concat(Groups.Values).Distinct().ToDictionary(key => key, key => kept.Contains(key) || kept.Any(one => Groups[one] == key));
        filtered.found = word.Length == 0 ? Groups.Count : found.Count;

        return filtered;
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>改一項設定（路徑框離開、選了資料夾、選了條碼解析間隔、勾跑完顯示結果）：記下這一項改成畫面上的值，再照 vw_inspec 擺一次；這一項旁邊寫已儲存</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="key">哪一項</param>
    /// <param name="picked">從選資料夾視窗選的路徑；沒有選是 null，照畫面上的值</param>
    public SetupModel Change(SetupModel typed, string key, string? picked)
    {
        // 畫面上這一項的值（路徑、間隔或開關），與存著的值
        var now = typed.settings.GetValueOrDefault(key) ?? new SettingItem();
        var path = (picked ?? now.path).Trim();
        var held = store.QueryItem(0, string.Empty).Where(row => row.type == "setting" && row.setting_key == key).ToList();

        // 跟存著的不一樣才存
        var writes = new[]
            {
                new inspec
                {
                    type = "setting",
                    setting_key = key,
                    enabled = now.enabled,
                    number = now.number,
                    path = path.Length == 0 ? null : path,
                },
            }
            .Where(one => !held.Any(row => $"{row.path}".Trim() == path && row.enabled == one.enabled && row.number == one.number))
            .ToList();
        store.InsertInspecList(writes);

        // 照 vw_inspec 再擺一次：這次打開存過的那幾項旁邊寫已儲存，欄位結構的每一列還是畫面上那幾列
        var changed = Setup();
        changed.settings.Values.ToList().ForEach(one => one.saved = (one.setting_key == key && writes.Count > 0) || typed.settings.GetValueOrDefault(one.setting_key)?.saved == true);
        changed.field_shown = typed.field_shown;
        changed.rows = typed.rows;
        changed.shown = typed.shown;
        changed.found = typed.found;

        return changed;
    }

    /// <summary>新增一個欄位：最下面多一列（還沒存，填了名稱離開才存）</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public SetupModel Add(SetupModel typed)
    {
        var added = typed.Copy();
        added.rows = [.. typed.rows, new RowItem { position = typed.rows.Count + 1 }];

        return added;
    }

    /// <summary>改了一個欄位（名稱、提示離開那一格，切了量測頁可改，換了填法）：整個欄位寫下來；新的排在最後，寫進去就有編號、上下移跟著 vw_inspec；名稱清空就是移除；再照 vw_inspec 擺一次，欄位結構旁邊寫已儲存</summary>
    /// <remarks>欄位結構的每一列還是畫面上那幾列（不重畫，按 Tab 到下一格不會掉），只把 vw_inspec 給的編號與能不能上下移換上去。</remarks>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="row">改了的那一列</param>
    public SetupModel Save(SetupModel typed, RowItem row)
    {
        // 那一欄現在的樣子（新的一欄讀到每一欄，取排在最後要存的先後）
        var held = store.QueryItem(row.id, string.Empty).Where(one => one.type == "field").ToList();
        var name = row.name.Trim();

        // 名稱有字就寫下整個欄位；名稱清空、而且已經存過，就是移除
        var writes = new[]
            {
                new inspec
                {
                    type = "field",
                    ref_id = row.id == 0 ? null : row.id,
                    name = name,
                    prompt = row.prompt.Trim(),
                    mode = row.mode,
                    editable = row.editable,
                    sort = held.Select(one => row.id == 0 ? one.next_sort : one.sort).FirstOrDefault() ?? 1,
                },
            }
            .Where(_ => name.Length > 0)
            .Concat(new[] { new inspec { type = "drop", ref_id = row.id } }.Where(_ => name.Length == 0 && row.id != 0))
            .ToList();
        store.InsertInspecList(writes);

        // 寫進去的那一欄的編號記回那一列；移除了就是還沒存過的新的一列；每一列能不能上下移照 vw_inspec
        row.id = writes.Where(one => one.type == "field").Select(one => one.ref_id ?? one.id).FirstOrDefault();
        var saved = Setup();
        typed.rows.ForEach(one =>
        {
            var now = saved.rows.FirstOrDefault(each => each.id == one.id && one.id != 0);
            one.up_id = now?.up_id;
            one.down_id = now?.down_id;
        });
        saved.settings.Values.ToList().ForEach(one => one.saved = typed.settings.GetValueOrDefault(one.setting_key)?.saved == true);
        saved.field_shown = typed.field_shown || writes.Count > 0;
        saved.rows = typed.rows;
        saved.shown = typed.shown;
        saved.found = typed.found;

        return saved;
    }

    /// <summary>上移或下移一個欄位：跟上面（或下面）那一欄換先後，兩欄都整個寫下來；條碼分段的順序跟著換；再照 vw_inspec 擺一次，欄位結構旁邊寫已儲存</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="id">那一欄的編號</param>
    /// <param name="up">上移；false 是下移</param>
    public SetupModel Move(SetupModel typed, int id, bool up)
    {
        // 那一欄與它旁邊那一欄（vw_inspec 認好的）
        var held = store.QueryItem(id, string.Empty).Where(row => row.type == "field").ToList();
        var other = held.Select(row => up ? row.up_id : row.down_id).FirstOrDefault() ?? 0;
        var near = store.QueryItem(other, string.Empty).Where(row => row.type == "field" && other != 0).ToList();

        // 兩欄互換先後
        store.InsertInspecList([.. held.Concat(near).Where(_ => near.Count > 0).Select(row => new inspec
        {
            type = "field",
            ref_id = row.id,
            name = row.name,
            prompt = row.prompt,
            mode = row.mode,
            editable = row.editable,
            sort = (row.id == id ? near : held).Select(one => one.sort).First(),
        })]);

        var moved = Setup();
        moved.settings.Values.ToList().ForEach(one => one.saved = typed.settings.GetValueOrDefault(one.setting_key)?.saved == true);
        moved.field_shown = typed.field_shown || near.Count > 0;
        moved.shown = typed.shown;
        moved.found = typed.found;

        return moved;
    }

    /// <summary>移除一個欄位：記下移除；條碼分段的順序跟著往前補；再照 vw_inspec 擺一次，欄位結構旁邊寫已儲存</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    /// <param name="id">那一欄的編號</param>
    public SetupModel Drop(SetupModel typed, int id)
    {
        store.InsertInspecList([.. new[] { new inspec { type = "drop", ref_id = id } }.Where(_ => id != 0)]);

        var dropped = Setup();
        dropped.settings.Values.ToList().ForEach(one => one.saved = typed.settings.GetValueOrDefault(one.setting_key)?.saved == true);
        dropped.field_shown = true;
        dropped.shown = typed.shown;
        dropped.found = typed.found;

        return dropped;
    }

    /// <summary>時間到自動鎖定（或按了鎖定）之前：路徑框裡還沒離開的字、欄位名稱與提示還沒存的，照離開那一格時一樣存起來，再照 vw_inspec 擺一次</summary>
    /// <param name="typed">設定這一節現在的那一份</param>
    public SetupModel Flush(SetupModel typed)
    {
        // 這一刻 vw_inspec 的設定與欄位
        var rows = store.QueryItem(0, string.Empty);
        var settings = rows.Where(row => row.type == "setting").ToDictionary(row => $"{row.setting_key}");
        var fields = rows.Where(row => row.type == "field").ToList();

        // 路徑：畫面上的跟存著的不一樣
        var paths = new[] { "searchFolder", "logFolder", "backupFolder" }
            .Where(key => typed.settings.GetValueOrDefault(key)?.path.Trim() is { } path && path != $"{settings.GetValueOrDefault(key)?.path}".Trim())
            .Select(key => new inspec { type = "setting", setting_key = key, path = typed.settings[key].path.Trim().Length == 0 ? null : typed.settings[key].path.Trim() })
            .ToList();

        // 欄位：名稱或提示跟存著的不一樣（新的一列有名稱才算），名稱清空的是移除
        var next = fields.Select(row => row.next_sort).FirstOrDefault() ?? 1;
        var edited = typed.rows
            .Where(one => one.id == 0
                ? one.name.Trim().Length > 0
                : fields.Any(row => row.id == one.id && (row.name != one.name.Trim() || row.prompt != one.prompt.Trim())))
            .Select((one, at) => one.name.Trim().Length == 0
                ? new inspec { type = "drop", ref_id = one.id }
                : new inspec
                {
                    type = "field",
                    ref_id = one.id == 0 ? null : one.id,
                    name = one.name.Trim(),
                    prompt = one.prompt.Trim(),
                    mode = one.mode,
                    editable = one.editable,
                    sort = one.id == 0 ? next + at : fields.Where(row => row.id == one.id).Select(row => row.sort).First(),
                })
            .ToList();
        store.InsertInspecList([.. paths, .. edited]);

        var flushed = Setup();
        flushed.settings.Values.ToList().ForEach(one => one.saved = typed.settings.GetValueOrDefault(one.setting_key)?.saved == true || paths.Any(each => each.setting_key == one.setting_key));
        flushed.field_shown = typed.field_shown || edited.Count > 0;
        flushed.shown = typed.shown;
        flushed.found = typed.found;

        return flushed;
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

        /// <summary>條碼含不允許的字元，擋下：XAML 照它在條碼下面寫原因</summary>
        public bool blocked { get; set; }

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

    /// <summary>寫入動作回的那一句</summary>
    public class Answer
    {
        /// <summary>success／error／warning／info，XAML 照它決定字色</summary>
        public string kind { get; set; } = string.Empty;

        /// <summary>寫什麼</summary>
        public string message { get; set; } = string.Empty;
    }

    #endregion
}
