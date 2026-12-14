namespace HelixStudio.Contract;

/// <summary>工具的設定畫面跟著平台設定的搜尋一起篩</summary>
/// <remarks>
/// 工具的設定畫面（manifest 的 settings 那一個型別）實作這個介面，平台建立畫面之後把搜尋字塞進來；沒實作就是不跟著篩：搜尋時左邊照工具名稱列不列它，「N 項設定」不算它那幾項。
/// 平台在設定頁看這支工具的那一節時，每一次照 vw_setting 重擺（點進這一節、打字、清除搜尋、展開收起、解鎖、鎖定）都先設 <see cref="Search"/>，再讀 <see cref="Found"/>：
/// <list type="bullet">
/// <item>剛建立畫面時平台已經有搜尋字：建立之後第一次就交那個字；畫面還沒顯示出來，也要照這個字篩好、算好 <see cref="Found"/>。</item>
/// <item>清除搜尋、搜尋框是空的：交空字串，每一項都留著。</item>
/// <item>搜尋字對到這支工具的名稱：平台交空字串，整支工具都算搜到（每一項都留著、都算）。</item>
/// <item>同一個字再交一次不必重篩；之後改了哪一項也不重篩（改到不符合的那一項不會在眼前消失），等下一次換字。</item>
/// </list>
/// 比對跟平台那幾項一樣：不分大小寫，每一項的名稱、下面那一行說明、所在那一群的標題、現在的值，有一個含這個字就算搜到。
/// 搜到的只留搜到的那幾項（那一群一項都沒留就連標題收起來）；一項都沒搜到時畫面整頁留著、不寫「沒有符合的設定」，<see cref="Found"/> 是 0。
/// 平台照 <see cref="Found"/> 算：大於 0 就在左邊「工具」底下列這支工具，並把它加進「N 項設定」；是 0 就不列（看著這一節時這一節留著）。
/// <code>
/// // 工具的設定畫面：平台交字就照這個字篩自己那幾項，把搜到幾項交回去
/// public string Search
/// {
///     get => search;
///     set
///     {
///         if (value == search &amp;&amp; DataContext is SetupModel) return;
///
///         search = value;
///         DataContext = service.LoadFound(DataContext as SetupModel ?? service.LoadSetup(), search);
///     }
/// }
///
/// public int Found => (DataContext as SetupModel)?.found ?? 0;
/// </code>
/// </remarks>
public interface ISearch
{
    /// <summary>平台設定這一次的搜尋字（前後的空白去掉）；空字串是不篩，每一項都留著</summary>
    string Search { get; set; }

    /// <summary>照 <see cref="Search"/> 搜到幾項；<see cref="Search"/> 是空字串時是這個畫面一共有幾項，一項都沒搜到是 0</summary>
    int Found { get; }
}
