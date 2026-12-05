using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SecureChat.Core;
using SecureChat.Security;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>Проекция записи пользователя из таблицы Clients.</summary>
public sealed record UserRecord(
    int Id,
    string Username,
    string DisplayName,
    string PublicKey,
    string Status,
    string Role,
    bool IsActive,
    string? AvatarPath);

/// <summary>
/// Учётные записи, профили, публичные ключи и контакты. SQL таблицы Clients/Contacts.
/// </summary>
public interface IUserRepository
{
    /// <summary>Создаёт пользователя; null — почта или username заняты (в т.ч. гонка параллельных регистраций).</summary>
    int? RegisterUser(string email, string password, string username, string? displayName, string publicKey);

    /// <summary>Проверка пароля (с миграцией легаси-хэша на BCrypt); null — неверные учётные данные.</summary>
    (int id, string username, string displayName)? Authenticate(string email, string password);

    Task<UserRecord?> GetByUsernameAsync(string username);
    Task<bool> IsUsernameTakenAsync(string username);
    Task<List<UserRecord>> SearchByUsernameAsync(string query, int limit = 20);
    UserRecord? GetById(int id);
    List<UserRecord> GetContactProfiles(int userId);

    string GetUserRole(int userId);
    void SetUserRole(int userId, string role);
    bool IsUserActive(int userId);
    void SetUserActive(int userId, bool isActive);
    string GetUserStatus(int userId);
    void SetUserStatus(int userId, string status);
    void SetAvatarPath(int userId, string? path);
    string? GetAvatarPath(int userId);

    /// <summary>Проверка текущего пароля (с легаси-обновлением хэша).</summary>
    bool VerifyPasswordForUser(int userId, string password, out string? upgradeHash);

    /// <summary>Сохранение нового BCrypt-хэша пароля (смена пароля).</summary>
    void UpdatePassword(int userId, string newPassword);

    bool UserExists(int id);
    string? GetPublicKey(int id);
    /// <summary>Публикация/обновление публичного RSA-ключа (вход с нового устройства).</summary>
    void UpdatePublicKey(int userId, string publicKey);
    void UpdateDisplayName(int id, string displayName);
    string? GetDisplayName(int id);
    string? GetUsername(int id);

    /// <summary>Симметричная контактная пара, атомарно (одна транзакция).</summary>
    void AddContact(int userId, int contactId);
    /// <summary>Удаление контакта из списка текущего пользователя.</summary>
    void RemoveContact(int userId, int contactId);
    List<int> GetContactIds(int userId);
}

public sealed class UserRepository : IUserRepository
{
    private readonly IDbConnectionFactory _factory;
    private static readonly ILogger Log = Serilog.Log.ForContext<UserRepository>();

    public UserRepository(IDbConnectionFactory factory) => _factory = factory;

    private static (string hash, string salt) HashPassword(string password)
    {
        // Новые хэши — BCrypt; соль хранится внутри строки хэша.
        return (PasswordHasher.Hash(password), string.Empty);
    }

    private void UpgradePasswordHash(int userId, string bcryptHash)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET PasswordHash = @hash, Salt = NULL WHERE Id = @id";
        cmd.Parameters.AddWithValue("@hash", bcryptHash);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
        Log.Debug("Password hash upgraded to BCrypt for userId={UserId}", userId);
    }

    public int? RegisterUser(string email, string password, string username, string? displayName, string publicKey)
    {
        string normEmail = email.Trim().ToLowerInvariant();
        string normUsername = Validators.NormalizeUsername(username);
        if (string.IsNullOrEmpty(normUsername)) return null;

        string finalDisplayName = string.IsNullOrWhiteSpace(displayName)
            ? normUsername
            : displayName.Trim();

        using var conn = _factory.OpenConnection();

        var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = @"
            SELECT COUNT(*) FROM Clients
            WHERE LOWER(Email) = @email OR Username = @username COLLATE NOCASE";
        checkCmd.Parameters.AddWithValue("@email", normEmail);
        checkCmd.Parameters.AddWithValue("@username", normUsername);
        if ((long)checkCmd.ExecuteScalar()! > 0) return null;

        var (hash, salt) = HashPassword(password);
        var insertCmd = conn.CreateCommand();
        insertCmd.CommandText = @"
            INSERT INTO Clients (Email, PasswordHash, Salt, Username, DisplayName, PublicKey)
            VALUES (@email, @hash, @salt, @username, @displayName, @key);
            SELECT last_insert_rowid();";
        insertCmd.Parameters.AddWithValue("@email", normEmail);
        insertCmd.Parameters.AddWithValue("@hash", hash);
        insertCmd.Parameters.AddWithValue("@salt", salt);
        insertCmd.Parameters.AddWithValue("@username", normUsername);
        insertCmd.Parameters.AddWithValue("@displayName", finalDisplayName);
        insertCmd.Parameters.AddWithValue("@key", publicKey);

        try
        {
            int id = Convert.ToInt32(insertCmd.ExecuteScalar());
            Log.Debug("RegisterUser created userId={UserId} username={Username}", id, normUsername);
            return id;
        }
        catch (SqliteException)
        {
            // гонка двух параллельных регистраций: pre-check прошёл, UNIQUE(Email/Username) поймал вторую
            return null;
        }
    }

    public (int id, string username, string displayName)? Authenticate(string email, string password)
    {
        string normEmail = email.Trim().ToLowerInvariant();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Username, DisplayName, PasswordHash, Salt FROM Clients WHERE LOWER(Email) = @email";
        cmd.Parameters.AddWithValue("@email", normEmail);
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            int id = reader.GetInt32(0);
            string username = reader.GetString(1);
            string displayName = reader.GetString(2);
            string hash = reader.GetString(3);
            string salt = reader.IsDBNull(4) ? "" : reader.GetString(4);
            if (PasswordHasher.VerifyAny(password, hash, salt, out string? upgradeHash))
            {
                reader.Close();
                if (upgradeHash != null) UpgradePasswordHash(id, upgradeHash);
                Log.Debug("Authenticate successful for userId={UserId}", id);
                return (id, username, displayName);
            }
        }
        return null;
    }

    public async Task<UserRecord?> GetByUsernameAsync(string username)
    {
        string norm = Validators.NormalizeUsername(username);
        if (string.IsNullOrEmpty(norm)) return null;

        await using var conn = _factory.OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, Username, DisplayName, PublicKey, Status, Role, IsActive, AvatarPath
            FROM Clients
            WHERE Username = @username COLLATE NOCASE AND Id <> 0";
        cmd.Parameters.AddWithValue("@username", norm);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadUserRecord(reader) : null;
    }

    public async Task<bool> IsUsernameTakenAsync(string username)
    {
        string norm = Validators.NormalizeUsername(username);
        if (string.IsNullOrEmpty(norm)) return false;

        await using var conn = _factory.OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Clients WHERE Username = @username COLLATE NOCASE";
        cmd.Parameters.AddWithValue("@username", norm);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync()) > 0;
    }

    public async Task<List<UserRecord>> SearchByUsernameAsync(string query, int limit = 20)
    {
        string norm = Validators.NormalizeUsername(query);
        var list = new List<UserRecord>();
        if (string.IsNullOrEmpty(norm) || limit <= 0) return list;

        string escaped = norm.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        await using var conn = _factory.OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, Username, DisplayName, PublicKey, Status, Role, IsActive, AvatarPath
            FROM Clients
            WHERE Id <> 0 AND IsActive = 1 AND Username LIKE @pattern ESCAPE '\' COLLATE NOCASE
            ORDER BY Username
            LIMIT @limit";
        cmd.Parameters.AddWithValue("@pattern", $"{escaped}%");
        cmd.Parameters.AddWithValue("@limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            list.Add(ReadUserRecord(reader));
        return list;
    }

    public UserRecord? GetById(int id)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, Username, DisplayName, PublicKey, Status, Role, IsActive, AvatarPath
            FROM Clients
            WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadUserRecord(reader) : null;
    }

    public List<UserRecord> GetContactProfiles(int userId)
    {
        var list = new List<UserRecord>();
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT cl.Id, cl.Username, cl.DisplayName, cl.PublicKey, cl.Status, cl.Role, cl.IsActive, cl.AvatarPath
            FROM Contacts c
            JOIN Clients cl ON cl.Id = c.ContactId
            WHERE c.UserId = @uid
            ORDER BY cl.DisplayName, cl.Username";
        cmd.Parameters.AddWithValue("@uid", userId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadUserRecord(reader));
        return list;
    }

    private static UserRecord ReadUserRecord(SqliteDataReader reader) => new(
        Id: reader.GetInt32(0),
        Username: reader.GetString(1),
        DisplayName: reader.GetString(2),
        PublicKey: reader.GetString(3),
        Status: reader.GetString(4),
        Role: reader.GetString(5),
        IsActive: reader.GetInt64(6) == 1,
        AvatarPath: reader.IsDBNull(7) ? null : reader.GetString(7));

    // ---------- Роли, профиль, блокировка ----------

    public string GetUserRole(int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Role FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", userId);
        var result = cmd.ExecuteScalar() as string;
        return string.IsNullOrEmpty(result) ? "Employee" : result;
    }

    public void SetUserRole(int userId, string role)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET Role = @role WHERE Id = @id";
        cmd.Parameters.AddWithValue("@role", role);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    public bool IsUserActive(int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT IsActive FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", userId);
        var result = cmd.ExecuteScalar();
        return result == null || Convert.ToInt64(result) == 1;
    }

    public void SetUserActive(int userId, bool isActive)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET IsActive = @active WHERE Id = @id";
        cmd.Parameters.AddWithValue("@active", isActive ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    public string GetUserStatus(int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Status FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", userId);
        return cmd.ExecuteScalar() as string ?? "";
    }

    public void SetUserStatus(int userId, string status)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET Status = @status WHERE Id = @id";
        cmd.Parameters.AddWithValue("@status", status);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    public void SetAvatarPath(int userId, string? path)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET AvatarPath = @path WHERE Id = @id";
        cmd.Parameters.AddWithValue("@path", (object?)path ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    public string? GetAvatarPath(int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT AvatarPath FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", userId);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Проверка текущего пароля пользователя (с легаси-обновлением хэша).</summary>
    public bool VerifyPasswordForUser(int userId, string password, out string? upgradeHash)
    {
        upgradeHash = null;
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PasswordHash, Salt FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", userId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return false;
        string hash = reader.GetString(0);
        string salt = reader.IsDBNull(1) ? "" : reader.GetString(1);
        return PasswordHasher.VerifyAny(password, hash, salt, out upgradeHash);
    }

    /// <summary>Сохранение нового BCrypt-хэша пароля (смена пароля).</summary>
    public void UpdatePassword(int userId, string newPassword)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET PasswordHash = @hash, Salt = NULL WHERE Id = @id";
        cmd.Parameters.AddWithValue("@hash", PasswordHasher.Hash(newPassword));
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    // ---------- Публичные данные пользователей ----------

    public bool UserExists(int id)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Clients WHERE Id=@id";
        cmd.Parameters.AddWithValue("@id", id);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    public string? GetPublicKey(int id)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PublicKey FROM Clients WHERE Id=@id";
        cmd.Parameters.AddWithValue("@id", id);
        return cmd.ExecuteScalar() as string;
    }

    public void UpdatePublicKey(int userId, string publicKey)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET PublicKey = @key WHERE Id = @id";
        cmd.Parameters.AddWithValue("@key", publicKey);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
        Log.Debug("PublicKey updated userId={UserId}", userId);
    }

    public void UpdateDisplayName(int id, string displayName)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Clients SET DisplayName = @name WHERE Id = @id";
        cmd.Parameters.AddWithValue("@name", displayName);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public string? GetDisplayName(int id)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DisplayName FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        return cmd.ExecuteScalar() as string;
    }

    public string? GetUsername(int id)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Username FROM Clients WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        return cmd.ExecuteScalar() as string;
    }

    // ---------- Контакты ----------

    public void AddContact(int userId, int contactId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;

        cmd.CommandText = "INSERT OR IGNORE INTO Contacts (UserId, ContactId) VALUES (@uid, @cid)";
        cmd.Parameters.AddWithValue("@uid", userId);
        cmd.Parameters.AddWithValue("@cid", contactId);
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT OR IGNORE INTO Contacts (UserId, ContactId) VALUES (@uid2, @cid2)";
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("@uid2", contactId);
        cmd.Parameters.AddWithValue("@cid2", userId);
        cmd.ExecuteNonQuery();

        tx.Commit(); // симметричная пара атомарно: не останется одностороннего контакта
    }

    public void RemoveContact(int userId, int contactId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Contacts WHERE UserId = @uid AND ContactId = @cid";
        cmd.Parameters.AddWithValue("@uid", userId);
        cmd.Parameters.AddWithValue("@cid", contactId);
        cmd.ExecuteNonQuery();
    }

    public List<int> GetContactIds(int userId)
    {
        var ids = new List<int>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ContactId FROM Contacts WHERE UserId = @uid";
        cmd.Parameters.AddWithValue("@uid", userId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetInt32(0));
        return ids;
    }
}
