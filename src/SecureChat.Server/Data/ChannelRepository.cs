using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using SecureChat.Core;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>
/// Каналы: состав участников, роли, зашифрованные GroupKey-копии (таблицы
/// Channels/ChannelMembers/ChannelKeys). Сами сообщения — <see cref="IMessageRepository"/>.
/// </summary>
public interface IChannelRepository
{
    /// <summary>
    /// Создание чата; type — 'Group' (пишут все) или 'Channel' (трансляция: публикуют владелец и админы).
    /// Возвращает null, если имя занято. Канал + запись владельца — атомарно.
    /// </summary>
    string? CreateChannel(string name, int ownerId, string type);

    bool ChannelExists(string channelId);
    string? GetChannelName(string channelId);
    int? GetChannelOwnerId(string channelId);
    /// <summary>Тип чата: 'Group' или 'Channel' (трансляция).</summary>
    string GetChannelType(string channelId);

    /// <summary>Роль пользователя в канале ('Owner'|'Admin'|'Member'); null — не участник.</summary>
    string? GetChannelMemberRole(string channelId, int userId);
    /// <summary>Назначение/снятие админа канала (роль 'Admin' | 'Member').</summary>
    void SetChannelMemberRole(string channelId, int userId, string role);
    bool IsChannelMember(string channelId, int userId);
    void AddChannelMemberToChannel(string channelId, int userId);
    void RemoveChannelMemberFromChannel(string channelId, int userId);

    List<string> GetUserChannelIds(int userId);
    List<ChannelDto> GetUserChannels(int userId);
    List<ChannelMemberDto> GetChannelMembers(string channelId);

    void SaveChannelKey(string channelId, int userId, long version, string encryptedKey);
    (long version, string encryptedKey)? GetChannelKey(string channelId, int userId);
    void DeleteChannelKey(string channelId, int userId);

    /// <summary>Полное удаление канала (ключи, участники, сообщения, запись канала) в одной транзакции.</summary>
    void DeleteChannel(string channelId);

    /// <summary>Удаление пользователя из всех каналов (при бане). Возвращает затронутые каналы.</summary>
    List<string> DeleteUserFromAllChannels(int userId);
}

public sealed class ChannelRepository : IChannelRepository
{
    private readonly IDbConnectionFactory _factory;
    private static readonly ILogger Log = Serilog.Log.ForContext<ChannelRepository>();

    public ChannelRepository(IDbConnectionFactory factory) => _factory = factory;

    public string? CreateChannel(string name, int ownerId, string type)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        string channelId = Guid.NewGuid().ToString();

        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT INTO Channels (Id, Name, OwnerId, CreatedAt, Type)
            VALUES (@id, @name, @owner, @time, @type);";
        cmd.Parameters.AddWithValue("@id", channelId);
        cmd.Parameters.AddWithValue("@name", name);
        cmd.Parameters.AddWithValue("@owner", ownerId);
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("@type", type);
        try
        {
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            return null; // UNIQUE(Name)
        }

        var member = conn.CreateCommand();
        member.Transaction = tx;
        member.CommandText = @"
            INSERT INTO ChannelMembers (ChannelId, UserId, Role, JoinedAt)
            VALUES (@id, @owner, 'Owner', @time);";
        member.Parameters.AddWithValue("@id", channelId);
        member.Parameters.AddWithValue("@owner", ownerId);
        member.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        member.ExecuteNonQuery();

        tx.Commit(); // канал без записи владельца невозможен — обе вставки атомарны
        Log.Debug("Channel created channelId={ChannelId} ownerId={OwnerId} type={Type}", channelId, ownerId, type);
        return channelId;
    }

    public bool ChannelExists(string channelId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Channels WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", channelId);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    public string? GetChannelName(string channelId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Name FROM Channels WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", channelId);
        return cmd.ExecuteScalar() as string;
    }

    public int? GetChannelOwnerId(string channelId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT OwnerId FROM Channels WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", channelId);
        var result = cmd.ExecuteScalar();
        return result == null ? null : Convert.ToInt32(result);
    }

    public string GetChannelType(string channelId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(Type, 'Group') FROM Channels WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", channelId);
        return cmd.ExecuteScalar() as string ?? "Group";
    }

    public string? GetChannelMemberRole(string channelId, int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Role FROM ChannelMembers WHERE ChannelId = @c AND UserId = @u";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        return cmd.ExecuteScalar() as string;
    }

    public void SetChannelMemberRole(string channelId, int userId, string role)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE ChannelMembers SET Role = @role WHERE ChannelId = @c AND UserId = @u";
        cmd.Parameters.AddWithValue("@role", role);
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.ExecuteNonQuery();
    }

    public bool IsChannelMember(string channelId, int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM ChannelMembers WHERE ChannelId = @c AND UserId = @u";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    public void AddChannelMemberToChannel(string channelId, int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT OR IGNORE INTO ChannelMembers (ChannelId, UserId, Role, JoinedAt)
            VALUES (@c, @u, 'Member', @time)";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public void RemoveChannelMemberFromChannel(string channelId, int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ChannelMembers WHERE ChannelId = @c AND UserId = @u";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.ExecuteNonQuery();
    }

    public List<string> GetUserChannelIds(int userId)
    {
        var ids = new List<string>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ChannelId FROM ChannelMembers WHERE UserId = @u";
        cmd.Parameters.AddWithValue("@u", userId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    public List<ChannelDto> GetUserChannels(int userId)
    {
        var list = new List<ChannelDto>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT c.Id, c.Name, c.OwnerId, COALESCE(u.Username, ''),
                   COALESCE(NULLIF(u.DisplayName, ''), u.Username, 'User'),
                   (SELECT COUNT(*) FROM ChannelMembers mm WHERE mm.ChannelId = c.Id),
                   COALESCE(c.Type, 'Group'), m.Role
            FROM Channels c
            JOIN ChannelMembers m ON m.ChannelId = c.Id AND m.UserId = @u
            LEFT JOIN Clients u ON u.Id = c.OwnerId
            ORDER BY c.Name";
        cmd.Parameters.AddWithValue("@u", userId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ChannelDto
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                OwnerId = reader.GetInt32(2),
                OwnerUsername = reader.GetString(3),
                OwnerDisplayName = reader.GetString(4),
                MembersCount = (int)reader.GetInt64(5),
                Type = reader.GetString(6),
                MyRole = reader.GetString(7)
            });
        }
        return list;
    }

    public List<ChannelMemberDto> GetChannelMembers(string channelId)
    {
        var list = new List<ChannelMemberDto>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT m.UserId, COALESCE(c.Username, ''),
                   COALESCE(NULLIF(c.DisplayName, ''), c.Username, 'User'), m.Role
            FROM ChannelMembers m
            LEFT JOIN Clients c ON c.Id = m.UserId
            WHERE m.ChannelId = @c
            ORDER BY m.JoinedAt";
        cmd.Parameters.AddWithValue("@c", channelId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ChannelMemberDto
            {
                UserId = reader.GetInt32(0),
                Username = reader.GetString(1),
                DisplayName = reader.GetString(2),
                Role = reader.GetString(3)
            });
        }
        return list;
    }

    public void SaveChannelKey(string channelId, int userId, long version, string encryptedKey)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO ChannelKeys (ChannelId, UserId, Version, EncryptedKey)
            VALUES (@c, @u, @v, @k)
            ON CONFLICT(ChannelId, UserId) DO UPDATE SET
                Version = excluded.Version, EncryptedKey = excluded.EncryptedKey";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.Parameters.AddWithValue("@v", version);
        cmd.Parameters.AddWithValue("@k", encryptedKey);
        cmd.ExecuteNonQuery();
    }

    public (long version, string encryptedKey)? GetChannelKey(string channelId, int userId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Version, EncryptedKey FROM ChannelKeys WHERE ChannelId = @c AND UserId = @u";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetInt64(0), reader.GetString(1));
    }

    public void DeleteChannelKey(string channelId, int userId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ChannelKeys WHERE ChannelId = @c AND UserId = @u";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteChannel(string channelId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();

        foreach (string sql in new[]
        {
            "DELETE FROM ChannelKeys WHERE ChannelId = @c",
            "DELETE FROM ChannelMembers WHERE ChannelId = @c",
            "DELETE FROM Messages WHERE ChannelId = @c",
            "DELETE FROM Channels WHERE Id = @c"
        })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@c", channelId);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        Log.Debug("Channel deleted channelId={ChannelId}", channelId);
    }

    public List<string> DeleteUserFromAllChannels(int userId)
    {
        var affected = new List<string>();
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();

        var select = conn.CreateCommand();
        select.Transaction = tx;
        select.CommandText = "SELECT ChannelId FROM ChannelMembers WHERE UserId = @u";
        select.Parameters.AddWithValue("@u", userId);
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read()) affected.Add(reader.GetString(0));
        }

        var delete = conn.CreateCommand();
        delete.Transaction = tx;
        delete.CommandText = "DELETE FROM ChannelMembers WHERE UserId = @u";
        delete.Parameters.AddWithValue("@u", userId);
        delete.ExecuteNonQuery();

        tx.Commit(); // список затронутых каналов согласован с фактическим удалением
        return affected;
    }
}
