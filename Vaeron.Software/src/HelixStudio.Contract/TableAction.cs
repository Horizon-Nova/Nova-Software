namespace HelixStudio.Contract;

/// <summary>共用表格「工具」選單裡、分隔線底下的一項：這張表自己的動作</summary>
/// <remarks>
/// 新的動作只能加進「工具」選單，不能加在工具列上（工具列的寬度不會因功能增加而變）。
/// 畫面在 XAML 的 Table.Actions 裡一項寫一個；按下去表格發出 <see cref="Table.Acted"/>，<see cref="Table.Act.Key"/> 是這一項的 <see cref="Key"/>。
/// XAML 只建得出最外層的型別，所以它不放在 <see cref="Table"/> 的模型區塊裡。
/// </remarks>
public class TableAction
{
    /// <summary>這一項的代碼：畫面照它認是按了哪一項</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>選單上寫的字；太長就省略，滑過看全文</summary>
    public string Label { get; set; } = string.Empty;
}
