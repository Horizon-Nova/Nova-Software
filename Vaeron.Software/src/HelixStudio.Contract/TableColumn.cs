namespace HelixStudio.Contract;

/// <summary>共用表格的一欄：表頭寫什麼、格子取資料列的哪一個屬性、怎麼對齊、預設多寬</summary>
/// <remarks>
/// 畫面在 XAML 的 Table.Columns 裡一欄寫一個；XAML 只建得出最外層的型別，所以它不放在 <see cref="Table"/> 的模型區塊裡。
/// 每一個 …Path 都是資料列（Logic 給的模型）上的屬性名稱，可以用點串下去（例：Owner.Name）；沒寫就是不用。
/// </remarks>
public class TableColumn
{
    /// <summary>這一欄的代碼：存版面（順序、寬度、隱藏、凍結、排序）用，改了名稱存過的版面就對不上；沒寫就用 <see cref="Path"/></summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>表頭的字</summary>
    public string Header { get; set; } = string.Empty;

    /// <summary>格子上的字：資料列的哪一個屬性；沒有值寫「—」</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>預設的寬；使用者拉過就照拉過的</summary>
    public double Width { get; set; } = 160;

    /// <summary>數字：表頭與格子靠右、用等寬字</summary>
    public bool Number { get; set; }

    /// <summary>代碼、時間、路徑：用等寬字（靠左）</summary>
    public bool Mono { get; set; }

    /// <summary>認得出是哪一列的那一欄（例：名稱、時間）：沒有欄寫 <see cref="Grow"/> 時由它吃掉剩下的寬；最窄 80，其他欄最窄 40；都沒寫就是第一欄</summary>
    public bool Main { get; set; }

    /// <summary>吃掉剩下的寬的那一欄（例：訊息、路徑）；放不下時先縮它（最窄照 Main 80、其他 40），其他欄才不會被擠到看不見；使用者拉過寬度就照拉過的</summary>
    public bool Grow { get; set; }

    /// <summary>窄的時候藏欄：表格放不下每一欄時，照這個數字一欄一欄藏（大的先藏），不縮字；寬了就回來。0 是不藏（認得出是哪一列的那一欄、凍結的欄一律不藏）</summary>
    public int HidePriority { get; set; }

    /// <summary>一開始不顯示；使用者在欄位面板勾了才顯示</summary>
    public bool Hide { get; set; }

    /// <summary>按表頭不排序（例：長篇的訊息）</summary>
    public bool NoSort { get; set; }

    /// <summary>第一次按表頭照小到大排（文字欄常用）；沒寫是大到小</summary>
    public bool Ascending { get; set; }

    /// <summary>表頭滑過看的說明；沒有就不寫</summary>
    public string Tip { get; set; } = string.Empty;

    /// <summary>排序用的值（數字、時間）；沒寫就照格子上的字：開頭是數字的照數字（逗號不算），「—」與空白不論大小排在最後</summary>
    public string SortPath { get; set; } = string.Empty;

    /// <summary>字的顏色：Brush、Color、色碼（#a4262c）或平台的顏色名稱（Danger）；沒有值就跟著那一列</summary>
    public string InkPath { get; set; } = string.Empty;

    /// <summary>true 的格子字加粗</summary>
    public string BoldPath { get; set; } = string.Empty;

    /// <summary>格子滑過看的全文；沒寫就是格子上的字</summary>
    public string TipPath { get; set; } = string.Empty;

    /// <summary>進度 0～100：有值時格子先畫進度條、後面寫字；沒有值只寫字</summary>
    public string BarPath { get; set; } = string.Empty;

    /// <summary>格子是連結：按下去表格發出 <see cref="Table.Linked"/>；沒有值的格子寫「—」不能按</summary>
    public bool Link { get; set; }

    /// <summary>連結格滑過看的那一句，每一列都一樣（例：在黑盒子找它）；沒寫就照 <see cref="TipPath"/>，再沒有就是格子上的字</summary>
    public string LinkTip { get; set; } = string.Empty;

    /// <summary>連結格：這一列的這個屬性有值才是連結，沒有值寫成一般的字（例：資料夾是連結、檔案不是）；沒寫就是每一列都是連結</summary>
    public string LinkPath { get; set; } = string.Empty;

    /// <summary>格子可以直接打字：一直有框，空著時寫 <see cref="Placeholder"/>；按 Enter 或離開時寫回 <see cref="Path"/> 並發出 <see cref="Table.Edited"/>；按 Esc 還原；照這一欄排時照格子現在的值排</summary>
    public bool Edit { get; set; }

    /// <summary>可以打字的格子平常像一般的字（沒有框、透明底），滑鼠移上去疊一層、點進去才出現框；字的位置跟不能打字的格子一樣（整張表每一格都能直接改時用，才不會整面都是框）</summary>
    public bool Quiet { get; set; }

    /// <summary>可以打字的格子打的是秘密（例：密碼）：格子裡只有圓點，表格不知道也不顯示原本的內容。<see cref="Path"/> 是「設了沒」（true 寫八個圓點，false 寫 <see cref="Placeholder"/>）；
    /// 點進去是空的（寫 <see cref="Typing"/>），有打字才在 Enter 或離開時發出 <see cref="Table.Edited"/>（<see cref="Table.Act.Text"/> 是打的字，不寫回資料列）；沒打字就不動</summary>
    public bool Secret { get; set; }

    /// <summary>秘密的格子點進去、還沒打字時寫的範例（例：新的密碼）</summary>
    public string Typing { get; set; } = string.Empty;

    /// <summary>可以打字的格子這一列暫時不能打（true）；連結格這一列暫時不能按（true，字轉灰）</summary>
    public string OffPath { get; set; } = string.Empty;

    /// <summary>可以打字的格子這一列打的字被擋下、沒存（true）：框線轉紅，格子留著打的字</summary>
    public string BadPath { get; set; } = string.Empty;

    /// <summary>可以打字的格子空著時寫的範例（例：/home/user/upload）；沒寫是「—」</summary>
    public string Placeholder { get; set; } = "—";

    /// <summary>存版面、找欄用的代碼</summary>
    internal string Id => Key.Length > 0 ? Key : Path;
}
