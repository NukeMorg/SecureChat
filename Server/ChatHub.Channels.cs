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

/// <summary>Домен «Каналы» хаба: состав, ключи, канальные сообщения (партиал).</summary>
public partial class ChatHub
{
    // ---------- Каналы ----------

    /// <summary>Менеджер канала: владелец, админ канала или серверный Admin.</summary>
    private bool IsChannelManager(string channelId, int uid) =>
        IsAdmin() ||
        _channels.GetChannelMemberRole(channelId, uid) is "Owner" or "Admin";

    /// <summary>Владелец канала или серверный Admin (назначение админов, снятие админов).</summary>
    private bool IsChannelOwnerLike(string channelId, int uid) =>
        IsAdmin() || _channels.GetChannelOwnerId(channelId) == uid;

    /// <summary>Подключение добавляется в SignalR-группы всех каналов пользователя.</summary>
    private async Task JoinChannelGroups(int userId)
    {
        foreach (var channelId in _channels.GetUserChannelIds(userId))
            await Groups.AddToGroupAsync(Context.ConnectionId, channelId);
    }

    public async Task<CreateChannelResponsePayload> CreateChannel(CreateChannelPayload? p)
    {
        if (UserId is not int uid) return new CreateChannelResponsePayload { Status = "Forbidden" };
        if (p == null || string.IsNullOrWhiteSpace(p.Name) ||
            p.Name.Length > ProtocolLimits.MaxChannelNameLength || Validators.HasControlCharacters(p.Name))
            return new CreateChannelResponsePayload { Status = "InvalidName" };
        if (p.Type is not ("Group" or "Channel"))
            return new CreateChannelResponsePayload { Status = "InvalidType" };

        // анти-сквоттинг: имена каналов глобально уникальны, а ошибка NameExists
        // позволяет probing чужих имён — ограничиваем частоту создания на пользователя
        if (!_rateLimiter.TryAcquire($"create:{uid}",
                ProtocolLimits.MaxChannelCreatesPerWindow,
                TimeSpan.FromMinutes(ProtocolLimits.ChannelCreateWindowMinutes)))
        {
            _log.Warning("Channel creation rate limited userId={UserId}", uid);
            return new CreateChannelResponsePayload { Status = "RateLimit" };
        }

        string? channelId = _channels.CreateChannel(p.Name.Trim(), uid, p.Type);
        if (channelId == null) return new CreateChannelResponsePayload { Status = "NameExists" };

        await Groups.AddToGroupAsync(Context.ConnectionId, channelId);
        WriteAudit(uid, "CreateChannel", null, "Ok");
        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} channelId={ChannelId}",
            "CreateChannel", uid, channelId);

        return new CreateChannelResponsePayload { Status = "Ok", ChannelId = channelId };
    }

    public Task<ChannelListPayload> GetChannels()
    {
        if (UserId is not int uid) return Task.FromResult(new ChannelListPayload());
        return Task.FromResult(new ChannelListPayload { Channels = _channels.GetUserChannels(uid) });
    }

    public Task<ChannelMembersPayload?> GetChannelMembers(JoinChannelPayload? p)
    {
        if (UserId is not int uid || p == null || !_channels.ChannelExists(p.ChannelId))
            return Task.FromResult<ChannelMembersPayload?>(null);
        // серверный Admin видит состав любого канала (починка); остальные — только свои
        if (!IsAdmin() && !_channels.IsChannelMember(p.ChannelId, uid))
            return Task.FromResult<ChannelMembersPayload?>(null);

        var members = _channels.GetChannelMembers(p.ChannelId);
        foreach (var m in members) m.IsOnline = _registry.IsOnline(m.UserId);
        return Task.FromResult<ChannelMembersPayload?>(
            new ChannelMembersPayload { ChannelId = p.ChannelId, Members = members });
    }

    public async Task<SimpleStatusPayload> JoinChannel(JoinChannelPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId) || !_channels.IsChannelMember(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "NotFound" };

        await Groups.AddToGroupAsync(Context.ConnectionId, p.ChannelId);

        // восстановление GroupKey после перезапуска клиента (ключ хранится зашифрованным RSA)
        var key = _channels.GetChannelKey(p.ChannelId, uid);
        if (key.HasValue)
        {
            await Respond("GroupKeyDelivery", new GroupKeyDeliveryPayload
            {
                ChannelId = p.ChannelId, Version = key.Value.version, EncryptedKey = key.Value.encryptedKey
            });
        }
        return new SimpleStatusPayload { Status = "Ok" };
    }

    public async Task<SimpleStatusPayload> LeaveChannel(JoinChannelPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId))
            return new SimpleStatusPayload { Status = "NotFound" };

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, p.ChannelId);
        return new SimpleStatusPayload { Status = "Ok" };
    }

    public async Task<SimpleStatusPayload> AddChannelMember(AddChannelMemberPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId))
            return new SimpleStatusPayload { Status = "NotFound" };
        // серверный Admin управляет составом без членства (починка, см. README);
        // прочие должны быть участниками канала
        if (!IsAdmin() && !_channels.IsChannelMember(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (!IsChannelManager(p.ChannelId, uid)) return new SimpleStatusPayload { Status = "Forbidden" };

        string normUsername = Validators.NormalizeUsername(p.Username);
        if (!Validators.ValidateUsername(normUsername))
            return new SimpleStatusPayload { Status = "InvalidUsername" };

        var target = await _users.GetByUsernameAsync(normUsername);
        if (target == null)
            return new SimpleStatusPayload { Status = "NotFound" };
        if (_channels.IsChannelMember(p.ChannelId, target.Id))
            return new SimpleStatusPayload { Status = "AlreadyMember" };

        _channels.AddChannelMemberToChannel(p.ChannelId, target.Id);

        var targetConns = _registry.GetConnections(target.Id);
        foreach (var connId in targetConns)
            await Groups.AddToGroupAsync(connId, p.ChannelId);

        await Clients.Group(p.ChannelId).SendAsync("ChannelMemberAdded",
            new ChannelMemberAddedPayload { ChannelId = p.ChannelId, UserId = target.Id });

        WriteAudit(uid, "AddChannelMember", target.Id, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} channelId={ChannelId} targetId={TargetId} username={Username}",
            "AddChannelMember", uid, p.ChannelId, target.Id, target.Username);

        return new SimpleStatusPayload { Status = "Ok" };
    }

    /// <summary>Выход текущего пользователя из канала или группы (удаление из состава участников).</summary>
    public async Task<SimpleStatusPayload> ExitChannel(JoinChannelPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId) || !_channels.IsChannelMember(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (uid == _channels.GetChannelOwnerId(p.ChannelId))
            return new SimpleStatusPayload { Status = "CannotRemoveOwner" };

        _channels.RemoveChannelMemberFromChannel(p.ChannelId, uid);
        _channels.DeleteChannelKey(p.ChannelId, uid);

        foreach (var connId in _registry.GetConnections(uid))
            await Groups.RemoveFromGroupAsync(connId, p.ChannelId);

        await Clients.Group(p.ChannelId).SendAsync("ChannelMemberRemoved",
            new ChannelMemberRemovedPayload { ChannelId = p.ChannelId, UserId = uid });

        WriteAudit(uid, "ExitChannel", uid, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} channelId={ChannelId}",
            "ExitChannel", uid, p.ChannelId);

        return new SimpleStatusPayload { Status = "Ok" };
    }

    /// <summary>Полное удаление канала/группы владельцем (или серверным Admin).</summary>
    public async Task<SimpleStatusPayload> DeleteChannel(JoinChannelPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (!IsAdmin() && !_channels.IsChannelMember(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (!IsChannelOwnerLike(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "Forbidden" };

        var members = _channels.GetChannelMembers(p.ChannelId);
        await Clients.Group(p.ChannelId).SendAsync("ChannelDeleted",
            new ChannelDeletedPayload { ChannelId = p.ChannelId });

        foreach (var member in members)
        {
            foreach (var connId in _registry.GetConnections(member.UserId))
                await Groups.RemoveFromGroupAsync(connId, p.ChannelId);
        }

        _channels.DeleteChannel(p.ChannelId);

        WriteAudit(uid, "DeleteChannel", null, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} channelId={ChannelId}",
            "DeleteChannel", uid, p.ChannelId);

        return new SimpleStatusPayload { Status = "Ok" };
    }

    public async Task<SimpleStatusPayload> RemoveChannelMember(RemoveChannelMemberPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId))
            return new SimpleStatusPayload { Status = "NotFound" };
        // симметрично AddChannelMember: серверный Admin — без членства, остальные — участники
        if (!IsAdmin() && !_channels.IsChannelMember(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (!IsChannelManager(p.ChannelId, uid)) return new SimpleStatusPayload { Status = "Forbidden" };
        if (!_channels.IsChannelMember(p.ChannelId, p.UserId))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (p.UserId == _channels.GetChannelOwnerId(p.ChannelId))
            return new SimpleStatusPayload { Status = "CannotRemoveOwner" };
        if (p.UserId == uid)
            return new SimpleStatusPayload { Status = "CannotRemoveSelf" };
        // иерархия: снимать админа канала может только владелец или серверный Admin
        if (_channels.GetChannelMemberRole(p.ChannelId, p.UserId) == "Admin" && !IsChannelOwnerLike(p.ChannelId, uid))
            return new SimpleStatusPayload { Status = "Forbidden" };

        _channels.RemoveChannelMemberFromChannel(p.ChannelId, p.UserId);

        foreach (var connId in _registry.GetConnections(p.UserId))
            await Groups.RemoveFromGroupAsync(connId, p.ChannelId);

        await Clients.Group(p.ChannelId).SendAsync("ChannelMemberRemoved",
            new ChannelMemberRemovedPayload { ChannelId = p.ChannelId, UserId = p.UserId });

        WriteAudit(uid, "RemoveChannelMember", p.UserId, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} channelId={ChannelId} targetId={TargetId}",
            "RemoveChannelMember", uid, p.ChannelId, p.UserId);

        return new SimpleStatusPayload { Status = "Ok" };
    }

    /// <summary>
    /// Доставка GroupKey (зашифрованного RSA получателя) — ретрансляция 1-1 + сохранение
    /// для восстановления после перезапуска. Сервер не видит открытый ключ.
    /// </summary>
    public async Task SendGroupKeyDelivery(GroupKeyDeliveryPayload? p)
    {
        if (UserId is not int uid) return;
        if (p == null || p.TargetId <= 0 || string.IsNullOrEmpty(p.ChannelId) ||
            string.IsNullOrEmpty(p.EncryptedKey) || p.Version < 0) return;
        if (!_channels.IsChannelMember(p.ChannelId, uid) || !_channels.IsChannelMember(p.ChannelId, p.TargetId)) return;

        _channels.SaveChannelKey(p.ChannelId, p.TargetId, p.Version, p.EncryptedKey);

        // Не возвращаем ключ на то же самое соединение (если отправитель сохранял копию для себя),
        // но доставляем на остальные открытые соединения получателя.
        var conns = _registry.GetConnections(p.TargetId)
            .Where(c => c != Context.ConnectionId)
            .ToList();
        if (conns.Count > 0)
        {
            await Clients.Clients(conns).SendAsync("GroupKeyDelivery",
                new GroupKeyDeliveryPayload
                {
                    ChannelId = p.ChannelId, Version = p.Version, EncryptedKey = p.EncryptedKey
                });
        }
        _log.Debug("GroupKey delivered channelId={ChannelId} targetId={TargetId} version={Version}",
            p.ChannelId, p.TargetId, p.Version);
    }

    public async Task SendChannelKeyRotated(ChannelKeyRotatedPayload? p)
    {
        if (UserId is not int uid) return;
        if (p == null || !_channels.IsChannelMember(p.ChannelId, uid)) return;
        // анонсировать ротацию могут менеджеры канала (владелец/админ) или серверный Admin
        if (!IsChannelManager(p.ChannelId, uid)) return;

        await Clients.OthersInGroup(p.ChannelId).SendAsync("ChannelKeyRotated", p);
        WriteAudit(uid, "RotateGroupKey", null, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} channelId={ChannelId} version={Version}",
            "RotateGroupKey", uid, p.ChannelId, p.Version);
    }

    /// <summary>
    /// Назначение/снятие админа канала. Только владелец или серверный Admin;
    /// менять роль владельца запрещено. Состав участников не меняется — ротация ключа не требуется.
    /// </summary>
    public async Task<SimpleStatusPayload> SetChannelMemberRole(SetChannelMemberRolePayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || !_channels.ChannelExists(p.ChannelId) || !_channels.IsChannelMember(p.ChannelId, p.UserId))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (!IsChannelOwnerLike(p.ChannelId, uid)) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p.Role is not ("Admin" or "Member"))
            return new SimpleStatusPayload { Status = "InvalidRole" };
        if (p.UserId == _channels.GetChannelOwnerId(p.ChannelId))
            return new SimpleStatusPayload { Status = "CannotChangeOwnerRole" };

        _channels.SetChannelMemberRole(p.ChannelId, p.UserId, p.Role);

        await Clients.Group(p.ChannelId).SendAsync("ChannelMemberRoleChanged",
            new ChannelMemberRoleChangedPayload { ChannelId = p.ChannelId, UserId = p.UserId, Role = p.Role });

        WriteAudit(uid, "SetChannelMemberRole", p.UserId, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} channelId={ChannelId} targetId={TargetId} role={Role}",
            "SetChannelMemberRole", uid, p.ChannelId, p.UserId, p.Role);

        return new SimpleStatusPayload { Status = "Ok" };
    }

    /// <summary>
    /// Сообщение канала: сохранение и ретрансляция в SignalR-группу.
    /// Сервер видит только шифртекст (AES-GCM на MessageKey из ratchet).
    /// В канале-трансляции (Type = "Channel") публикуют только владелец и админы.
    /// </summary>
    public async Task SendChannelMessage(SendChannelMessagePayload? p)
    {
        if (UserId is not int senderId || p == null) return;
        if (string.IsNullOrEmpty(p.ChannelId) || string.IsNullOrEmpty(p.MessageId) ||
            p.ChainIteration < 0 || p.EncryptedData == null) return;
        if (!_channels.IsChannelMember(p.ChannelId, senderId)) return;
        if (_channels.GetChannelType(p.ChannelId) == "Channel" &&
            _channels.GetChannelMemberRole(p.ChannelId, senderId) is not ("Owner" or "Admin"))
        {
            _log.Warning("Channel message dropped: broadcast channel, sender is not Owner/Admin channelId={ChannelId} senderId={SenderId}",
                p.ChannelId, senderId);
            // не молчим: без ответа клиент уже показал сообщение как отправленное,
            // и оно «теряется» до перезапуска
            await Respond("Error", new SimpleStatusPayload { Status = "Forbidden" });
            return;
        }

        // антиспам: общий лимит с Direct-сообщениями, per-connection
        if (!_rateLimiter.TryAcquire($"msg:{Context.ConnectionId}",
                ProtocolLimits.MaxMessagesPerWindow,
                TimeSpan.FromSeconds(ProtocolLimits.MessageRateWindowSeconds)))
        {
            _log.Warning("Channel message rejected: rate limit senderId={SenderId} channelId={ChannelId}",
                senderId, p.ChannelId);
            await Respond("Error", new SimpleStatusPayload { Status = "MessageRejected" });
            return;
        }

        int maxCipherBase64 = p.ContentType == "File"
            ? ProtocolLimits.MaxCipherBase64File
            : ProtocolLimits.MaxCipherBase64Text;
        if (string.IsNullOrEmpty(p.EncryptedData.Ciphertext) || p.EncryptedData.Ciphertext.Length > maxCipherBase64)
        {
            _log.Warning("Channel message rejected: size limit channelId={ChannelId} messageId={MessageId}",
                p.ChannelId, p.MessageId);
            await Respond("Error", new SimpleStatusPayload { Status = "MessageRejected" });
            return;
        }

        _messages.SaveChannelMessage(p.MessageId, p.ChannelId, senderId,
            p.EncryptedData.Nonce, p.EncryptedData.Ciphertext, p.EncryptedData.Tag,
            p.ContentType, p.FileName, p.FileSize, p.FileTransferId, p.ChainIteration,
            p.ReplyToMessageId);

        await Clients.OthersInGroup(p.ChannelId).SendAsync("IncomingChannelMessage",
            new IncomingChannelMessagePayload
            {
                ChannelId = p.ChannelId,
                SenderId = senderId,
                MessageId = p.MessageId,
                ChainIteration = p.ChainIteration,
                EncryptedData = p.EncryptedData,
                ContentType = p.ContentType,
                FileName = p.FileName,
                FileSize = p.FileSize,
                Timestamp = DateTime.UtcNow.ToString("o"),
                ReplyToMessageId = p.ReplyToMessageId
            });

        _log.Information("Channel message channelId={ChannelId} senderId={SenderId} type={ContentType} size={Size}B messageId={MessageId}",
            p.ChannelId, senderId, p.ContentType, p.FileSize, p.MessageId);
    }

    /// <summary>История канала: курсорная пагинация, до 50 сообщений старее курсора.</summary>
    public Task<ChannelHistoryResponsePayload?> GetChannelHistory(GetChannelHistoryPayload? p)
    {
        if (UserId is not int uid || p == null || !_channels.IsChannelMember(p.ChannelId, uid))
            return Task.FromResult<ChannelHistoryResponsePayload?>(null);

        int limit = p.Limit is > 0 and <= ProtocolLimits.HistoryPageSize ? p.Limit : ProtocolLimits.HistoryPageSize;
        var (messages, hasMore) = _messages.GetChannelHistoryPage(p.ChannelId, p.BeforeTimestamp, limit);
        return Task.FromResult<ChannelHistoryResponsePayload?>(new ChannelHistoryResponsePayload
        {
            ChannelId = p.ChannelId,
            Messages = messages,
            HasMore = hasMore
        });
    }

}
