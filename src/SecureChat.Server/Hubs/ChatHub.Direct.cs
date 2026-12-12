using Microsoft.AspNetCore.SignalR;
using SecureChat.Core;
using SecureChat.Security;
using Serilog;
using ILogger = Serilog.ILogger;
using Serilog.Context;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace SecureChat.Server;

/// <summary>Домен «Direct-переписка» хаба: отправка, ack, история, edit/delete (партиал).</summary>
public partial class ChatHub
{
    // ---------- Direct-чаты ----------

    public async Task SendMessage(SendMessagePayload? p)
    {
        int? senderId = UserId;
        if (senderId == null || p == null) return;

        if (p.ReceiverId <= 0 || string.IsNullOrEmpty(p.MessageId) || p.EncryptedData == null)
        {
            await Respond("Error", new SimpleStatusPayload { Status = "MessageRejected" });
            return;
        }

        // антиспам: не более ProtocolLimits.MaxMessagesPerWindow сообщений за окно на соединение
        if (!_rateLimiter.TryAcquire($"msg:{Context.ConnectionId}",
                ProtocolLimits.MaxMessagesPerWindow,
                TimeSpan.FromSeconds(ProtocolLimits.MessageRateWindowSeconds)))
        {
            _log.Warning("Message rejected: rate limit senderId={SenderId} messageId={MessageId}",
                senderId.Value, p.MessageId);
            await Respond("Error", new SimpleStatusPayload { Status = "MessageRejected" });
            return;
        }

        // получатель должен существовать: иначе FK-ограничение уронит INSERT, а сообщение
        // навсегда останется недоставленным в БД
        if (!_users.UserExists(p.ReceiverId))
        {
            _log.Warning("Message rejected: unknown receiverId={ReceiverId} messageId={MessageId}",
                p.ReceiverId, p.MessageId);
            await Respond("Error", new SimpleStatusPayload { Status = "MessageRejected" });
            return;
        }

        // лимиты шифртекста (base64): Text — до 4000 символов UTF-8; File — до 10 МБ до кодирования
        int maxCipherBase64 = p.ContentType == "File"
            ? ProtocolLimits.MaxCipherBase64File
            : ProtocolLimits.MaxCipherBase64Text;
        if (string.IsNullOrEmpty(p.EncryptedData.Ciphertext) || p.EncryptedData.Ciphertext.Length > maxCipherBase64)
        {
            _log.Warning("Message rejected: ciphertext size limit messageId={MessageId} type={ContentType}",
                p.MessageId, p.ContentType);
            await Respond("Error", new SimpleStatusPayload { Status = "MessageRejected" });
            return;
        }

        using (LogContext.PushProperty("CorrelationId", p.MessageId))
        using (LogContext.PushProperty("MessageId", p.MessageId))
        {
            var sw = Stopwatch.StartNew();

            _messages.SaveMessage(p.MessageId, senderId.Value, p.ReceiverId, p.EncryptedKey,
                p.EncryptedData?.Nonce, p.EncryptedData?.Ciphertext, p.EncryptedData?.Tag,
                p.ContentType, p.FileName, p.FileSize, p.FileTransferId, "Sent", p.EncryptedKeySelf,
                p.ReplyToMessageId);
            _users.AddContact(senderId.Value, p.ReceiverId);

            var receiverConns = _registry.GetConnections(p.ReceiverId);
            bool delivered = receiverConns.Count > 0;
            if (delivered)
            {
                await Clients.Clients(receiverConns).SendAsync("IncomingMessage", new IncomingMessagePayload
                {
                    SenderId = senderId.Value,
                    MessageId = p.MessageId,
                    EncryptedKey = p.EncryptedKey,
                    EncryptedData = p.EncryptedData,
                    ContentType = p.ContentType,
                    FileName = p.FileName,
                    FileSize = p.FileSize,
                    FileTransferId = p.FileTransferId,
                    ReplyToMessageId = p.ReplyToMessageId
                });
                await Respond("DeliveryStatus", new DeliveryStatusPayload { MessageId = p.MessageId, Status = "Sent" });
            }
            else
            {
                await Respond("DeliveryStatus", new DeliveryStatusPayload { MessageId = p.MessageId, Status = "UserOffline" });
            }

            sw.Stop();
            var level = sw.ElapsedMilliseconds > 1000 ? Serilog.Events.LogEventLevel.Warning : Serilog.Events.LogEventLevel.Information;
            _log.Write(level, "Message from={Sender} to={Receiver} type={ContentType} size={Size}B delivered={Delivered} in {DurationMs}ms",
                senderId.Value, p.ReceiverId, p.ContentType, p.FileSize, delivered, sw.ElapsedMilliseconds);
        }
    }

    public async Task Ack(AckPayload? p)
    {
        if (UserId is not int uid || p == null) return;
        // Delivered — при получении, Read — при открытии чата
        if (p.Status != "Delivered" && p.Status != "Read") return;

        // статус меняет только получатель: чужой Ack не пометит сообщение прочитанным
        _messages.UpdateMessageStatus(p.MessageId, p.Status, uid);
        var senderId = _messages.GetSenderByMessageId(p.MessageId);
        if (senderId.HasValue)
        {
            var conns = _registry.GetConnections(senderId.Value);
            if (conns.Count > 0)
                await Clients.Clients(conns).SendAsync("DeliveryStatus",
                    new DeliveryStatusPayload { MessageId = p.MessageId, Status = p.Status });
        }
        _log.Debug("Ack {Status} messageId={MessageId}", p.Status, p.MessageId);
    }

    public Task<SimpleStatusPayload> ClearDirectHistory(ClearDirectHistoryPayload? p)
    {
        if (UserId is not int uid) return Task.FromResult(new SimpleStatusPayload { Status = "Forbidden" });
        if (p == null || p.ContactId <= 0) return Task.FromResult(new SimpleStatusPayload { Status = "NotFound" });

        _messages.DeleteDirectConversation(uid, p.ContactId);
        WriteAudit(uid, "ClearDirectHistory", p.ContactId, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} contactId={ContactId}",
            "ClearDirectHistory", uid, p.ContactId);

        return Task.FromResult(new SimpleStatusPayload { Status = "Ok" });
    }

    public Task<HistoryResponsePayload?> GetHistory(GetHistoryRequestPayload? p)
    {
        if (UserId is not int uid || p == null || p.ContactId <= 0)
            return Task.FromResult<HistoryResponsePayload?>(null);

        int limit = p.Limit is > 0 and <= ProtocolLimits.HistoryPageSize ? p.Limit : ProtocolLimits.HistoryPageSize;
        var (messages, hasMore) = _messages.GetHistoryPage(uid, p.ContactId, p.BeforeTimestamp, limit);
        return Task.FromResult<HistoryResponsePayload?>(new HistoryResponsePayload
        {
            ContactId = p.ContactId,
            Messages = messages,
            HasMore = hasMore
        });
    }

    // ---------- Редактирование и удаление ----------

    public async Task<SimpleStatusPayload> EditMessage(EditMessagePayload? p)
    {
        if (UserId is not int uid || p == null || string.IsNullOrEmpty(p.MessageId))
            return new SimpleStatusPayload { Status = "Error" };

        var info = _messages.GetMessageInfo(p.MessageId);
        if (info == null || info.Value.senderId != uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (info.Value.channelId != null)
            return new SimpleStatusPayload { Status = "NotSupported" }; // ratchet каналов не позволяет перешифровать старую итерацию

        // окно редактирования
        var timestamp = DateTime.Parse(info.Value.timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        if (DateTime.UtcNow - timestamp > TimeSpan.FromMinutes(ProtocolLimits.EditWindowMinutes))
        {
            WriteAudit(uid, "EditMessage", info.Value.receiverId, "EditWindowExpired");
            return new SimpleStatusPayload { Status = "EditWindowExpired" };
        }
        if (string.IsNullOrEmpty(p.Ciphertext) || string.IsNullOrEmpty(p.Nonce) || string.IsNullOrEmpty(p.Tag))
            return new SimpleStatusPayload { Status = "Error" };

        _messages.UpdateMessageContent(p.MessageId, p.Nonce, p.Ciphertext, p.Tag);

        var receiverConns = _registry.GetConnections(info.Value.receiverId);
        if (receiverConns.Count > 0)
        {
            await Clients.Clients(receiverConns).SendAsync("MessageEdited", new MessageEditedPayload
            {
                MessageId = p.MessageId,
                Nonce = p.Nonce,
                Ciphertext = p.Ciphertext,
                Tag = p.Tag
            });
        }

        _log.Information("Message edited messageId={MessageId} userId={UserId}", p.MessageId, uid);
        return new SimpleStatusPayload { Status = "Ok" };
    }

    public async Task<SimpleStatusPayload> DeleteMessage(DeleteMessagePayload? p)
    {
        if (UserId is not int uid || p == null || string.IsNullOrEmpty(p.MessageId))
            return new SimpleStatusPayload { Status = "Error" };

        var info = _messages.GetMessageInfo(p.MessageId);
        if (info == null) return new SimpleStatusPayload { Status = "NotFound" };

        bool isAuthor = info.Value.senderId == uid;
        bool isAdmin = IsAdmin();
        // в каналах удалять чужие сообщения могут и менеджеры канала (владелец/админ)
        bool isChannelManager = info.Value.channelId != null && IsChannelManager(info.Value.channelId, uid);
        if (!isAuthor && !isAdmin && !isChannelManager) return new SimpleStatusPayload { Status = "Forbidden" };

        _messages.SoftDeleteMessage(p.MessageId);
        WriteAudit(uid, "DeleteMessage", info.Value.senderId, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} messageId={MessageId} authorId={AuthorId} byAdmin={ByAdmin} byChannelManager={ByChannelManager}",
            "DeleteMessage", uid, p.MessageId, info.Value.senderId, !isAuthor, isChannelManager);

        if (info.Value.channelId != null)
        {
            await Clients.Group(info.Value.channelId).SendAsync("MessageDeleted",
                new MessageDeletedPayload { MessageId = p.MessageId });
        }
        else
        {
            var targets = new List<string>();
            targets.AddRange(_registry.GetConnections(info.Value.receiverId));
            if (!isAuthor) targets.AddRange(_registry.GetConnections(info.Value.senderId));
            if (targets.Count > 0)
                await Clients.Clients(targets.Distinct()).SendAsync("MessageDeleted",
                    new MessageDeletedPayload { MessageId = p.MessageId });
        }

        return new SimpleStatusPayload { Status = "Ok" };
    }

}
