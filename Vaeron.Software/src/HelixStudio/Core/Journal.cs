using System.Data.Common;
using HelixStudio.Contract;
using HelixStudio.Service;

namespace HelixStudio.Core;

/// <summary>平台的日誌交給工具（與平台自己）的那一份：記使用者的一個動作開始與做完</summary>
/// <remarks>
/// 平台建立工具的畫面時一支工具一份，記的每一筆掛在那一支工具的代碼底下；平台自己的動作用代碼空的那一份（<see cref="App.Actions"/>），平台對著某一支工具的動作（啟用、移除、解鎖它的設定）用掛著那一支代碼的一份。
/// 寫進資料庫交給 LogService；寫不進去（資料庫連不上）就把原因掛在畫面頂端，不丟給做動作的那一端。
/// </remarks>
public class Journal : IActionLog
{
    /// <summary>記的每一筆掛在哪一支工具底下；平台自己是空字串</summary>
    public string ToolNo { get; init; } = string.Empty;

    /// <summary>一個動作開始：記一筆開始，回這一次</summary>
    /// <param name="name">這個動作叫什麼</param>
    /// <param name="method">由哪一支方法處理</param>
    /// <param name="input">這一次用了什麼值</param>
    public IAction Start(string name, string method, params (string Name, string Value)[] input)
    {
        var run = new Run { ToolNo = ToolNo, Name = name, Method = method, Input = [.. input] };

        // 記一筆開始；寫不進去就沒有開始那一筆，做完那一筆照樣記（算不出花多久）
        Kept(() => run.StartId = new LogService().LoadStarted(run.ToolNo, run.Name, run.Method, run.Input));

        return run;
    }

    /// <summary>這個動作開始那一筆的流水號：平台在動作裡寫的工具目錄、設定的列帶著它，日誌把那幾列併進這個動作；開始那一筆沒寫進去是 0</summary>
    /// <param name="act">Start 回的那一次</param>
    public static int StartOf(IAction act) =>
        act is Run run ? run.StartId : 0;

    /// <summary>標在例外上、出錯時在做哪一個動作的那一格</summary>
    private const string ActionKey = "HelixStudio.Action";

    /// <summary>這個錯誤是在哪一個動作裡出的；不在任何動作裡是空字串</summary>
    /// <param name="error">那一個錯誤</param>
    public static string ActionOf(Exception error) =>
        $"{error.Data[ActionKey]}";

    /// <summary>寫一筆日誌：寫不進去（資料庫連不上）就把原因掛到畫面頂端，不讓記日誌把動作弄壞</summary>
    /// <param name="write">那一次寫入</param>
    internal static void Kept(Action write)
    {
        try
        {
            write();
        }
        catch (Exception error) when (error is DbException or InvalidOperationException)
        {
            App.Report(error.Message);
        }
    }

    #region 模型

    /// <summary>開始了的一個動作</summary>
    private sealed class Run : IAction
    {
        /// <summary>哪一支工具；平台自己是空字串</summary>
        public string ToolNo { get; init; } = string.Empty;

        /// <summary>這個動作叫什麼</summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>由哪一支方法處理</summary>
        public string Method { get; init; } = string.Empty;

        /// <summary>這一次用了什麼值</summary>
        public List<(string Name, string Value)> Input { get; init; } = [];

        /// <summary>開始那一筆的流水號；寫不進去是 0</summary>
        public int StartId { get; set; }

        /// <summary>已經記過做完：之後再呼叫不再記</summary>
        private bool ended;

        /// <summary>做完、成功</summary>
        public void Done() =>
            End(() => new LogService().LoadFinished(StartId, ToolNo, Name, Method, Input, true, string.Empty));

        /// <summary>做完、沒做成</summary>
        /// <param name="reason">沒做成的原因</param>
        public void Fail(string reason) =>
            End(() => new LogService().LoadFinished(StartId, ToolNo, Name, Method, Input, false, reason));

        /// <summary>做到一半出錯：一筆錯誤與一筆失敗；這個例外標成記過了，平台接住時不再記</summary>
        /// <param name="error">那一個例外</param>
        public void Fail(Exception error) =>
            End(() =>
            {
                // 出錯時在做哪一個動作：平台接住這個例外時，頂端那一條寫「這個動作」沒有做完
                error.Data[ActionKey] = Name;
                new LogService().LoadFailed(error, new Logic.LogLogic.ActionRun { start_id = StartId, tool_no = ToolNo, action = Name, method = Method, input = Input });
                new LogService().LoadFinished(StartId, ToolNo, Name, Method, Input, false, string.Empty);
            });

        /// <summary>記做完：只有第一次算數</summary>
        /// <param name="write">那一次寫入</param>
        private void End(Action write)
        {
            var first = !ended;

            ended = true;

            new[] { first }.Where(one => one).ToList().ForEach(_ => Kept(write));
        }
    }

    #endregion
}
