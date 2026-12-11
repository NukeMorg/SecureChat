using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using SecureChat.Core;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>
/// Сообщения: Direct-переписка и канальные сообщения (единая таблица Messages).
/// Сервер видит только шифртекст и метаданные (E2E).
/// </summary>
public interface IMessageRepository
{
    void SaveMessage(string messageId, int senderId, int receiverId,
        string? encryptedKey, string? nonce, string? ciphertext, string? tag,
        string contentType, string? fileName, long fileSize, string? fileTransferId,
        string status = "Sent", string? encryptedKeySelf = null, string? replyToMessageId = null);

    /// <summary>Смена статуса (Delivered/Read) — только получателем сообщения.</summary>
    void UpdateMessageStatus(string messageId, string status, int receiverId);

    /// <summary>Метаданные сообщения для маршрутизации событий edit/delete.</summary>
    (int senderId, int receiverId, string? channelId, string timestamp)? GetMessageInfo(string messageId);

    /// <summary>Редактирование: новый шифртекст + маркер IsEdited.</summary>
    void UpdateMessageContent(string messageId, string nonce, string ciphertext, string tag);

    /// <summary>Soft-delete: DeletedAt, шифртекст сохраняется.</summary>
    void SoftDeleteMessage(string messageId);

    int? GetSenderByMessageId(string messageId);

    /// <summary>
    /// Страница истории Direct-диалога: до limit сообщений старее курсора (по убыванию времени),
    /// признак HasMore для «Загрузить ещё».
    /// </summary>
    (List<HistoryMessage> messages, bool hasMore) GetHistoryPage(
        int user1, int user2, string? beforeTimestamp, int limit);

    /// <summary>Непоставленные сообщения (Status = 'Sent') для push при подключении.</summary>
    List<HistoryMessage> GetPendingMessages(int receiverId);

    /// <summary>Канальное сообщение: ReceiverId = 0 (системный пользователь), ChannelId заполнен.</summary>
    void SaveChannelMessage(string messageId, string channelId, int senderId,
        string? nonce, string? ciphertext, string? tag,
        string contentType, string? fileName, long fileSize, string? fileTransferId,
        long chainIteration, string? replyToMessageId = null);

    /// <summary>Страница истории канала: до limit сообщений старее курсора, по убыванию времени.</summary>
    (List<ChannelMessageDto> messages, bool hasMore) GetChannelHistoryPage(
        string channelId, string? beforeTimestamp, int limit);

    /// <summary>Удаление истории личной переписки между двумя пользователями.</summary>
    void DeleteDirectConversation(int user1, int user2);
}

public sealed class MessageRepository : IMessageRepository
{
    private readonly IDbConnectionFactory _factory;
    private static readonly ILogger Log = Serilog.Log.ForContext<MessageRepository>();

    public MessageRepository(IDbConnectionFactory factory) => _factory = factory;

    public void SaveMessage(string messageId, int senderId, int receiverId,
                            string? encryptedKey, string? nonce, string? ciphertext, string? tag,
                            string contentType, string? fileName, long fileSize, string? fileTransferId,
                            string status = "Sent", string? encryptedKeySelf = null, string? replyToMessageId = null)
    {
        var sw = Stopwatch.StartNew();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO Messages
            (MessageId, SenderId, ReceiverId, EncryptedKey, Nonce, Ciphertext, Tag,
             ContentType, FileName, FileSize, FileTransferId, Timestamp, Status, EncryptedKeySelf, ReplyToMessageId)
            VALUES (@msgId, @sender, @receiver, @encKey, @nonce, @ct, @tag,
                    @ctype, @fname, @fsize, @ftransfer, @time, @status, @encKeySelf, @replyTo)
            -- осознанное поведение (закреплено тестом SaveMessage_DuplicateId_DoesNotOverwrite):
            -- первая запись с MessageId выигрывает, повтор/подделка с тем же id не затирает
            -- сохранённое сообщение. Клиент при ретрае генерирует новый MessageId.
            ON CONFLICT(MessageId) DO NOTHING;";
        cmd.Parameters.AddWithValue("@msgId", messageId);
        cmd.Parameters.AddWithValue("@sender", senderId);
        cmd.Parameters.AddWithValue("@receiver", receiverId);
        cmd.Parameters.AddWithValue("@encKey", (object?)encryptedKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@nonce", (object?)nonce ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ct", (object?)ciphertext ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@tag", (object?)tag ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ctype", contentType);
        cmd.Parameters.AddWithValue("@fname", (object?)fileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@fsize", fileSize);
        cmd.Parameters.AddWithValue("@ftransfer", (object?)fileTransferId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("@status", status);
        cmd.Parameters.AddWithValue("@encKeySelf", (object?)encryptedKeySelf ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@replyTo", (object?)replyToMessageId ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        sw.Stop();
        if (sw.ElapsedMilliseconds > 100)
            Log.Warning("SaveMessage slow: {DurationMs}ms messageId={MessageId}", sw.ElapsedMilliseconds, messageId);
    }

    public void UpdateMessageStatus(string messageId, string status, int receiverId)
    {
        // статус меняет только получатель: чужой Ack не пометит сообщение Delivered/Read;
        // Read не откатывается обратно в Delivered при гонке Ack'ов
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE Messages SET Status = @status
            WHERE MessageId = @msgId AND ReceiverId = @receiver
              AND (@status != 'Delivered' OR COALESCE(Status, '') != 'Read')";
        cmd.Parameters.AddWithValue("@status", status);
        cmd.Parameters.AddWithValue("@msgId", messageId);
        cmd.Parameters.AddWithValue("@receiver", receiverId);
        cmd.ExecuteNonQuery();
    }

    public (int senderId, int receiverId, string? channelId, string timestamp)? GetMessageInfo(string messageId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT SenderId, ReceiverId, ChannelId, Timestamp FROM Messages WHERE MessageId = @id";
        cmd.Parameters.AddWithValue("@id", messageId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetInt32(0), reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3));
    }

    public void UpdateMessageContent(string messageId, string nonce, string ciphertext, string tag)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE Messages
            SET Nonce = @nonce, Ciphertext = @ct, Tag = @tag,
                IsEdited = 1, EditedAt = @time
            WHERE MessageId = @id";
        cmd.Parameters.AddWithValue("@nonce", nonce);
        cmd.Parameters.AddWithValue("@ct", ciphertext);
        cmd.Parameters.AddWithValue("@tag", tag);
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("@id", messageId);
        cmd.ExecuteNonQuery();
    }

    public void SoftDeleteMessage(string messageId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Messages SET DeletedAt = @time WHERE MessageId = @id";
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("@id", messageId);
        cmd.ExecuteNonQuery();
    }

    public int? GetSenderByMessageId(string messageId)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT SenderId FROM Messages WHERE MessageId = @id";
        cmd.Parameters.AddWithValue("@id", messageId);
        var result = cmd.ExecuteScalar();
        return result != null ? Convert.ToInt32(result) : null;
    }

    public (List<HistoryMessage> messages, bool hasMore) GetHistoryPage(
        int user1, int user2, string? beforeTimestamp, int limit)
    {
        var list = new List<HistoryMessage>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT MessageId, SenderId, ReceiverId, EncryptedKey, EncryptedKeySelf, Nonce, Ciphertext, Tag,
                   ContentType, FileName, FileSize, FileTransferId, Timestamp, Status,
                   ReplyToMessageId, IsEdited, DeletedAt
            FROM Messages
            WHERE ChannelId IS NULL
              AND ((SenderId = @user1 AND ReceiverId = @user2)
                OR (SenderId = @user2 AND ReceiverId = @user1))
              AND (@before IS NULL OR Timestamp < @before)
            ORDER BY Timestamp DESC
            LIMIT @limit";
        cmd.Parameters.AddWithValue("@user1", user1);
        cmd.Parameters.AddWithValue("@user2", user2);
        cmd.Parameters.AddWithValue("@before", (object?)beforeTimestamp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@limit", limit + 1); // +1 для признака HasMore
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (list.Count >= limit) continue; // лишнюю строку читаем только ради HasMore
            list.Add(new HistoryMessage
            {
                MessageId = reader.GetString(0),
                SenderId = reader.GetInt32(1),
                ReceiverId = reader.GetInt32(2),
                EncryptedKey = reader.IsDBNull(3) ? null : reader.GetString(3),
                EncryptedKeySelf = reader.IsDBNull(4) ? null : reader.GetString(4),
                Nonce = reader.IsDBNull(5) ? null : reader.GetString(5),
                Ciphertext = reader.IsDBNull(6) ? null : reader.GetString(6),
                Tag = reader.IsDBNull(7) ? null : reader.GetString(7),
                ContentType = reader.GetString(8),
                FileName = reader.IsDBNull(9) ? null : reader.GetString(9),
                FileSize = reader.GetInt64(10),
                FileTransferId = reader.IsDBNull(11) ? null : reader.GetString(11),
                Timestamp = reader.GetString(12),
                Status = reader.GetString(13),
                ReplyToMessageId = reader.IsDBNull(14) ? null : reader.GetString(14),
                IsEdited = !reader.IsDBNull(15) && reader.GetInt64(15) == 1,
                IsDeleted = !reader.IsDBNull(16)
            });
        }
        bool hasMore = false;
        if (list.Count > 0)
        {
            hasMore = HasOlderDirectMessages(conn, user1, user2, list[^1].Timestamp);
        }
        list.Reverse(); // клиент ожидает по возрастанию времени
        Log.Debug("GetHistoryPage user1={U1} user2={U2} count={Count} hasMore={HasMore}",
            user1, user2, list.Count, hasMore);
        return (list, hasMore);
    }

    public void DeleteDirectConversation(int user1, int user2)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM Messages
            WHERE ChannelId IS NULL
              AND ((SenderId = @u1 AND ReceiverId = @u2) OR (SenderId = @u2 AND ReceiverId = @u1))";
        cmd.Parameters.AddWithValue("@u1", user1);
        cmd.Parameters.AddWithValue("@u2", user2);
        int rows = cmd.ExecuteNonQuery();
        Log.Debug("DeleteDirectConversation user1={U1} user2={U2} deleted={Count}", user1, user2, rows);
    }

    private static bool HasOlderDirectMessages(SqliteConnection conn, int user1, int user2, string oldestTimestamp)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT COUNT(*) FROM Messages
            WHERE ChannelId IS NULL
              AND ((SenderId = @u1 AND ReceiverId = @u2) OR (SenderId = @u2 AND ReceiverId = @u1))
              AND Timestamp < @t";
        cmd.Parameters.AddWithValue("@u1", user1);
        cmd.Parameters.AddWithValue("@u2", user2);
        cmd.Parameters.AddWithValue("@t", oldestTimestamp);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    public List<HistoryMessage> GetPendingMessages(int receiverId)
    {
        var list = new List<HistoryMessage>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT MessageId, SenderId, ReceiverId, EncryptedKey, EncryptedKeySelf,
                   Nonce, Ciphertext, Tag, ContentType, FileName, FileSize,
                   FileTransferId, Timestamp, Status
            FROM Messages
            WHERE ReceiverId = @uid AND Status = 'Sent'
            ORDER BY Timestamp ASC";
        cmd.Parameters.AddWithValue("@uid", receiverId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HistoryMessage
            {
                MessageId = reader.GetString(0),
                SenderId = reader.GetInt32(1),
                ReceiverId = reader.GetInt32(2),
                EncryptedKey = reader.IsDBNull(3) ? null : reader.GetString(3),
                EncryptedKeySelf = reader.IsDBNull(4) ? null : reader.GetString(4),
                Nonce = reader.IsDBNull(5) ? null : reader.GetString(5),
                Ciphertext = reader.IsDBNull(6) ? null : reader.GetString(6),
                Tag = reader.IsDBNull(7) ? null : reader.GetString(7),
                ContentType = reader.GetString(8),
                FileName = reader.IsDBNull(9) ? null : reader.GetString(9),
                FileSize = reader.GetInt64(10),
                FileTransferId = reader.IsDBNull(11) ? null : reader.GetString(11),
                Timestamp = reader.GetString(12),
                Status = reader.GetString(13)
            });
        }
        return list;
    }

    public void SaveChannelMessage(string messageId, string channelId, int senderId,
        string? nonce, string? ciphertext, string? tag,
        string contentType, string? fileName, long fileSize, string? fileTransferId,
        long chainIteration, string? replyToMessageId = null)
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO Messages
            (MessageId, SenderId, ReceiverId, ChannelId, Nonce, Ciphertext, Tag,
             ContentType, FileName, FileSize, FileTransferId, ChainIteration, Timestamp, Status, ReplyToMessageId)
            VALUES (@msgId, @sender, 0, @channel, @nonce, @ct, @tag,
                    @ctype, @fname, @fsize, @ftransfer, @iter, @time, 'Sent', @replyTo)
            ON CONFLICT(MessageId) DO NOTHING;";
        cmd.Parameters.AddWithValue("@msgId", messageId);
        cmd.Parameters.AddWithValue("@sender", senderId);
        cmd.Parameters.AddWithValue("@channel", channelId);
        cmd.Parameters.AddWithValue("@nonce", (object?)nonce ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ct", (object?)ciphertext ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@tag", (object?)tag ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ctype", contentType);
        cmd.Parameters.AddWithValue("@fname", (object?)fileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@fsize", fileSize);
        cmd.Parameters.AddWithValue("@ftransfer", (object?)fileTransferId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@iter", chainIteration);
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("@replyTo", (object?)replyToMessageId ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public (List<ChannelMessageDto> messages, bool hasMore) GetChannelHistoryPage(
        string channelId, string? beforeTimestamp, int limit)
    {
        var list = new List<ChannelMessageDto>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT MessageId, SenderId, ChainIteration, Nonce, Ciphertext, Tag,
                   ContentType, FileName, FileSize, Timestamp, DeletedAt, ReplyToMessageId
            FROM Messages
            WHERE ChannelId = @c AND (@before IS NULL OR Timestamp < @before)
            ORDER BY Timestamp DESC
            LIMIT @limit";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@before", (object?)beforeTimestamp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@limit", limit + 1); // +1 для признака HasMore
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (list.Count >= limit) continue; // лишнюю строку читаем только ради проверки HasMore
            list.Add(new ChannelMessageDto
            {
                MessageId = reader.GetString(0),
                SenderId = reader.GetInt32(1),
                ChainIteration = reader.IsDBNull(2) ? 0 : reader.GetInt64(2),
                Nonce = reader.IsDBNull(3) ? null : reader.GetString(3),
                Ciphertext = reader.IsDBNull(4) ? null : reader.GetString(4),
                Tag = reader.IsDBNull(5) ? null : reader.GetString(5),
                ContentType = reader.GetString(6),
                FileName = reader.IsDBNull(7) ? null : reader.GetString(7),
                FileSize = reader.GetInt64(8),
                Timestamp = reader.GetString(9),
                IsDeleted = !reader.IsDBNull(10),
                ReplyToMessageId = reader.IsDBNull(11) ? null : reader.GetString(11)
            });
        }
        bool hasMore = list.Count > 0 && HasOlderChannelMessages(conn, channelId, list[^1].Timestamp);
        return (list, hasMore);
    }

    private static bool HasOlderChannelMessages(SqliteConnection conn, string channelId, string oldestTimestamp)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Messages WHERE ChannelId = @c AND Timestamp < @t";
        cmd.Parameters.AddWithValue("@c", channelId);
        cmd.Parameters.AddWithValue("@t", oldestTimestamp);
        return (long)cmd.ExecuteScalar()! > 0;
    }
}
