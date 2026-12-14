using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Models.HelixStudio;

namespace HelixStudio.Core;

/// <summary>平台的資料庫：每一個 Store 從這裡開一份，連線是平台啟動時讀一次的那一份（程式帳號 helix_app）</summary>
/// <remarks>每一次連上先 set_config('app.account_id', '', false)：每一張表的列級安全照它認是哪一個帳號；HelixStudio 一台電腦一份、不分帳號，所以是空字串，只看得到帳號是空值的列。
/// 資料庫讀到資料的那一刻也從這裡知道（<see cref="Read"/>）：平台自己的 Store 與每一支工具的 Store 用的是同一份 EF Core，它做完一道查詢就通知，不用計時器、不輪詢。</remarks>
public static class Database
{
    /// <summary>第一次用到就開始聽這個行程裡 EF Core 做完的每一道指令</summary>
    static Database()
    {
        DiagnosticListener.AllListeners.Subscribe(new Queries());
    }

    /// <summary>這個行程裡有一道查詢讀到資料了（平台自己的，或任何一支工具的）；在做那一道查詢的執行緒上通知</summary>
    public static event Action? Read;

    /// <summary>開一份平台的資料庫</summary>
    public static HelixStudioDbContext Open() =>
        new(new DbContextOptionsBuilder<HelixStudioDbContext>()
            .UseNpgsql(App.Connection)
            .AddInterceptors(Session)
            .Options);

    #region 對照

    /// <summary>聽 EF Core 做完的指令：是查詢（LINQ 或自己寫的 SQL 查詢）而且做成了，就通知讀到資料了；寫入、做不成的不算</summary>
    private sealed class Queries : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        /// <summary>行程裡多了一個診斷來源：是 EF Core 的就聽它「指令做完」那一種</summary>
        /// <param name="source">那一個診斷來源</param>
        public void OnNext(DiagnosticListener source)
        {
            if (source.Name == DbLoggerCategory.Name) source.Subscribe(this, name => name == RelationalEventId.CommandExecuted.Name);
        }

        /// <summary>EF Core 做完一道指令</summary>
        /// <param name="done">事件名稱與那一道指令</param>
        public void OnNext(KeyValuePair<string, object?> done)
        {
            if (done.Value is CommandExecutedEventData { CommandSource: CommandSource.LinqQuery or CommandSource.FromSqlQuery }) Read?.Invoke();
        }

        /// <summary>來源不再送了：沒有要收尾的</summary>
        public void OnCompleted()
        {
        }

        /// <summary>來源出錯：沒有要處理的</summary>
        /// <param name="error">那一個錯誤</param>
        public void OnError(Exception error)
        {
        }
    }

    /// <summary>連上之後交代帳號的那一份：每一個 Store 共用</summary>
    private static readonly Account Session = new();

    /// <summary>連上之後交代這一條連線是哪一個帳號</summary>
    private sealed class Account : DbConnectionInterceptor
    {
        /// <summary>同步連上：交代帳號</summary>
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();

            command.CommandText = Sql;
            command.ExecuteNonQuery();
        }

        /// <summary>非同步連上：交代帳號</summary>
        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            using var command = connection.CreateCommand();

            command.CommandText = Sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        /// <summary>這一條連線的帳號：空字串（只看得到帳號是空值的列）</summary>
        private const string Sql = "SELECT set_config('app.account_id', '', false)";
    }

    #endregion
}
