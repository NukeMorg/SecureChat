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

    [Fact]
    public void Clients_HasUsernameAndDisplayName_AndUniqueCaseInsensitiveIndex()
    {
        using var conn = Factory.OpenConnection();

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = new SqliteCommand("PRAGMA table_info(Clients);", conn))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read()) columns.Add(reader.GetString(1));
        }

        Assert.Contains("Username", columns);
        Assert.Contains("DisplayName", columns);
        Assert.DoesNotContain("UserName", columns);

        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = new SqliteCommand("SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='Clients';", conn))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read()) indexes.Add(reader.GetString(0));
        }

        Assert.Contains("IX_Clients_Username", indexes);

        // Индекс запрещает дубликаты Username даже в разном регистре на уровне БД
        using (var insert1 = new SqliteCommand(
            "INSERT INTO Clients (Email, PasswordHash, Salt, PublicKey, Username, DisplayName) VALUES ('u1@t.local', 'h', 's', 'PK', 'alice_dev', 'Alice');", conn))
            insert1.ExecuteNonQuery();

        using var insertDup = new SqliteCommand(
            "INSERT INTO Clients (Email, PasswordHash, Salt, PublicKey, Username, DisplayName) VALUES ('u2@t.local', 'h', 's', 'PK', 'ALICE_DEV', 'Alice 2');", conn);
        Assert.Throws<SqliteException>(() => insertDup.ExecuteNonQuery());
    }
}
