using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using HelixStudio.Store;
using Models.HelixStudio;

namespace HelixStudio.Logic;

/// <summary>工具目錄這個主題的邏輯：使用者對工具的每一個動作一支方法（外框、側欄、指令面板、開工具、啟用、匯入、移除、自動啟動），查、驗、寫回依序寫在裡面</summary>
/// <remarks>
/// 查與寫交給 CatalogStore，自己不碰資料庫、檔案與 Windows。過濾、計數、先後、版本與日期的字、開不開得了都是 vw_catalog 算好的，
/// 這裡只把列攤成畫面要的形狀，照 Store 回的事實說出配不配得上、匯不匯得進來，算出要寫回去的那幾列。畫面上固定的字、圖示、顏色寫在 XAML。
/// </remarks>
public class CatalogLogic(CatalogStore store)
{
    #region 外框

    /// <summary>平台的外框（打開平台、換一頁、蓋上或收起一層、工具被改過、讀不到資料、匯入）：側欄的每一支工具、現在是哪一頁、哪一層蓋著、狀態列、頂端的錯誤與匯入結果</summary>
    /// <param name="ask">畫面現在要看的：哪一頁、哪一層、還掛著的錯誤與匯入結果</param>
    public ShellView Shell(ShellAsk ask)
    {
        // 側欄的落點：設定蓋著時落在設定，否則落在內容區現在那一頁
        var point = ask.layer == "settings" ? "settings" : ask.page;
        var tool = ask.page is not ("catalog" or "log");

        // 總數那一列、側欄的每一格（落在哪一格 vw_catalog 照交進去的落點算好）；先後 vw_catalog 已經排好
        var rows = store.QueryItems(string.Empty, point);
        var total = rows.Where(row => row.type == "total").DefaultIfEmpty(new vw_catalog { tool_count = 0, sync_text = "—" }).First();
        var rail = rows.Where(row => row.type == "rail").ToList();
        var device = store.QueryDevice();

        // 內容區那一頁是一支工具時，它的名稱
        var page = store.QueryItem(ask.page).Where(row => row.type == "rail").ToList();

        return new ShellView
        {
            rail = [.. rail.Select(row => new RailItem { tool_no = $"{row.tool_no}", name = $"{row.name}", icon = $"{row.icon}", chosen = row.chosen == true })],
            tool_count = total.tool_count ?? 0,
            sync_text = $"{total.sync_text}",
            host = device.Host,
            client = device.Client,
            page = ask.page,
            page_name = page.Select(row => $"{row.name}").DefaultIfEmpty(ask.page).First(),
            layer = ask.layer,
            catalog_shown = ask.page == "catalog",
            log_shown = ask.page == "log",

            // 工具區：設定蓋著時藏起來，關掉設定再顯示，工具收到「顯示出來」自己照新的設定重讀
            host_shown = tool && ask.layer != "settings",
            catalog_chosen = point == "catalog",
            log_chosen = point == "log",
            settings_chosen = point == "settings",
            activation_shown = ask.layer == "activation",
            remove_shown = ask.layer == "remove",
            palette_shown = ask.layer == "palette",
            settings_shown = ask.layer == "settings",
            faults = [.. ask.faults],
            errors = [.. ask.errors.Select(one => new ErrorItem
            {
                row_key = one.row_key,
                title = one.action.Length > 0 ? $"「{one.action}」沒有做完" : "HelixStudio 出錯了",
                action = one.action,
                detail = one.detail,
            })],
            notes = [.. ask.notes],
        };
    }

    /// <summary>頂端掛上或收掉一條（讀不到資料、出錯了、關掉一條出錯）：側欄、頁面、狀態列照現在綁著的那一份，不讀資料庫（連不上資料庫時讀了又是一個錯，平台就關掉了：2026-11-17 VM），只換頂端那幾條</summary>
    /// <param name="now">現在綁著的外框</param>
    /// <param name="ask">頂端要掛的：讀不到資料的原文、出錯了的那幾條、匯入結果</param>
    public ShellView Marked(ShellView now, ShellAsk ask) =>
        new()
        {
            rail = now.rail,
            tool_count = now.tool_count,
            sync_text = now.sync_text,
            host = now.host,
            client = now.client,
            page = now.page,
            page_name = now.page_name,
            layer = now.layer,
            catalog_shown = now.catalog_shown,
            log_shown = now.log_shown,
            host_shown = now.host_shown,
            catalog_chosen = now.catalog_chosen,
            log_chosen = now.log_chosen,
            settings_chosen = now.settings_chosen,
            activation_shown = now.activation_shown,
            remove_shown = now.remove_shown,
            palette_shown = now.palette_shown,
            settings_shown = now.settings_shown,
            faults = [.. ask.faults],
            errors = [.. ask.errors.Select(one => new ErrorItem
            {
                row_key = one.row_key,
                title = one.action.Length > 0 ? $"「{one.action}」沒有做完" : "HelixStudio 出錯了",
                action = one.action,
                detail = one.detail,
            })],
            notes = [.. ask.notes],
        };

    /// <summary>平台啟動：設成自動啟動、開得了（vw_catalog 的 autostart 列）、工具金鑰這一刻重驗得過、組件檔在的每一支工具</summary>
    /// <remarks>重驗簽章與這台電腦、組件檔在不在，資料庫做不到，這裡照 Store 回的事實留下過得了的。</remarks>
    public List<string> Autostarts() =>
        [.. store.QueryItems(string.Empty, string.Empty)
            .Where(row => row.type == "autostart")
            .Where(row =>
            {
                var check = store.QueryKey($"{row.code}");

                return check.Readable && check.Sealed && check.ThisMachine && check.Expires >= DateOnly.FromDateTime(DateTime.Today) && check.Tools.Contains($"{row.tool_no}");
            })
            .Where(row => store.QueryEntry(System.IO.Path.Combine($"{row.home}", $"{row.entry}")))
            .Select(row => $"{row.tool_no}")];

    #endregion

    #region 工具目錄

    /// <summary>打開工具目錄、打字搜尋、選一支：左邊的清單與右邊選中那一支的資訊</summary>
    /// <param name="keyword">搜尋框打的字</param>
    /// <param name="picked">選中的工具代碼；選過的不在清單裡就落到第一支</param>
    /// <param name="zoom">放大來看的那一張截圖；沒有放大是空字串</param>
    public CatalogView Catalog(string keyword, string picked, string zoom)
    {
        // 總數與選中的那一支（選過的還在清單裡就留著，不在了就落到第一支），與照搜尋字查出來的工具；都是 vw_catalog 算好、照最近開過的排好
        var rows = store.QueryItems(keyword, picked);
        var total = rows.Where(row => row.type == "total").DefaultIfEmpty(new vw_catalog { tool_count = 0 }).First();
        var tools = rows
            .Where(row => row.type == "tool")
            .Select(row => new RowItem
            {
                tool_no = $"{row.tool_no}",
                name = $"{row.name}",
                icon = $"{row.icon}",
                last_open_text = $"{row.last_open_text}",
                opens = row.opens ?? 0,
                expires_text = $"{row.expires_text}",
            })
            .ToList();

        var chosen = $"{total.tool_no}";

        // 右邊：選中那一支的工具那一列、每一則更新日誌、每一步操作說明，先後 vw_catalog 已經排好
        var detail = new[] { chosen }.Where(one => one.Length > 0).SelectMany(store.QueryItem).ToList();

        return new CatalogView
        {
            query = keyword,
            tool_count = total.tool_count ?? 0,
            rows = tools,
            picked = chosen,
            chosen = total.seat ?? -1,
            zoom = zoom,
            detail = detail.Where(row => row.type == "tool").Select(row => new DetailView
            {
                tool_no = $"{row.tool_no}",
                name = $"{row.name}",
                icon = $"{row.icon}",
                description = $"{row.description}",
                version_text = $"{row.version_text}",
                vendor = $"{row.vendor}",
                imported_text = $"{row.imported_text}",
                size_text = $"{row.size_text}",
                autostart = row.autostart == true,
                capabilities = [.. row.capabilities ?? []],
                permissions = [.. row.permissions ?? []],
                changes = [.. detail.Where(one => one.type == "change").Select(one => new ChangeItem { ver = $"{one.ver}", date = $"{one.date}", note = $"{one.note}" })],
                steps = [.. detail.Where(one => one.type == "step").Select(one => new StepItem { step_no = one.step_no ?? 0, note = $"{one.note}", image = one.image })],
            }).FirstOrDefault(),

            // 一支工具都還沒有、有工具但一支都不符合：各自一段，沒有就是零筆
            firsts = [.. new[] { 0 }.Where(_ => total.empty == true)],
            misses = [.. new[] { keyword.Trim() }.Where(_ => total.missed == true)],
        };
    }

    /// <summary>打開指令面板、打字、按上下鍵：三組（最近使用、動作、工具）各自攤成一列一列，命中的字切出來；每一組打中的比例愈高排愈前面，一列都沒有的那一組不出現（先後 CatalogStore 已經排好）</summary>
    /// <param name="query">指令面板打的字</param>
    /// <param name="at">上下鍵停在第幾列；還沒移過是 -1</param>
    /// <param name="step">這一次按的是下（1）、上（-1）或沒有按（0）</param>
    public PaletteView Palette(string query, int at, int step)
    {
        // 組與每一列，與總數；打中的比例、各組先後、每一列按得下去的第幾列、命中的字切成三段都是 vw_catalog 算好的
        var word = query.Trim();
        var rows = store.QueryItems(word, string.Empty);
        var total = rows.Where(row => row.type == "total").DefaultIfEmpty(new vw_catalog { tool_count = 0, palette_count = 0 }).First();
        var groups = rows.Where(row => row.type == "group").ToList();
        var items = rows.Where(row => row.type == "palette").ToList();

        // 上下鍵：還沒移過，按下停在第一列、按上停在最後一列；到頭了繞回另一頭
        var count = total.palette_count ?? 0;
        var from = new[] { at }.Where(one => one >= 0).DefaultIfEmpty(step > 0 ? -1 : count).First();
        var stop = new[] { step }.Where(one => one != 0 && count > 0).Select(one => (from + one + count) % count).DefaultIfEmpty(at).First();

        // 一組一組攤開：每一列掛到它那一組底下（組的先後照 vw_catalog 排好的）
        var shown = groups.Select(group => new PaletteGroup
            {
                group_key = $"{group.group_key}",
                items = [.. items.Where(row => row.group_key == group.group_key).Select(row => new PaletteItem
                {
                    group_key = $"{group.group_key}",
                    seat = row.seat ?? 0,
                    lit = row.seat == stop,
                    icon = $"{row.icon}",
                    pre = $"{row.pre}",
                    hit = $"{row.hit}",
                    post = $"{row.post}",
                    label = $"{row.label}",
                    hint = $"{row.hint}",
                    tool_no = $"{row.tool_no}",
                    action = $"{row.action}",
                })],
            })
            .ToList();

        return new PaletteView
        {
            word = query,
            tool_count = total.tool_count ?? 0,
            at = stop,
            groups = shown,
            rows = [.. shown.SelectMany(one => one.items)],
            empties = [.. new[] { word }.Where(_ => count == 0)],
        };
    }

    #endregion

    #region 開工具

    /// <summary>開一支工具（側欄、清單、開啟鈕、指令面板）：有金鑰、今天還沒過到期日，而且這一刻重驗簽章與這台電腦都過才開，記一筆開啟；從指令面板開的把那一支記成搜尋過的字。開不了就請操作員啟用</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="term">從指令面板開時記下的字；其他地方開是空字串</param>
    public OpenView Open(string toolNo, string term)
    {
        // 這一支裝著的那一列：開不開得了 vw_catalog 已經照金鑰與到期日算好
        var tool = store.QueryItem(toolNo).Where(row => row.type == "tool").ToList();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var account = store.QueryAccount();
        var now = DateTime.UtcNow;

        // 存著的那一把金鑰這一刻重驗：簽章、這台電腦、到期日、有沒有這支工具
        var fits = tool
            .Where(row => row.openable == true)
            .Select(row => store.QueryKey($"{row.code}"))
            .Any(check => check.Readable && check.Sealed && check.ThisMachine && check.Expires >= today && check.Tools.Contains(toolNo));

        // 開得了：記一筆開啟；從指令面板開的，記一次搜尋
        store.InsertCatalogList([.. tool.Where(_ => fits).SelectMany(row => new[]
            {
                new catalog { type = "open", tool_no = toolNo, account = account, created_at = now, updated_at = now },
            }
            .Concat(new[] { term.Trim() }.Where(one => one.Length > 0).Select(one => new catalog { type = "search", term = one, account = account, created_at = now, updated_at = now })))]);

        return new OpenView
        {
            name = tool.Select(row => $"{row.name}").DefaultIfEmpty(toolNo).First(),
            opens = [.. tool.Where(_ => fits).Select(row => $"{row.tool_no}")],
            activations = [.. tool.Where(_ => !fits).Select(row => new ActivationView { tool_no = toolNo, name = $"{row.name}", ask = store.QueryAsk(toolNo) })],
            answer = tool
                .Take(1)
                .Select(_ => new Answer { kind = fits ? "success" : "warning", message = fits ? string.Empty : "這支工具要先啟用" })
                .DefaultIfEmpty(new Answer { kind = "error", message = "這支工具已經不在工具目錄裡，可能已經移除了" })
                .First(),
        };
    }

    /// <summary>蓋上啟用工具那一層、複製申請碼、啟用沒配上：那一支的名稱與維護團隊、這台電腦的申請碼、複製成功了沒、上一次配不上的原因</summary>
    /// <param name="toolNo">要啟用的那一支</param>
    /// <param name="code">金鑰框裡貼的字</param>
    /// <param name="copied">申請碼真的寫進剪貼簿了</param>
    /// <param name="stuck">剪貼簿寫不進去，申請碼已選取等操作員自己複製</param>
    /// <param name="answer">上一次啟用的結果；還沒按過、改了金鑰是 null</param>
    public ActivationView Activation(string toolNo, string code, bool copied, bool stuck, Answer? answer) =>
        store.QueryItem(toolNo)
            .Where(row => row.type == "tool")
            .Select(row => new ActivationView { tool_no = toolNo, name = $"{row.name}", vendor = $"{row.vendor}", ask = store.QueryAsk(toolNo), code = code, copied = copied, stuck = stuck, answer = answer })
            .DefaultIfEmpty(new ActivationView { tool_no = toolNo, code = code, copied = copied, stuck = stuck, answer = answer })
            .First();

    /// <summary>工具區掛上一支工具：它的畫面，與載不起來的原因</summary>
    /// <param name="started">它這一次啟動的結果</param>
    /// <param name="screen">它建立過的那一份畫面；載不起來是 null</param>
    public HostView Host(StartView started, object? screen) =>
        new() { screen = screen, missings = started.missings, unfounds = started.unfounds };

    /// <summary>啟用一支工具：驗一次貼上的工具金鑰（簽章、這台電腦、到期日、有沒有這支工具），配得上就替金鑰上列的、這台電腦裝著的每一支工具各記一把（同一串、同一個到期日），貼一次就好；接著開這支工具。配不上回原因，金鑰留著讓操作員改</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="code">貼上的那一串</param>
    /// <param name="startId">這一次啟用在日誌裡開始那一筆的流水號：記下的金鑰帶著它，日誌併成一筆；沒寫進去是 0</param>
    public ActivatedView Activate(string toolNo, string code, int startId)
    {
        // 驗這一把
        var check = store.QueryKey(code);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var tool = store.QueryItem(toolNo).Where(row => row.type == "tool").ToList();
        var now = DateTime.UtcNow;

        // 配不上的原因；第一個就是要跟操作員說的
        var faults = new[]
            {
                (Fault: tool.Count == 0, Text: "這支工具已經不在工具目錄裡，可能已經移除了。"),
                (Fault: !check.Readable, Text: "這一串不是工具金鑰，看不懂。整段重新複製貼上一次。"),
                (Fault: check.Readable && !check.Sealed, Text: "這把金鑰的簽章對不上：不是工具金鑰，或內容被改過。"),
                (Fault: check.Sealed && !check.ThisMachine, Text: "這把工具金鑰不是發給這台電腦的。用這台電腦的申請碼重新申請。"),
                (Fault: check.Sealed && check.Expires is null, Text: "這把工具金鑰沒有到期日，不能用。請維護團隊重發一把。"),
                (Fault: check.Sealed && check.Expires < today, Text: $"這把工具金鑰在 {check.ExpiresText} 到期了。"),
                (Fault: check.Sealed && tool.Count > 0 && !check.Tools.Contains(toolNo), Text: $"這把工具金鑰沒有包含 {tool.Select(row => row.name).FirstOrDefault()}。"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 配得上：金鑰上列的、這台電腦裝著的每一支工具各記一把
        var listed = check.Tools.SelectMany(store.QueryItem).Where(row => row.type == "tool").ToList();
        var account = store.QueryAccount();

        store.InsertCatalogList([.. listed.Where(_ => faults.Count == 0).Select(row => new catalog
        {
            type = "key",
            tool_no = row.tool_no,
            code = code.Trim(),
            expires_at = check.Expires,
            account = account,
            start_id = startId > 0 ? startId : null,
            created_at = now,
            updated_at = now,
        })]);

        return new ActivatedView
        {
            opens = [.. tool.Where(_ => faults.Count == 0).Select(_ => toolNo)],
            answer = faults
                .Take(1)
                .Select(one => new Answer { kind = "error", message = one })
                .DefaultIfEmpty(new Answer { kind = "success", message = $"已啟用 {tool.Select(row => row.name).FirstOrDefault()}" })
                .First(),
        };
    }

    /// <summary>啟動一支工具（自動啟動、切成自動啟動、開它）：把它的組件載進來、建立它宣告的畫面；建立過的就不再建立。載不起來的原因照實帶回去</summary>
    /// <param name="toolNo">這一支工具的代碼</param>
    /// <param name="built">已經建立過畫面的每一支組件檔</param>
    public StartView Start(string toolNo, IReadOnlyCollection<string> built)
    {
        // 這一支裝著的那一列：裝在哪個資料夾、載哪一支組件、哪一個型別
        var tool = store.QueryItem(toolNo).Where(row => row.type == "tool").DefaultIfEmpty(new vw_catalog()).First();
        var entry = System.IO.Path.Combine($"{tool.home}", $"{tool.entry}");

        // 建立過就不再建立（它開出來的視窗、正在做的事都還在，不會再多一份）
        var fresh = new[] { entry }.Where(one => !built.Contains(one, StringComparer.OrdinalIgnoreCase)).ToList();
        var there = fresh.Where(store.QueryEntry).ToList();
        var made = there.Select(one => store.QueryScreen(toolNo, one, $"{tool._class}")).ToList();

        return new StartView
        {
            entry = entry,
            fresh = fresh.Count > 0,
            screens = [.. made.OfType<object>()],

            // 組件檔不在、組件裡找不到那個型別：各自一段，字寫在 XAML
            missings = [.. fresh.Where(one => !there.Contains(one))],
            unfounds = [.. made.Where(one => one is null).Select(_ => new UnfoundItem { entry = $"{tool.entry}", _class = $"{tool._class}" })],
        };
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>匯入工具套件：一個一個驗格式、簽章、說明檔、給哪一版 HelixStudio、有沒有正在用；驗得過的解開並記一次匯入。挑的幾個檔併成一句（每個檔一句）；選中最後匯入的那一支</summary>
    /// <remarks>驗章只用內建的公鑰，不連任何伺服器；廠區沒有對外網路也驗得了。同一個代碼再匯入就是新的一列，最新的那一次是裝著的版本。</remarks>
    /// <param name="paths">挑的每一個套件檔</param>
    /// <param name="startId">這一次匯入在日誌裡開始那一筆的流水號：記下的每一次匯入帶著它，日誌併成一筆；沒寫進去是 0</param>
    public ImportView Import(IReadOnlyList<string> paths, int startId)
    {
        // 這台平台是給哪一版 .NET 編的；套件要同一版
        var runtime = store.QueryRuntime();
        var account = store.QueryAccount();
        var now = DateTime.UtcNow;

        // 一個一個讀出來、驗過：沒通過的每一項檢查記成原因
        var read = paths.Select(path =>
        {
            var package = store.QueryPackage(path);
            var manifest = package.Manifest;
            var home = new[] { manifest }.OfType<Core.Package.ManifestItem>().Select(one => store.QueryHome($"{one.tool_no}", $"{one.version}")).DefaultIfEmpty(string.Empty).First();
            var wanted = manifest?.runtime ?? "net10";

            // 正在用的那一支開著自動啟動：要先關掉，不然重開 HelixStudio 它又被開起來
            var autostart = new[] { manifest }.OfType<Core.Package.ManifestItem>().SelectMany(one => store.QueryItem($"{one.tool_no}")).Where(row => row.type == "tool").Select(row => row.autostart == true).FirstOrDefault();

            // 每一句不帶句號：併成一句時用「；」接起來，最後才加「。」
            var faults = new[]
                {
                    (Fault: !package.Zipped, Text: "這個檔案不是套件格式。HelixStudio 只收 .stpkg（公司簽章套件）；如果你拿到的是 .zip 或 .msi，請回報給資訊部重新包裝"),
                    (Fault: package.Zipped && !package.HasManifest, Text: "套件裡沒有 manifest.json，看不出這是哪一支工具"),
                    (Fault: package.Zipped && !package.HasSignature, Text: "套件裡沒有簽章，無法確認它有沒有被改過。請向套件提供者索取正式簽章版本"),
                    (Fault: package.HasManifest && manifest is null, Text: "套件的說明檔 manifest.json 是空的"),
                    (Fault: package.HasSignature && !package.SignatureOk, Text: "簽章驗證失敗：這個套件沒有資訊部簽章，或內容被改過。請向套件提供者索取正式簽章版本"),
                    (Fault: manifest is not null && string.IsNullOrWhiteSpace(manifest.tool_no), Text: "說明檔沒有寫 tool_no（工具代碼）"),
                    (Fault: manifest is not null && string.IsNullOrWhiteSpace(manifest.entry), Text: "說明檔沒有寫 entry（要載入的組件檔名）"),
                    (Fault: manifest is not null && string.IsNullOrWhiteSpace(manifest._class), Text: "說明檔沒有寫 class（組件裡那個畫面的型別全名）"),
                    (Fault: manifest is not null && !string.IsNullOrWhiteSpace(manifest.entry) && !package.EntryPacked, Text: $"套件裡找不到 {manifest?.entry}"),
                    (Fault: manifest is not null && wanted != runtime, Text: $"這個套件是給 {Editions.GetValueOrDefault(wanted, wanted)} 版 HelixStudio 的，這台是 {Editions.GetValueOrDefault(runtime, runtime)} 版。跟資訊部拿 {Editions.GetValueOrDefault(runtime, runtime)} 版的套件"),
                    (Fault: home.Length > 0 && store.QueryLoaded(home), Text: $"{manifest?.name} {manifest?.version} 正在使用中，"
                        + (autostart ? "先在工具目錄關掉它的「自動啟動」，再關閉 HelixStudio 重開後匯入" : "關閉 HelixStudio 重開後再匯入一次")),
                }
                .Where(one => one.Fault)
                .Select(one => one.Text)
                .ToList();

            return (Package: package, Manifest: manifest, Home: home, Faults: faults);
        }).ToList();

        // 驗得過的：資料庫目前登錄的那一版留著（登錄沒換成功時工具還能用），解開到這一版的資料夾
        var done = read.Where(one => one.Faults.Count == 0).ToList();

        store.InsertPackageList([.. done.Select(one => (one.Package.Path, one.Home,
            store.QueryItem($"{one.Manifest!.tool_no}").Where(row => row.type == "tool").Select(row => $"{row.home}").DefaultIfEmpty(string.Empty).First()))]);

        // 記成一次匯入：套件宣告的每一欄、解到哪裡、從哪裡來；套件沒帶的欄留空
        store.InsertCatalogList([.. done.Select(one => new catalog
        {
            type = "import",
            tool_no = $"{one.Manifest!.tool_no}",
            name = one.Manifest.name,
            icon = one.Manifest.icon,
            cat = one.Manifest.cat,
            vendor = one.Manifest.vendor,
            version = one.Manifest.version,
            bytes = one.Package.Bytes,
            description = one.Manifest.description,
            capabilities = one.Manifest.capabilities,
            permissions = one.Manifest.permissions,
            changelog = new[] { one.Manifest.changelog }.OfType<List<JsonElement>>().Select(two => JsonSerializer.Serialize(two)).FirstOrDefault(),
            guide = new[] { one.Manifest.guide }.OfType<List<JsonElement>>().Select(two => JsonSerializer.Serialize(two)).FirstOrDefault(),
            entry = one.Manifest.entry,
            _class = one.Manifest._class,
            settings = string.IsNullOrWhiteSpace(one.Manifest.settings) ? null : one.Manifest.settings,
            home = one.Home,
            source = one.Package.Path,
            account = account,
            start_id = startId > 0 ? startId : null,
            created_at = now,
            updated_at = now,
        })]);

        // 這一次挑的幾個檔併成一條：每個檔一行，沒匯入的排前面（一次匯入很多個時，哪幾個要處理一眼看得到），各自照挑的順序；匯入了寫名稱與版本，沒匯入寫最先擋下它的原因與下一步
        var said = read.Where(one => one.Faults.Count > 0).Concat(read.Where(one => one.Faults.Count == 0))
            .Select(one => one.Faults.Count == 0
                ? $"已匯入「{one.Manifest!.name} {one.Manifest.version}」"
                : $"「{one.Package.Name}」沒有匯入：{one.Faults[0]}")
            .ToList();

        return new ImportView
        {
            answers = [.. new[] { said }.Where(one => one.Count > 0).Select(one => new Answer
            {
                kind = read.All(two => two.Faults.Count == 0) ? "success" : "warning",
                message = string.Join("\n", one),
            })],
            picked = done.Select(one => $"{one.Manifest!.tool_no}").LastOrDefault() ?? string.Empty,
        };
    }

    /// <summary>在移除的確認框打字：工具名稱一字不差（大小寫也算）才按得下移除</summary>
    /// <param name="toolNo">要移除的那一支</param>
    /// <param name="typed">確認框裡打的字</param>
    public RemoveView Confirm(string toolNo, string typed)
    {
        var name = store.QueryItem(toolNo).Where(row => row.type == "tool").Select(row => $"{row.name}").DefaultIfEmpty(string.Empty).First();

        return new RemoveView { tool_no = toolNo, name = name, typed = typed, fits = name.Length > 0 && typed == name };
    }

    /// <summary>移除一支工具（名稱打對了）：記一次移除，這支工具的資料夾從這台電腦刪掉；這一次開過的組件 Windows 鎖著，就留著。工具金鑰與使用紀錄留著</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="typed">確認框裡打的字</param>
    /// <param name="startId">這一次移除在日誌裡開始那一筆的流水號：記下的移除帶著它，日誌併成一筆；沒寫進去是 0</param>
    public Answer Remove(string toolNo, string typed, int startId)
    {
        // 這一支現在的樣子
        var tool = store.QueryItem(toolNo).Where(row => row.type == "tool").ToList();
        var now = DateTime.UtcNow;

        // 移不掉的原因
        var faults = new[]
            {
                (Fault: tool.Count == 0, Text: "這支工具已經不在工具目錄裡，可能已經移除了"),
                (Fault: tool.Count > 0 && typed != tool[0].name, Text: "工具名稱要一字不差"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        var chosen = tool.Where(_ => faults.Count == 0).ToList();

        // 先記一次移除，之後工具目錄、側欄、狀態列都不再有它；再刪檔案
        store.InsertCatalogList([.. chosen.Select(_ => new catalog { type = "remove", tool_no = toolNo, account = store.QueryAccount(), start_id = startId > 0 ? startId : null, created_at = now, updated_at = now })]);
        store.DeleteToolList([.. chosen.Select(row => $"{row.home}")]);

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success", message = $"已移除「{tool.Select(row => row.name).FirstOrDefault()}」" })
            .First();
    }

    /// <summary>切自動啟動：記一次切換；切成開時接著在背景啟動它</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="on">切成自動啟動（true）或取消（false）</param>
    public AutostartView Autostart(string toolNo, bool on)
    {
        var tool = store.QueryItem(toolNo).Where(row => row.type == "tool").ToList();
        var now = DateTime.UtcNow;

        store.InsertCatalogList([.. tool.Select(_ => new catalog { type = "autostart", tool_no = toolNo, autostart = on, account = store.QueryAccount(), created_at = now, updated_at = now })]);

        return new AutostartView
        {
            // 開著、開得了的才在背景啟動
            starts = [.. tool.Where(row => on && row.openable == true).Select(_ => toolNo)],
            answer = tool
                .Take(1)
                .Select(_ => new Answer { kind = "success", message = on ? "已設成自動啟動" : "已取消自動啟動" })
                .DefaultIfEmpty(new Answer { kind = "error", message = "這支工具已經不在工具目錄裡，可能已經移除了" })
                .First(),
        };
    }

    #endregion

    #region 對照

    /// <summary>平台各版用的 .NET 對到給人看的名稱</summary>
    private static readonly Dictionary<string, string> Editions = new()
    {
        ["net10"] = "Win10～11",
        ["net6"] = "Win7",
    };

    #endregion

    #region 模型

    /// <summary>外框要看的：哪一頁、哪一層，與還掛著的錯誤、匯入結果（這兩樣不在資料庫，由畫面上現在那一份帶過來）</summary>
    public class ShellAsk
    {
        /// <summary>內容區是哪一頁：catalog、log，或一支工具的代碼</summary>
        public string page { get; set; } = "catalog";

        /// <summary>蓋著哪一層：activation、remove、palette、settings；沒有是空字串</summary>
        public string layer { get; set; } = string.Empty;

        /// <summary>還沒處理掉的每一次讀不到資料（原文）</summary>
        public List<string> faults { get; set; } = [];

        /// <summary>最近一次匯入併成的那一條，停到使用者關掉；再匯入一次就換成新的；沒有是零筆</summary>
        public List<Answer> notes { get; set; } = [];

        /// <summary>還沒關掉的每一次出錯（不是連不上資料庫的那一種），停到使用者關掉或按「看日誌」</summary>
        public List<ErrorItem> errors { get; set; } = [];
    }

    /// <summary>頂端的一條出錯：哪一個動作沒做完、系統原文、日誌裡記下的那一筆</summary>
    public class ErrorItem
    {
        /// <summary>日誌裡那一筆的 row_key（event_log:流水號）；記不進日誌是空字串</summary>
        [StringLength(20)]
        public string row_key { get; set; } = string.Empty;

        /// <summary>出錯時正在做的動作（IActionLog.Start 給的名字）；不在任何動作裡是空字串</summary>
        [StringLength(50)]
        public string action { get; set; } = string.Empty;

        /// <summary>紅字那一行：「動作」沒有做完；不在任何動作裡寫 HelixStudio 出錯了</summary>
        [StringLength(60)]
        public string title { get; set; } = string.Empty;

        /// <summary>系統回報的原文</summary>
        public string detail { get; set; } = string.Empty;
    }

    /// <summary>外框：側欄、標題列上現在那一頁、蓋著的那一層、頂端的錯誤與匯入結果、狀態列</summary>
    public class ShellView
    {
        /// <summary>側欄上的每一支工具，照第一次匯入的先後；工具目錄、日誌、設定那幾格寫在 XAML</summary>
        public List<RailItem> rail { get; set; } = [];

        /// <summary>裝著幾支</summary>
        public int tool_count { get; set; }

        /// <summary>最後一次匯入的時刻；沒有工具是破折號</summary>
        [StringLength(16)]
        public string sync_text { get; set; } = string.Empty;

        /// <summary>這台電腦的名字</summary>
        [StringLength(15)]
        public string host { get; set; } = string.Empty;

        /// <summary>用戶端版本</summary>
        [StringLength(23)]
        public string client { get; set; } = string.Empty;

        /// <summary>內容區是哪一頁：catalog、log，或一支工具的代碼</summary>
        public string page { get; set; } = "catalog";

        /// <summary>內容區是一支工具時它的名稱（標題列）</summary>
        [StringLength(50)]
        public string page_name { get; set; } = string.Empty;

        /// <summary>蓋著哪一層：activation、remove、palette、settings；沒有是空字串</summary>
        public string layer { get; set; } = string.Empty;

        /// <summary>工具目錄顯示著</summary>
        public bool catalog_shown { get; set; }

        /// <summary>日誌顯示著</summary>
        public bool log_shown { get; set; }

        /// <summary>工具區顯示著（設定蓋著時藏起來）</summary>
        public bool host_shown { get; set; }

        /// <summary>側欄落在工具目錄</summary>
        public bool catalog_chosen { get; set; }

        /// <summary>側欄落在日誌</summary>
        public bool log_chosen { get; set; }

        /// <summary>側欄落在設定</summary>
        public bool settings_chosen { get; set; }

        /// <summary>啟用工具那一層蓋著</summary>
        public bool activation_shown { get; set; }

        /// <summary>移除的確認框蓋著</summary>
        public bool remove_shown { get; set; }

        /// <summary>指令面板蓋著</summary>
        public bool palette_shown { get; set; }

        /// <summary>設定蓋著</summary>
        public bool settings_shown { get; set; }

        /// <summary>還沒處理掉的每一次讀不到資料（原文），掛在內容區頂端</summary>
        public List<string> faults { get; set; } = [];

        /// <summary>還沒關掉的每一次出錯（不是連不上資料庫的那一種），掛在內容區頂端</summary>
        public List<ErrorItem> errors { get; set; } = [];

        /// <summary>最近一次匯入併成的那一條，停到使用者關掉；再匯入一次就換成新的；沒有是零筆</summary>
        public List<Answer> notes { get; set; } = [];
    }

    /// <summary>側欄上的一支工具</summary>
    public class RailItem
    {
        /// <summary>工具代碼；長度照資料表欄位的定義</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>工具名稱，滑過看的字</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>lucide 的圖示名稱</summary>
        [StringLength(50)]
        public string icon { get; set; } = string.Empty;

        /// <summary>側欄落在這一支</summary>
        public bool chosen { get; set; }
    }

    /// <summary>工具區：掛著的那一支工具的畫面，或載不起來的原因</summary>
    public class HostView
    {
        /// <summary>工具自己的畫面；載不起來是 null</summary>
        public object? screen { get; set; }

        /// <summary>組件檔不在：每一個不在的檔</summary>
        public List<string> missings { get; set; } = [];

        /// <summary>組件裡找不到那個畫面</summary>
        public List<UnfoundItem> unfounds { get; set; } = [];
    }

    /// <summary>工具目錄這一頁</summary>
    public class CatalogView
    {
        /// <summary>搜尋框現在的字</summary>
        [StringLength(100)]
        public string query { get; set; } = string.Empty;

        /// <summary>裝著幾支：找不到時「看全部 N 支工具」</summary>
        public int tool_count { get; set; }

        /// <summary>清單的每一列，最近開過的在前</summary>
        public List<RowItem> rows { get; set; } = [];

        /// <summary>選中那一支的代碼；一支都沒有是空字串</summary>
        [StringLength(255)]
        public string picked { get; set; } = string.Empty;

        /// <summary>選中那一支的資訊；一支都沒有是 null</summary>
        public DetailView? detail { get; set; }

        /// <summary>放大來看的那一張截圖；沒有放大是空字串</summary>
        public string zoom { get; set; } = string.Empty;

        /// <summary>選中的是清單第幾列；一支都沒有是 -1</summary>
        public int chosen { get; set; }

        /// <summary>一支工具都還沒有時那一段；有工具是零筆</summary>
        public List<int> firsts { get; set; } = [];

        /// <summary>有工具但一支都不符合時那一段的搜尋字；有符合是零筆</summary>
        public List<string> misses { get; set; } = [];
    }

    /// <summary>清單上的一列</summary>
    public class RowItem
    {
        /// <summary>工具代碼</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>工具名稱</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>lucide 的圖示名稱</summary>
        [StringLength(50)]
        public string icon { get; set; } = string.Empty;

        /// <summary>最後一次開啟；沒開過是破折號</summary>
        [StringLength(16)]
        public string last_open_text { get; set; } = string.Empty;

        /// <summary>開過幾次</summary>
        public int opens { get; set; }

        /// <summary>工具金鑰到期日（完全免費的也照寫 9999-01-01），或尚未啟用</summary>
        [StringLength(10)]
        public string expires_text { get; set; } = string.Empty;
    }

    /// <summary>右邊選中那一支工具的資訊</summary>
    public class DetailView
    {
        /// <summary>工具代碼</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>工具名稱</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>lucide 的圖示名稱</summary>
        [StringLength(50)]
        public string icon { get; set; } = string.Empty;

        /// <summary>說明</summary>
        [StringLength(500)]
        public string description { get; set; } = string.Empty;

        /// <summary>版本，前面有 v</summary>
        [StringLength(24)]
        public string version_text { get; set; } = string.Empty;

        /// <summary>維護團隊</summary>
        [StringLength(50)]
        public string vendor { get; set; } = string.Empty;

        /// <summary>匯入日期</summary>
        [StringLength(10)]
        public string imported_text { get; set; } = string.Empty;

        /// <summary>套件大小</summary>
        [StringLength(16)]
        public string size_text { get; set; } = string.Empty;

        /// <summary>自動啟動</summary>
        public bool autostart { get; set; }

        /// <summary>這支工具會做的事；沒帶是零筆，XAML 寫破折號</summary>
        public List<string> capabilities { get; set; } = [];

        /// <summary>會用到的權限；沒帶是零筆</summary>
        public List<string> permissions { get; set; } = [];

        /// <summary>每一則更新日誌，新到舊</summary>
        public List<ChangeItem> changes { get; set; } = [];

        /// <summary>操作說明的每一步</summary>
        public List<StepItem> steps { get; set; } = [];
    }

    /// <summary>更新日誌的一則</summary>
    public class ChangeItem
    {
        /// <summary>版本</summary>
        [StringLength(23)]
        public string ver { get; set; } = string.Empty;

        /// <summary>日期</summary>
        [StringLength(10)]
        public string date { get; set; } = string.Empty;

        /// <summary>這一版改了什麼</summary>
        public string note { get; set; } = string.Empty;
    }

    /// <summary>操作說明的一步</summary>
    public class StepItem
    {
        /// <summary>第幾步</summary>
        public int step_no { get; set; }

        /// <summary>這一步做什麼</summary>
        public string note { get; set; } = string.Empty;

        /// <summary>截圖的完整路徑；沒有圖是 null</summary>
        public string? image { get; set; }
    }

    /// <summary>指令面板這一層</summary>
    public class PaletteView
    {
        /// <summary>打的字</summary>
        [StringLength(100)]
        public string word { get; set; } = string.Empty;

        /// <summary>工具目錄裡有幾支：一列都沒有時那一段</summary>
        public int tool_count { get; set; }

        /// <summary>上下鍵停在第幾列；還沒移過是 -1</summary>
        public int at { get; set; }

        /// <summary>每一組與它底下的每一列；一列都沒有的那一組不在</summary>
        public List<PaletteGroup> groups { get; set; } = [];

        /// <summary>按得下去的每一列，照畫面的先後；Enter 開停著的那一列，沒移過開第一列</summary>
        public List<PaletteItem> rows { get; set; } = [];

        /// <summary>一列都沒有時那一段的字；有列是零筆</summary>
        public List<string> empties { get; set; } = [];
    }

    /// <summary>指令面板上的一組</summary>
    public class PaletteGroup
    {
        /// <summary>哪一組：recent、action、tool；組名寫在 XAML</summary>
        [StringLength(7)]
        public string group_key { get; set; } = string.Empty;

        /// <summary>這一組的每一列</summary>
        public List<PaletteItem> items { get; set; } = [];
    }

    /// <summary>指令面板上的一列</summary>
    public class PaletteItem
    {
        /// <summary>哪一組：recent、action、tool；動作那一組沒有「開啟」標籤</summary>
        [StringLength(7)]
        public string group_key { get; set; } = string.Empty;

        /// <summary>按得下去的第幾列，從 0 起算</summary>
        public int seat { get; set; } = -1;

        /// <summary>上下鍵停在這一列</summary>
        public bool lit { get; set; }

        /// <summary>lucide 的圖示名稱</summary>
        [StringLength(50)]
        public string icon { get; set; } = string.Empty;

        /// <summary>第一行整行的字</summary>
        [StringLength(50)]
        public string label { get; set; } = string.Empty;

        /// <summary>命中前面那一段</summary>
        [StringLength(50)]
        public string pre { get; set; } = string.Empty;

        /// <summary>命中的那幾個字</summary>
        [StringLength(50)]
        public string hit { get; set; } = string.Empty;

        /// <summary>命中後面那一段</summary>
        [StringLength(50)]
        public string post { get; set; } = string.Empty;

        /// <summary>第二行的字：維護團隊或動作的說明；只有工具的說明打中時是那一段說明</summary>
        [StringLength(500)]
        public string hint { get; set; } = string.Empty;

        /// <summary>按下去開的那一支工具；動作是空字串</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>動作：catalog 回工具目錄、settings 開設定；工具是空字串</summary>
        [StringLength(8)]
        public string action { get; set; } = string.Empty;
    }

    /// <summary>開一支工具的結果</summary>
    public class OpenView
    {
        /// <summary>工具名稱：標題列用</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>開得了：要掛上畫面的那一支；開不了是零筆</summary>
        public List<string> opens { get; set; } = [];

        /// <summary>開不了：請操作員啟用的那一層；開得了是零筆</summary>
        public List<ActivationView> activations { get; set; } = [];

        /// <summary>這一次的結果</summary>
        public Answer answer { get; set; } = new();
    }

    /// <summary>啟用工具那一層</summary>
    public class ActivationView
    {
        /// <summary>要啟用的那一支</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>工具名稱：標題「啟用 名稱」</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>維護團隊：說明裡「交給它的維護團隊（…）」</summary>
        [StringLength(50)]
        public string vendor { get; set; } = string.Empty;

        /// <summary>這台電腦要開這一支的申請碼</summary>
        public string ask { get; set; } = string.Empty;

        /// <summary>金鑰框裡貼的字，原樣帶回去</summary>
        public string code { get; set; } = string.Empty;

        /// <summary>申請碼真的寫進剪貼簿了：按鈕換成打勾的已複製</summary>
        public bool copied { get; set; }

        /// <summary>剪貼簿寫不進去：申請碼已選取，框下面請操作員按 Ctrl+C</summary>
        public bool stuck { get; set; }

        /// <summary>上一次啟用的結果（配不上的原因寫在金鑰框下面）；還沒按過、改了金鑰是 null</summary>
        public Answer? answer { get; set; }
    }

    /// <summary>啟用一支工具的結果</summary>
    public class ActivatedView
    {
        /// <summary>啟用了：接著要開的那一支；配不上是零筆</summary>
        public List<string> opens { get; set; } = [];

        /// <summary>這一次的結果；配不上時 message 是原因，寫在金鑰框下面</summary>
        public Answer answer { get; set; } = new();
    }

    /// <summary>啟動一支工具的結果</summary>
    public class StartView
    {
        /// <summary>它的組件檔在哪裡；建立過的畫面照這個認</summary>
        public string entry { get; set; } = string.Empty;

        /// <summary>這一次才建立：建立過的是 false，畫面與原因都是零筆</summary>
        public bool fresh { get; set; }

        /// <summary>建立出來的那一份；載不起來是零筆</summary>
        public List<object> screens { get; set; } = [];

        /// <summary>找不到的組件檔完整路徑；找得到是零筆</summary>
        public List<string> missings { get; set; } = [];

        /// <summary>組件裡找不到那個型別；找得到是零筆</summary>
        public List<UnfoundItem> unfounds { get; set; } = [];
    }

    /// <summary>組件裡找不到的那個型別</summary>
    public class UnfoundItem
    {
        /// <summary>組件檔名</summary>
        [StringLength(255)]
        public string entry { get; set; } = string.Empty;

        /// <summary>型別全名</summary>
        [StringLength(1023)]
        public string _class { get; set; } = string.Empty;
    }

    /// <summary>匯入的結果</summary>
    public class ImportView
    {
        /// <summary>這一次挑的幾個檔併成的一句：全部匯入了是 success，有一個沒匯入就是 warning；沒挑檔是零筆</summary>
        public List<Answer> answers { get; set; } = [];

        /// <summary>最後匯入的那一支，清單選中它；一支都沒匯入是空字串</summary>
        [StringLength(255)]
        public string picked { get; set; } = string.Empty;
    }

    /// <summary>移除的確認框</summary>
    public class RemoveView
    {
        /// <summary>要移除的那一支</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>工具名稱</summary>
        [StringLength(50)]
        public string name { get; set; } = string.Empty;

        /// <summary>確認框裡打的字</summary>
        [StringLength(50)]
        public string typed { get; set; } = string.Empty;

        /// <summary>打的字跟工具名稱一字不差：移除鈕按得下</summary>
        public bool fits { get; set; }
    }

    /// <summary>切自動啟動的結果</summary>
    public class AutostartView
    {
        /// <summary>要在背景啟動的那一支；取消或開不了是零筆</summary>
        public List<string> starts { get; set; } = [];

        /// <summary>這一次的結果</summary>
        public Answer answer { get; set; } = new();
    }

    /// <summary>回給畫面的那一句：寫入動作都回這個形狀</summary>
    public class Answer
    {
        /// <summary>success／error／warning／info：XAML 照它決定提示的樣式</summary>
        [StringLength(7)]
        public string kind { get; set; } = string.Empty;

        /// <summary>提示寫什麼</summary>
        public string message { get; set; } = string.Empty;
    }

    #endregion
}
