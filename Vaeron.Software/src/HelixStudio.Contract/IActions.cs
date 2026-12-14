namespace HelixStudio.Contract;

/// <summary>工具要把使用者的動作記進日誌</summary>
/// <remarks>
/// 工具的畫面實作這個介面，平台建立畫面之後把日誌塞進來；沒實作就是不需要。
/// 每一個使用者動作記兩筆：開始、做完（成功或失敗）。花多久由資料庫從這兩筆的時刻算，事件、訊息、輸入的字都由 vw_event_log 寫好，日誌頁照它顯示。
/// 寫進日誌的那一列帶著是哪一支工具（平台照塞進來的那一份認，工具不用自己給）、哪一支方法、這一次用了什麼值（輸入）；出錯時那一筆錯誤也帶著同樣的輸入，看得出是在做什麼的時候壞的。
/// 寫不進去（資料庫連不上）時平台把原因掛在畫面頂端，不丟例外給工具：記日誌不會讓工具的動作做不成。
/// <code>
/// // 使用者按下「執行量測」：一個動作一支方法，第一步記開始，最後一步記做完
/// var act = Actions.Start("執行量測", "MeasureLogic.Run", ("條碼", barcode), ("程式", program));
///
/// try
/// {
///     var answer = service.LoadRun(barcode, program);
///
///     // 照結果記做完：成功，或沒做成的原因（不是例外，例：找不到量測程式）
///     new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
///     new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));
/// }
/// catch (Exception error)
/// {
///     // 做到一半出錯：記一筆錯誤（原文、呼叫堆疊、這一次的輸入）與一筆失敗；平台接住沒人處理的錯誤時不會再記一次
///     act.Fail(error);
///     throw;
/// }
/// </code>
/// 輸入只寫看得懂這一次在做什麼的值（例：條碼、檔名、機台）；密碼、工具金鑰這類秘密不要放進來，日誌會被整筆複製給別人看。
/// </remarks>
public interface IActions
{
    /// <summary>平台的日誌：平台建立畫面之後塞進來，記的每一筆都掛在這一支工具底下</summary>
    IActionLog Actions { get; set; }
}

/// <summary>平台的日誌：記使用者的一個動作</summary>
public interface IActionLog
{
    /// <summary>一個動作開始：記一筆「開始」，回這一次；做完一定要呼叫它的 <see cref="IAction.Done"/> 或 <see cref="IAction.Fail(string)"/>、<see cref="IAction.Fail(Exception)"/></summary>
    /// <param name="name">這個動作叫什麼，寫在日誌的訊息上（例：執行量測）；最長 50 個字</param>
    /// <param name="method">由哪一支方法處理：型別.方法（例：MeasureLogic.Run）</param>
    /// <param name="input">這一次用了什麼值：一項一組（名稱, 值），照給的順序寫成「名稱 值；名稱 值」</param>
    IAction Start(string name, string method, params (string Name, string Value)[] input);
}

/// <summary>開始了的一個動作：做完時記一筆；只有第一次呼叫算數，之後的不再記</summary>
public interface IAction
{
    /// <summary>做完、成功：記一筆「成功」（日誌寫花多久）</summary>
    void Done();

    /// <summary>做完、沒做成（不是例外，例：驗不過、找不到）：記一筆「失敗」與原因</summary>
    /// <param name="reason">沒做成的原因，照使用者在畫面上看到的那一句</param>
    void Fail(string reason);

    /// <summary>做到一半出錯：記一筆「錯誤」（原文、整條呼叫堆疊、這一次的輸入）與一筆「失敗」；這個例外再往外丟，平台接住時不會再記一次</summary>
    /// <param name="error">那一個例外</param>
    void Fail(Exception error);
}
