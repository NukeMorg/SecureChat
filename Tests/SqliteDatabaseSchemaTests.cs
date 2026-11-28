using Microsoft.Data.Sqlite;
using SecureChat.Server;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Схема и миграции: инициализация фабрики, версии, отсутствие удалённых таблиц.</summary>
public class SqliteDatabaseSchemaTests : DatabaseTestBase
{
    [Fact]
    public void Initialize_CreatesSchemaAndRunsMigrations()
    {
        using var conn = new SqliteConnection(Factory.ConnectionString);
        conn.Open();

        long version = (long)new SqliteCommand("PRAGMA user_version;", conn).ExecuteScalar()!;
        Assert.Equal(6, version);

        var tables = new HashSet<string>();
        using (var cmd = new SqliteCommand("SELECT name FROM sqlite_master WHERE type='table';", conn))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) tables.Add(reader.GetString(0));

        foreach (string expected in new[] { "Clients", "EmailRateLimits",
                 "LoginAttempts", "Messages", "Contacts", "Channels", "ChannelMembers", "ChannelKeys", "AuditLog" })
        {
            Assert.Contains(expected, tables);
        }

        // коды подтверждения переехали в память — таблиц не должно быть (миграция v6)
        Assert.DoesNotContain("EmailVerifications", tables);
        Assert.DoesNotContain("EmailCodeAttempts", tables);
    }

    [Fact]
    public void OpenConnection_EnablesForeignKeys()
    {
        using var conn = Factory.OpenConnection();
        long fk = (long)new SqliteCommand("PRAGMA foreign_keys;", conn).ExecuteScalar()!;
        Assert.Equal(1, fk); // FK реально действуют, а не декоративны
    }

    [Fact]
    public void Migrate_V5_DemotesManagerToEmployee()
    {
        int userId = RegisterTestUser("v5mgr@test.local");
        Users.SetUserRole(userId, "Manager");

        // откат версии схемы до v4: при повторной инициализации применятся миграции v5 и v6
        using (var conn = new SqliteConnection(Factory.ConnectionString))
        {
            conn.Open();
            new SqliteCommand("PRAGMA user_version = 4;", conn).ExecuteNonQuery();
        }

        var reopened = new SqliteConnectionFactory(Factory.ConnectionString);
        reopened.Initialize();
        Assert.Equal("Employee", Users.GetUserRole(userId));
    }
}
