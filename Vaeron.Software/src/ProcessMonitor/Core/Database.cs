using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Models.HelixStudio;

namespace ProcessMonitor.Core;

/// <summary>軟體監控用的平台資料庫：Store 從這裡開一份，連線字串是平台交給畫面的那一份（程式帳號 helix_app）</summary>
/// <remarks>每一次連上先 set_config('app.account_id', '', false)：monitor 表的列級安全照它認是哪一個帳號；HelixStudio 一台電腦一份、不分帳號，所以是空字串，只看得到帳號是空值的列。</remarks>
public static class Database
{
    /// <summary>開一份平台的資料庫</summary>
    /// <param name="connection">平台資料庫的連線字串</param>
    public static HelixStudioDbContext Open(string connection) =>
        new(new DbContextOptionsBuilder<HelixStudioDbContext>()
            .UseNpgsql(connection)
            .AddInterceptors(Session)
            .Options);

    #region 對照

    /// <summary>連上之後交代帳號的那一份</summary>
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
