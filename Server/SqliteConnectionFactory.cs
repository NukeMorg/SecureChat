using Microsoft.Data.Sqlite;
using System;
using System.IO;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>
/// Владелец строки подключения, схемы и миграций SQLite. Репозитории работают только
/// с <see cref="IDbConnectionFactory"/> — DDL в одном месте, а не в God-классе Database.
/// </summary>
public sealed class SqliteConnectionFactory : IDbConnectionFactory
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SqliteConnectionFactory>();

    public string ConnectionString { get; }

    /// <summary>
    /// URL БД из переменной окружения Database__ConnectionString (задание 1.3: конфигурация вне кода).
    /// По умолчанию — файл server.db в текущем каталоге (в Docker CWD = /data, том).
    /// </summary>
    public SqliteConnectionFactory() : this(
        Environment.GetEnvironmentVariable("Database__ConnectionString")
        ?? "Data Source=server.db;Default Timeout=10;")
    {
    }

    public SqliteConnectionFactory(string connectionString)
    {
        ConnectionString = connectionString;
    }

    /// <summary>
    /// Новое открытое соединение с включёнными внешними ключами.
    /// PRAGMA foreign_keys — per-connection (не сохраняется в файле), поэтому применяется
    /// при каждом открытии: в противном случае FK-ограничения схемы были бы декоративными.
    /// </summary>
    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    public void Initialize()
    {
        using var conn = OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            PRAGMA journal_mode = WAL;
            PRAGMA busy_timeout = 5000;
            PRAGMA synchronous = NORMAL;

            CREATE TABLE IF NOT EXISTS Clients (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Email TEXT UNIQUE,
                PasswordHash TEXT,
                Salt TEXT,
                PublicKey TEXT NOT NULL,
                Username TEXT NOT NULL,
                DisplayName TEXT NOT NULL DEFAULT 'User',
                Role TEXT NOT NULL DEFAULT 'Employee',
                IsActive INTEGER NOT NULL DEFAULT 1,
                Status TEXT NOT NULL DEFAULT '',
                AvatarPath TEXT
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Clients_Username ON Clients(Username COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS Messages (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                MessageId TEXT UNIQUE NOT NULL,
                SenderId INTEGER NOT NULL,
                ReceiverId INTEGER NOT NULL,
                EncryptedKey TEXT,
                EncryptedKeySelf TEXT,
                Nonce TEXT,
                Ciphertext TEXT,
                Tag TEXT,
                ContentType TEXT NOT NULL,
                FileName TEXT,
                FileSize INTEGER DEFAULT 0,
                FileTransferId TEXT,
                Timestamp TEXT NOT NULL,
                Status TEXT DEFAULT 'Sent',
                FOREIGN KEY (SenderId) REFERENCES Clients(Id),
                FOREIGN KEY (ReceiverId) REFERENCES Clients(Id)
            );
            CREATE TABLE IF NOT EXISTS Contacts (
                UserId INTEGER NOT NULL,
                ContactId INTEGER NOT NULL,
                PRIMARY KEY (UserId, ContactId),
                FOREIGN KEY (UserId) REFERENCES Clients(Id),
                FOREIGN KEY (ContactId) REFERENCES Clients(Id)
            );
            CREATE TABLE IF NOT EXISTS EmailRateLimits (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Email TEXT NOT NULL,
                LastSentAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_email_rate ON EmailRateLimits(Email, LastSentAt);
            CREATE TABLE IF NOT EXISTS LoginAttempts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Email TEXT NOT NULL,
                IpAddress TEXT NOT NULL,
                AttemptedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_login_attempts ON LoginAttempts(Email, AttemptedAt);";
        cmd.ExecuteNonQuery();

        using (var sysCmd = conn.CreateCommand())
        {
            sysCmd.CommandText = @"
                INSERT OR IGNORE INTO Clients (Id, Email, PasswordHash, Salt, PublicKey, Username, DisplayName, Role, IsActive)
                VALUES (0, 'system@channel.internal', '', '', 'SYSTEM', 'system', 'Channel System', 'System', 0);";
            sysCmd.ExecuteNonQuery();
        }

        Migrate(conn);
        var csb = new SqliteConnectionStringBuilder(ConnectionString);
        Log.Information("Database initialized: {DbPath}", Path.GetFullPath(csb.DataSource));
    }

    /// <summary>Миграции существующей схемы: версии через PRAGMA user_version.</summary>
    private void Migrate(SqliteConnection conn)
    {
        long version = GetUserVersion(conn);

        if (version < 1)
        {
            ApplyV1(conn); // сессии: TTL/ревокация; клиенты: роль/активность/статус/аватар; AuditLog
        }
        if (version < 2)
        {
            ApplyV2(conn); // каналы: Channels/ChannelMembers/ChannelKeys; сообщения: ChannelId и др.
        }
        if (version < 3)
        {
            ApplyV3(conn); // роль HR переименована в Manager (данные + протокол)
        }
        if (version < 4)
        {
            ApplyV4(conn); // сессии: plaintext-токены → JWT (ключ jti)
        }
        if (version < 5)
        {
            ApplyV5(conn); // роль Manager удалена; каналы различают Группа/Канал (трансляция)
        }
        if (version < 6)
        {
            ApplyV6(conn); // коды подтверждения переехали из БД в память (VerificationCodeStore)
        }

        SetUserVersion(conn, Math.Max(version, 6));
    }

    /// <summary>Миграция v3: переименование роли HR → Manager во всех данных.</summary>
    private void ApplyV3(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET Role = 'Manager' WHERE Role = 'HR';";
        int rows = cmd.ExecuteNonQuery();
        Log.Information("Role renamed HR to Manager for {Count} clients", rows);
    }

    /// <summary>
    /// Миграция v4: сессии — plaintext-токены → JWT (первичный ключ jti).
    /// Все старые сессии недействительны — пользователи входят заново.
    /// </summary>
    private void ApplyV4(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DROP TABLE IF EXISTS Sessions;
            CREATE TABLE Sessions (
                Jti TEXT PRIMARY KEY,
                UserId INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                ExpiresAt TEXT NOT NULL,
                FOREIGN KEY (UserId) REFERENCES Clients(Id)
            );";
        cmd.ExecuteNonQuery();
        Log.Information("Sessions migrated to JWT (jti) schema");
    }

    /// <summary>
    /// Миграция v5: роль Manager (и легаси-HR) удалена — пользователи понижены до Employee;
    /// каналы различают тип: 'Group' (пишут все участники) / 'Channel' (публикуют владелец и админы).
    /// Существующие каналы становятся группами — поведение не меняется.
    /// </summary>
    private void ApplyV5(SqliteConnection conn)
    {
        using (var roles = conn.CreateCommand())
        {
            roles.CommandText = "UPDATE Clients SET Role = 'Employee' WHERE Role IN ('Manager', 'HR');";
            int rows = roles.ExecuteNonQuery();
            Log.Information("Role Manager demoted to Employee for {Count} clients", rows);
        }

        TryAddColumn(conn, "Channels", "Type", "TEXT NOT NULL DEFAULT 'Group'");
        Log.Information("Channels extended with Type column (default 'Group')");
    }

    /// <summary>
    /// Миграция v1: роли Admin/HR/Employee, блокировка, статус, аватар,
    /// таблица AuditLog (append-only — триггеры запрещают UPDATE/DELETE).
    /// </summary>
    private void ApplyV1(SqliteConnection conn)
    {
        bool addedExpiresAt = TryAddColumn(conn, "Sessions", "ExpiresAt", "TEXT");
        TryAddColumn(conn, "Sessions", "IsRevoked", "INTEGER NOT NULL DEFAULT 0");
        if (addedExpiresAt)
        {
            using var backfill = conn.CreateCommand();
            backfill.CommandText = "UPDATE Sessions SET ExpiresAt = @e WHERE ExpiresAt IS NULL";
            backfill.Parameters.AddWithValue("@e", DateTime.UtcNow.AddDays(7).ToString("o"));
            backfill.ExecuteNonQuery();
        }

        TryAddColumn(conn, "Clients", "Role", "TEXT NOT NULL DEFAULT 'Employee'");
        TryAddColumn(conn, "Clients", "IsActive", "INTEGER NOT NULL DEFAULT 1");
        TryAddColumn(conn, "Clients", "Status", "TEXT NOT NULL DEFAULT ''");
        TryAddColumn(conn, "Clients", "AvatarPath", "TEXT");

        using (var audit = conn.CreateCommand())
        {
            audit.CommandText = @"
                CREATE TABLE IF NOT EXISTS AuditLog (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp TEXT NOT NULL,
                    ActorId INTEGER,
                    Action TEXT NOT NULL,
                    TargetId INTEGER,
                    Result TEXT NOT NULL DEFAULT 'Ok',
                    IpAddress TEXT NOT NULL DEFAULT '',
                    UserAgent TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS idx_auditlog_time ON AuditLog(Timestamp);
                CREATE INDEX IF NOT EXISTS idx_auditlog_actor ON AuditLog(ActorId);
                CREATE TRIGGER IF NOT EXISTS trg_auditlog_no_update BEFORE UPDATE ON AuditLog
                BEGIN SELECT RAISE(ABORT, 'AuditLog is append-only'); END;
                CREATE TRIGGER IF NOT EXISTS trg_auditlog_no_delete BEFORE DELETE ON AuditLog
                BEGIN SELECT RAISE(ABORT, 'AuditLog is append-only'); END;";
            audit.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Миграция v2: каналы с E2E-групповым ключом.
    /// GroupKey хранится только в зашифрованном виде (RSA 1-1 каждого участника).
    /// </summary>
    private void ApplyV2(SqliteConnection conn)
    {
        using (var channels = conn.CreateCommand())
        {
            channels.CommandText = @"
                CREATE TABLE IF NOT EXISTS Channels (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL UNIQUE,
                    OwnerId INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    FOREIGN KEY (OwnerId) REFERENCES Clients(Id)
                );
                CREATE TABLE IF NOT EXISTS ChannelMembers (
                    ChannelId TEXT NOT NULL,
                    UserId INTEGER NOT NULL,
                    Role TEXT NOT NULL DEFAULT 'Member',
                    JoinedAt TEXT NOT NULL,
                    PRIMARY KEY (ChannelId, UserId),
                    FOREIGN KEY (ChannelId) REFERENCES Channels(Id),
                    FOREIGN KEY (UserId) REFERENCES Clients(Id)
                );
                CREATE INDEX IF NOT EXISTS idx_channelmembers_user ON ChannelMembers(UserId);
                CREATE TABLE IF NOT EXISTS ChannelKeys (
                    ChannelId TEXT NOT NULL,
                    UserId INTEGER NOT NULL,
                    Version INTEGER NOT NULL,
                    EncryptedKey TEXT NOT NULL,
                    PRIMARY KEY (ChannelId, UserId)
                );";
            channels.ExecuteNonQuery();
        }

        TryAddColumn(conn, "Messages", "ChannelId", "TEXT");
        TryAddColumn(conn, "Messages", "ChainIteration", "INTEGER");
        TryAddColumn(conn, "Messages", "ReplyToMessageId", "TEXT");
        TryAddColumn(conn, "Messages", "IsEdited", "INTEGER NOT NULL DEFAULT 0");
        TryAddColumn(conn, "Messages", "EditedAt", "TEXT");
        TryAddColumn(conn, "Messages", "DeletedAt", "TEXT");

        using (var idx = conn.CreateCommand())
        {
            idx.CommandText = @"
                CREATE INDEX IF NOT EXISTS idx_messages_channel ON Messages(ChannelId, Timestamp);";
            idx.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Миграция v6: коды подтверждения хранятся в памяти процесса (VerificationCodeStore),
    /// таблицы EmailVerifications и EmailCodeAttempts больше не нужны.
    /// </summary>
    private void ApplyV6(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DROP TABLE IF EXISTS EmailVerifications;
            DROP TABLE IF EXISTS EmailCodeAttempts;";
        cmd.ExecuteNonQuery();
        Log.Information("Email verification tables dropped (codes moved to in-memory store)");
    }

    private static long GetUserVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return (long)cmd.ExecuteScalar()!;
    }

    private static void SetUserVersion(SqliteConnection conn, long version)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA user_version = {version};";
        cmd.ExecuteNonQuery();
    }

    private static bool TryAddColumn(SqliteConnection conn, string table, string column, string type)
    {
        // таблица может отсутствовать (например, Sessions переезжает в SessionRepository)
        using (var check = conn.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@table";
            check.Parameters.AddWithValue("@table", table);
            if ((long)check.ExecuteScalar()! == 0) return false;
        }

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type};";
            cmd.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase))
        {
            return false; // колонка уже существует
        }
    }
}
