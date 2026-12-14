using System.ComponentModel.DataAnnotations;
using HelixStudio.Store;
using Models.HelixStudio;

namespace HelixStudio.Logic;

/// <summary>設定這個主題的邏輯：使用者的一個動作一支方法，查、算、寫回依序寫在裡面</summary>
/// <remarks>
/// 查與寫交給 SettingsStore，自己不碰資料庫、登錄檔與 Windows。每一項的名稱、說明、選項的字、現在的值、跟建議的一不一樣、
/// 最後一次改的時刻、哪一支工具的設定還開著幾秒都是 vw_setting 算好的；這裡只把列攤成畫面要的形狀，與算出要寫回去的那一列。
/// </remarks>
public class SettingsLogic(SettingsStore store)
{
    #region 設定

    /// <summary>打開設定、搜尋、選一節、展開收起一個分類、改一項、解鎖與鎖回：左邊的樹、右邊的每一節與每一項、看工具時的鎖卡或解開到幾點</summary>
    /// <remarks>看工具時把搜尋字交給那支工具自己的設定畫面（<see cref="HelixStudio.Contract.ISearch"/>），它自己篩自己那幾項、回搜到幾項：
    /// 搜到了就在左邊列它、加進「N 項設定」；一項都沒搜到、名稱也沒對到就不列它（還看著它那一節，它的畫面整頁留著）。不看工具時照名稱列不列它，「N 項設定」只數平台的。</remarks>
    /// <param name="query">搜尋設定打的字</param>
    /// <param name="section">選中的那一節；看工具時是 tools:工具代碼；選中的不在這次搜到的節裡就落到第一節（工具那一節不動）</param>
    /// <param name="shut">收起來的那幾個分類</param>
    /// <param name="screen">看工具時那支工具自己的設定畫面；不是工具那一節是 null</param>
    /// <param name="answer">上一次解鎖的結果（配不上的原因寫在金鑰框下面）；沒按過是 null</param>
    /// <param name="moved">上一次換資料夾的結果（搬不成的原因寫在那一項下面）；沒換過是 null</param>
    public SettingsView Settings(string query, string section, IReadOnlyCollection<string> shut, object? screen, Answer? answer, Answer? moved)
    {
        // 封存資料夾現在的樣子：「已封存」那一行由 vw_setting 照 vw_archive 寫，資料夾裡有哪些檔資料庫看不到，查之前交給它
        var folder = store.QueryItem(string.Empty).Where(row => row.type == "setting" && row.setting_key == Shelf).Select(row => $"{row.path}").DefaultIfEmpty(string.Empty).First();
        var seen = store.QueryFolder(folder);
        var shelf = new ArchiveLogic.AskItem { folder = folder, reachable = seen.Reachable, files = [.. seen.Files.Select(one => new ArchiveLogic.FileItem { name = one.Name, bytes = one.Bytes })] };

        // 這一次搜到的每一列：選中哪一節、左邊列哪幾列、看著哪一支工具、它的名稱有沒有對到搜尋字都是 vw_setting 算的，先後已經排好
        var word = query.Trim();
        var ask = new AskItem { word = word, section = section, shut = [.. shut], client = store.QueryClient() };
        var listed = store.QueryItems(ask, shelf);
        var viewed = listed.Where(row => row.type == "pane").ToList();
        var named = listed.Where(row => row.type == "state").Select(row => row.named == true).FirstOrDefault();

        // 看著一支工具：搜尋字交給它自己的設定畫面（名稱對到就整支都算，交空字串），回它搜到幾項；帶著再讀一次，它搜到了左邊也列它、「N 項設定」加上它的
        var found = viewed.Select(_ => store.QueryFound(screen, named ? string.Empty : word)).FirstOrDefault();
        var rows = viewed.Count > 0 ? store.QueryItems(new AskItem { word = ask.word, section = ask.section, shut = ask.shut, client = ask.client, found = found }, shelf) : listed;
        var state = rows.Where(row => row.type == "state").DefaultIfEmpty(new vw_setting { reverted = false, minutes = 0, count = 0, key = string.Empty }).First();
        var options = rows.Where(row => row.type == "option").ToList();

        return new SettingsView
        {
            query = query,
            section = $"{state.key}",
            shut = [.. shut],
            screen = viewed.Count > 0 ? screen : null,
            reverted = state.reverted == true,

            // 左邊：分類、展開著的分類底下的節與工具
            nav = [.. rows
                .Where(row => row.type == "nav")
                .Select(row => new NavItem
                {
                    type = $"{row.kind}",
                    key = $"{row.key}",
                    label = $"{row.label}",
                    expanded = row.expanded == true,
                    chosen = row.chosen == true,
                    open = row.open == true,
                    until_text = $"{row.until_text}",
                })],

            // 右邊：每一節的標題、每一項、使用紀錄；選項類那一項底下掛它可以選的值，換資料夾搬不成的原因掛在封存資料夾那一項
            page = [.. rows
                .Where(row => row.type is "section" or "setting" or "ledgerhead" or "ledger")
                .Select(row => new PageItem
                {
                    type = $"{row.type}",
                    section = $"{row.section}",
                    area_label = $"{row.area_label}",
                    setting_key = $"{row.setting_key}",
                    kind = $"{row.kind}",
                    label = $"{row.label}",
                    inline_text = $"{row.inline_text}",
                    note = row.note,
                    desc_text = $"{row.desc_text}",
                    info_label = $"{row.info_label}",
                    button = $"{row.button}",
                    fault_text = new[] { moved }.OfType<Answer>().Where(one => one.kind == "error" && row.setting_key == Shelf).Select(one => one.message).DefaultIfEmpty(string.Empty).First(),
                    enabled = row.enabled == true,
                    number = row.number,
                    path = $"{row.path}",
                    fallback_path = $"{row.fallback_path}",
                    value_text = $"{row.value_text}",
                    options = [.. options.Where(one => one.setting_key == row.setting_key).Select(one => new OptionItem { number = one.number ?? 0, value_text = $"{one.value_text}" })],
                    moved = row.moved == true,
                    saved_text = $"{row.saved_text}",
                    activated_text = $"{row.activated_text}",
                    opens = row.opens ?? 0,
                    last_open_text = $"{row.last_open_text}",
                    unlocks = row.unlocks ?? 0,
                    last_unlock_text = $"{row.last_unlock_text}",
                    expires_text = $"{row.expires_text}",
                })],

            // 這次搜到的每一項設定；沒有一項是「沒有符合的設定」
            matched = [.. rows.Where(row => row.type == "setting").Select(row => $"{row.setting_key}")],

            // 「N 項設定」：vw_setting 數好的（看工具時加上它自己的設定畫面搜到的）
            count = state.count ?? 0,

            // 看的是一支工具：鎖著是鎖卡，解開是倒數那一條
            tools = [.. rows.Where(row => row.type == "pane").Select(row => new ToolPane
            {
                tool_no = $"{row.tool_no}",
                label = $"{row.label}",
                minutes = row.minutes ?? 0,
                open = row.open == true,
                seconds = row.unlock_seconds ?? 0,
                until_text = $"{row.until_text}",
                answer = answer,
            })],
        };
    }

    /// <summary>點「工具」底下的一支：載入那支工具的組件，建立它宣告的設定畫面，交給它保險箱與資料庫連線；組件檔不在或型別找不到是零筆</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    public List<object> Screen(string toolNo) =>
        [.. store.QueryItem(toolNo)
            .Where(row => row.type == "tool")
            .Select(row => store.QueryScreen(toolNo, System.IO.Path.Combine($"{row.home}", $"{row.entry}"), $"{row.settings}"))
            .OfType<object>()];

    /// <summary>打開有共用表格的那一頁：那一張表使用者最後一次調過的版面；沒調過是空字串（表格照預設）</summary>
    /// <param name="table">哪一張表：log 日誌</param>
    public string Layout(string table) =>
        store.QueryItem(string.Empty)
            .Where(row => row.type == "layout" && row.setting_key == table)
            .Select(row => $"{row.layout}")
            .DefaultIfEmpty(string.Empty)
            .First();

    /// <summary>平台啟動、改過設定：照現在的設定擺好這台電腦（開機時自動啟動、使用中保持螢幕不休眠），讀成畫面用得到的值</summary>
    /// <remarks>螢幕不休眠的要求掛在呼叫的那一條執行緒上，所以要在畫面執行緒呼叫。</remarks>
    public SetupView Apply()
    {
        // 每一項現在的值
        var value = store.QueryItem(string.Empty).Where(row => row.type == "setting").ToDictionary(row => $"{row.setting_key}");

        // 擺好這台電腦
        store.InsertDevice(value.GetValueOrDefault("launchOnBoot")?.enabled == true, value.GetValueOrDefault("screenAwake")?.enabled == true);

        return new SetupView
        {
            // 文字大小：存的是百分比
            scale = (double)(value.GetValueOrDefault("textScale")?.number ?? Percent) / Percent,

            // 大按鈕模式：按鈕與輸入框加高到 44；關著時不墊高
            height = value.GetValueOrDefault("bigTargets")?.enabled == true ? Tall : 0,

            contrast = value.GetValueOrDefault("highContrast")?.enabled == true,
            sound = value.GetValueOrDefault("notifySound")?.enabled == true,
            source = $"{value.GetValueOrDefault("source")?.path}",
        };
    }

    #endregion

    #region 基本 CRUD 操作

    /// <summary>平台啟動：套件庫資料夾、封存資料夾還沒有建議值，各寫一列這台電腦的位置（種子資料不寫任何一台電腦的路徑）</summary>
    public Answer Fill()
    {
        var now = DateTime.UtcNow;
        var empty = store.QueryItem(string.Empty).Where(row => row.type == "blank").ToList();

        store.InsertSettingList([.. empty.Select(row => new setting
        {
            type = "fallback",
            setting_key = row.setting_key,
            path = row.setting_key == Library ? store.QueryLibrary() : store.QueryShelf(),
            created_at = now,
            updated_at = now,
        })]);

        return new Answer { kind = "success", message = string.Empty };
    }

    /// <summary>切一個開關、選一個選項、選一個資料夾：值和現在不同才寫一次改值</summary>
    /// <param name="key">哪一項</param>
    /// <param name="on">開關切成什麼；不是開關是 null</param>
    /// <param name="number">選了哪一個數字；不是數字是 null</param>
    /// <param name="path">選了哪一個資料夾；不是路徑或沒選是 null</param>
    /// <param name="startId">是在哪一個動作裡改的（換封存資料夾）：那個動作開始那一筆的流水號，改值帶著它、日誌併成一筆；不在動作裡是 0</param>
    public Answer Change(string key, bool? on, int? number, string? path, int startId)
    {
        // 這一項現在的值
        var held = store.QueryItem(string.Empty).Where(row => row.type == "setting" && row.setting_key == key && row.kind != "info").ToList();
        var now = DateTime.UtcNow;

        // 改了的那一份：送來的值蓋上現在的值；跟現在一樣就不寫
        var changed = held
            .Select(row => new setting
            {
                type = "change",
                setting_key = key,
                enabled = on ?? row.enabled,
                number = number ?? row.number,
                path = string.IsNullOrEmpty(path) ? row.path : path,
                account = store.QueryAccount(),
                start_id = startId > 0 ? startId : null,
                created_at = now,
                updated_at = now,
            })
            .Where(one => held.Any(row => one.enabled != row.enabled || one.number != row.number || one.path != row.path))
            .ToList();

        store.InsertSettingList(changed);

        return held
            .Take(1)
            .Select(_ => new Answer { kind = "success", message = changed.Count > 0 ? "已儲存" : "沒有改變" })
            .DefaultIfEmpty(new Answer { kind = "error", message = "沒有這一項設定" })
            .First();
    }

    /// <summary>回復建議值（一項）：那一項改回資訊部建議的值，也是一次改值</summary>
    /// <param name="key">哪一項</param>
    /// <param name="startId">是在哪一個動作裡改的（換封存資料夾）：那個動作開始那一筆的流水號，改值帶著它、日誌併成一筆；不在動作裡是 0</param>
    public Answer Restore(string key, int startId)
    {
        var now = DateTime.UtcNow;
        var moved = store.QueryItem(string.Empty).Where(row => row.type == "moved" && row.setting_key == key).ToList();

        store.InsertSettingList([.. moved.Select(row => new setting
        {
            type = "change",
            setting_key = key,
            enabled = row.fallback_enabled,
            number = row.fallback_number,
            path = row.fallback_path,
            account = store.QueryAccount(),
            start_id = startId > 0 ? startId : null,
            created_at = now,
            updated_at = now,
        })]);

        return new Answer { kind = "success", message = moved.Count > 0 ? "已回復建議值" : "已經是建議值" };
    }

    /// <summary>全部回復建議值：跟建議的不一樣的那幾項，各寫一次改值改回建議值，再記一次按了全部回復（之後沒再改任何一項，那一顆就寫已回復）</summary>
    /// <param name="startId">這一次在日誌裡開始那一筆的流水號：寫的每一列帶著它，日誌併成一筆；沒寫進去是 0</param>
    public Answer RevertAll(int startId)
    {
        var now = DateTime.UtcNow;
        var account = store.QueryAccount();
        var moved = store.QueryItem(string.Empty).Where(row => row.type == "moved").ToList();

        store.InsertSettingList([.. moved.Select(row => new setting
        {
            type = "change",
            setting_key = row.setting_key,
            enabled = row.fallback_enabled,
            number = row.fallback_number,
            path = row.fallback_path,
            account = account,
            start_id = startId > 0 ? startId : null,
            created_at = now,
            updated_at = now,
        }), new setting
        {
            type = "revert",
            account = account,
            start_id = startId > 0 ? startId : null,
            created_at = now,
            updated_at = now,
        }]);

        return new Answer { kind = "success", message = "已回復" };
    }

    /// <summary>輸入工具金鑰解開一支工具的設定：配得上（簽章、這台電腦、到期日、有沒有這支工具）就記一次解鎖，照現在設的分鐘數開著；配不上回原因</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    /// <param name="code">貼進來的工具金鑰；不留在這台電腦</param>
    /// <param name="startId">這一次解鎖在日誌裡開始那一筆的流水號：記下的解鎖帶著它，日誌併成一筆；沒寫進去是 0</param>
    public Answer Unlock(string toolNo, string code, int startId)
    {
        // 驗這一把
        var check = store.QueryKey(code);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var tool = store.QueryItem(toolNo).Where(row => row.type == "tool").ToList();
        var now = DateTime.UtcNow;

        var faults = new[]
            {
                (Fault: tool.Count == 0, Text: "這支工具已經不在工具目錄裡，可能已經移除了。"),
                (Fault: !check.Readable, Text: "這一串不是工具金鑰，看不懂。整段重新複製貼上一次。"),
                (Fault: check.Readable && !check.Sealed, Text: "這把金鑰的簽章對不上：不是工具金鑰，或內容被改過。"),
                (Fault: check.Sealed && !check.ThisMachine, Text: "這把工具金鑰不是發給這台電腦的。用這台電腦的申請碼重新申請。"),
                (Fault: check.Sealed && check.Expires is null, Text: "這把工具金鑰沒有到期日，不能用。請賣方重發一把。"),
                (Fault: check.Sealed && check.Expires < today, Text: $"這把工具金鑰在 {check.ExpiresText} 到期了。"),
                (Fault: check.Sealed && !check.Tools.Contains(toolNo), Text: $"這把工具金鑰沒有包含 {tool.Select(row => row.label).FirstOrDefault() ?? toolNo}。"),
            }
            .Where(one => one.Fault)
            .Select(one => one.Text)
            .ToList();

        // 配得上：記一次解鎖，分鐘數照現在設的
        store.InsertSettingList([.. tool.Where(_ => faults.Count == 0).Select(row => new setting
        {
            type = "unlock",
            tool_no = toolNo,
            minutes = row.minutes,
            account = store.QueryAccount(),
            start_id = startId > 0 ? startId : null,
            created_at = now,
            updated_at = now,
        })]);

        return faults
            .Take(1)
            .Select(one => new Answer { kind = "error", message = one })
            .DefaultIfEmpty(new Answer { kind = "success", message = "已解鎖" })
            .First();
    }

    /// <summary>調了表格的版面（拖表頭換順序、拉寬、藏欄、凍結、排序）：跟最後存的不一樣才記一次</summary>
    /// <param name="table">哪一張表：log 日誌</param>
    /// <param name="layout">共用表格交出來的版面 JSON</param>
    public Answer Arrange(string table, string layout)
    {
        var now = DateTime.UtcNow;
        var held = store.QueryItem(string.Empty).Where(row => row.type == "layout" && row.setting_key == table).Select(row => row.layout).FirstOrDefault();
        var changed = new[] { layout }.Where(one => one.Length > 0 && one != held).ToList();

        store.InsertSettingList([.. changed.Select(one => new setting { type = "layout", setting_key = table, layout = one, account = store.QueryAccount(), created_at = now, updated_at = now })]);

        return new Answer { kind = "success", message = changed.Count > 0 ? "已儲存" : "沒有改變" };
    }

    /// <summary>鎖定：不等倒數，現在就把那一支工具的設定鎖起來</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    public Answer Lock(string toolNo)
    {
        var now = DateTime.UtcNow;
        var open = store.QueryItem(toolNo).Where(row => row.type == "tool" && row.open == true).ToList();

        store.InsertSettingList([.. open.Select(_ => new setting { type = "lock", tool_no = toolNo, account = store.QueryAccount(), created_at = now, updated_at = now })]);

        return new Answer { kind = "success", message = "已鎖定" };
    }

    #endregion

    #region 對照

    /// <summary>「工具」底下每一節的代碼前綴：tools:工具代碼</summary>
    public const string Tools = "tools";

    /// <summary>套件庫資料夾那一項設定的代碼</summary>
    private const string Library = "source";

    /// <summary>封存資料夾那一項設定的代碼</summary>
    public const string Shelf = "archiveDir";

    /// <summary>倍率是以百分比寫的</summary>
    private const int Percent = 100;

    /// <summary>大按鈕模式開著時控制項至少多高</summary>
    private const double Tall = 44;

    #endregion

    #region 模型

    /// <summary>交給 vw_setting 的：畫面上的狀態；屬性名照 vw_setting 讀的 JSON</summary>
    public class AskItem
    {
        /// <summary>搜尋設定打的字（去頭尾空白）</summary>
        [StringLength(100)]
        public string word { get; set; } = string.Empty;

        /// <summary>選中的那一節；看工具時是 tools:工具代碼</summary>
        [StringLength(262)]
        public string section { get; set; } = string.Empty;

        /// <summary>收起來的那幾個分類</summary>
        public List<string> shut { get; set; } = [];

        /// <summary>看工具時它自己的設定畫面搜到幾項；沒有跟著篩、不是工具那一節是 null</summary>
        public int? found { get; set; }

        /// <summary>這台平台的版本：版本那一項的值</summary>
        [StringLength(50)]
        public string client { get; set; } = string.Empty;
    }

    /// <summary>啟動時與改過設定時讀出來的那一份設定</summary>
    public class SetupView
    {
        /// <summary>文字放大幾倍</summary>
        [Range(1, 1.3)]
        public double scale { get; set; } = 1;

        /// <summary>按鈕與輸入框至少多高；0 是不墊高</summary>
        public double height { get; set; }

        /// <summary>要不要高對比</summary>
        public bool contrast { get; set; }

        /// <summary>通知音效</summary>
        public bool sound { get; set; }

        /// <summary>套件庫資料夾：匯入時一打開停在這裡；長度照資料表欄位的定義</summary>
        [StringLength(32767)]
        public string source { get; set; } = string.Empty;
    }

    /// <summary>設定這一層</summary>
    public class SettingsView
    {
        /// <summary>搜尋框現在的字</summary>
        [StringLength(100)]
        public string query { get; set; } = string.Empty;

        /// <summary>收起來的那幾個分類</summary>
        public List<string> shut { get; set; } = [];

        /// <summary>看工具時那支工具自己的設定畫面；不是工具那一節是 null</summary>
        public object? screen { get; set; }

        /// <summary>選中的那一節</summary>
        [StringLength(262)]
        public string section { get; set; } = string.Empty;

        /// <summary>每一項都是建議值：「全部回復建議值」寫成已回復</summary>
        public bool reverted { get; set; }

        /// <summary>左邊的每一列：分類、節、工具</summary>
        public List<NavItem> nav { get; set; } = [];

        /// <summary>右邊的每一列：節的標題、每一項、使用紀錄</summary>
        public List<PageItem> page { get; set; } = [];

        /// <summary>這一次搜到的每一項平台設定的代碼：一項都沒有就寫「沒有符合的設定」</summary>
        public List<string> matched { get; set; } = [];

        /// <summary>「N 項設定」的 N：平台這次搜到的幾項，看工具時加上那支工具自己的設定畫面搜到的幾項</summary>
        public int count { get; set; }

        /// <summary>看的是一支工具時那一支；其餘是零筆</summary>
        public List<ToolPane> tools { get; set; } = [];
    }

    /// <summary>左邊的一列</summary>
    public class NavItem
    {
        /// <summary>area 分類、section 一節、tool 一支工具</summary>
        [StringLength(7)]
        public string type { get; set; } = string.Empty;

        /// <summary>分類的代碼、節的代碼，或 tools:工具代碼</summary>
        [StringLength(262)]
        public string key { get; set; } = string.Empty;

        /// <summary>寫在畫面上的字</summary>
        [StringLength(50)]
        public string label { get; set; } = string.Empty;

        /// <summary>分類展開著</summary>
        public bool expanded { get; set; }

        /// <summary>選中的那一節</summary>
        public bool chosen { get; set; }

        /// <summary>工具的設定解開著：XAML 換成打開的鎖頭與還剩多久</summary>
        public bool open { get; set; }

        /// <summary>解開著時鎖回的時刻 HH:mm；不倒數</summary>
        [StringLength(5)]
        public string until_text { get; set; } = string.Empty;
    }

    /// <summary>右邊的一列</summary>
    public class PageItem
    {
        /// <summary>section 節的標題、setting 一項設定、ledgerhead 使用紀錄的開頭、ledger 一支工具的使用紀錄</summary>
        [StringLength(10)]
        public string type { get; set; } = string.Empty;

        /// <summary>屬於哪一節：點左邊的節就捲到它</summary>
        [StringLength(7)]
        public string section { get; set; } = string.Empty;

        /// <summary>節的標題前面那一段：分類名稱</summary>
        [StringLength(50)]
        public string area_label { get; set; } = string.Empty;

        /// <summary>設定代碼</summary>
        [StringLength(14)]
        public string setting_key { get; set; } = string.Empty;

        /// <summary>toggle 開關、choice 選項、path 資料夾、info 只看</summary>
        [StringLength(6)]
        public string kind { get; set; } = string.Empty;

        /// <summary>節名、設定名稱，或工具名稱</summary>
        [StringLength(50)]
        public string label { get; set; } = string.Empty;

        /// <summary>開關旁邊那一句</summary>
        [StringLength(50)]
        public string inline_text { get; set; } = string.Empty;

        /// <summary>說明；沒有是 null</summary>
        [StringLength(200)]
        public string? note { get; set; }

        /// <summary>寫在名稱下面那一行的說明（開關的那一句與說明接在一起）；沒有是空字串</summary>
        [StringLength(251)]
        public string desc_text { get; set; } = string.Empty;

        /// <summary>只看的那一項值前面的字（例：HelixStudio）；沒有是空字串</summary>
        [StringLength(50)]
        public string info_label { get; set; } = string.Empty;

        /// <summary>只看的那一項帶的文字按鈕（例：開啟資料夾）；沒有是空字串</summary>
        [StringLength(50)]
        public string button { get; set; } = string.Empty;

        /// <summary>這一項上一次沒改成的原因（例：封存檔搬不過去），紅字寫在說明下面；沒有是空字串</summary>
        public string fault_text { get; set; } = string.Empty;

        /// <summary>開關類：開著</summary>
        public bool enabled { get; set; }

        /// <summary>選項類：選的那一個數字</summary>
        public int? number { get; set; }

        /// <summary>路徑類：現在的資料夾</summary>
        [StringLength(32767)]
        public string path { get; set; } = string.Empty;

        /// <summary>路徑類：資訊部建議的資料夾（回復建議值換回去的那一個；封存資料夾要先把封存檔搬過去）</summary>
        [StringLength(32767)]
        public string fallback_path { get; set; } = string.Empty;

        /// <summary>現在的值寫在畫面上的字：開關是開啟或關閉、選項是那個選項的字、路徑是路徑；只看的那一列：版本是 HelixStudio 自己的版本，已封存是封存了哪幾個月</summary>
        [StringLength(32767)]
        public string value_text { get; set; } = string.Empty;

        /// <summary>選項類可以選的每一個值</summary>
        public List<OptionItem> options { get; set; } = [];

        /// <summary>跟資訊部建議的值不一樣：出現「回復建議值」</summary>
        public bool moved { get; set; }

        /// <summary>改過的那一項寫「已儲存 HH:MM」；沒改過、只看的是空字串</summary>
        [StringLength(9)]
        public string saved_text { get; set; } = string.Empty;

        /// <summary>[ledger] 第一次啟用的時刻</summary>
        [StringLength(16)]
        public string activated_text { get; set; } = string.Empty;

        /// <summary>[ledger] 開過幾次</summary>
        public int opens { get; set; }

        /// <summary>[ledger] 最後一次開啟</summary>
        [StringLength(16)]
        public string last_open_text { get; set; } = string.Empty;

        /// <summary>[ledger] 解鎖過幾次</summary>
        public int unlocks { get; set; }

        /// <summary>[ledger] 最後一次解鎖</summary>
        [StringLength(16)]
        public string last_unlock_text { get; set; } = string.Empty;

        /// <summary>[ledger] 金鑰到期</summary>
        [StringLength(10)]
        public string expires_text { get; set; } = string.Empty;
    }

    /// <summary>選項類可以選的一個值</summary>
    public class OptionItem
    {
        /// <summary>存進去的數字</summary>
        public int number { get; set; }

        /// <summary>寫在畫面上的字</summary>
        [StringLength(50)]
        public string value_text { get; set; } = string.Empty;
    }

    /// <summary>看一支工具的設定時那一支</summary>
    public class ToolPane
    {
        /// <summary>工具代碼</summary>
        [StringLength(255)]
        public string tool_no { get; set; } = string.Empty;

        /// <summary>工具名稱：「名稱 的設定鎖著」</summary>
        [StringLength(50)]
        public string label { get; set; } = string.Empty;

        /// <summary>解開幾分鐘：「解鎖 N 分鐘」</summary>
        public int minutes { get; set; }

        /// <summary>解開著</summary>
        public bool open { get; set; }

        /// <summary>解鎖著時到幾點自動鎖定 HH:mm</summary>
        [StringLength(5)]
        public string until_text { get; set; } = string.Empty;

        /// <summary>解鎖著時還剩幾秒：設定頁照它倒數「已解鎖，M:SS 後自動鎖定」，到了重讀；鎖著是 0</summary>
        public int seconds { get; set; }

        /// <summary>上一次解鎖的結果：配不上的原因寫在鎖卡上；沒按過是 null</summary>
        public Answer? answer { get; set; }
    }

    /// <summary>回給畫面的那一句：寫入動作都回這個形狀</summary>
    public class Answer
    {
        /// <summary>success／error／warning／info</summary>
        [StringLength(7)]
        public string kind { get; set; } = string.Empty;

        /// <summary>提示寫什麼</summary>
        public string message { get; set; } = string.Empty;

        /// <summary>換封存資料夾：這個動作在日誌裡開始那一筆的流水號（接著寫的改值帶著它）；其他是 0</summary>
        public int start_id { get; set; }
    }

    #endregion
}
