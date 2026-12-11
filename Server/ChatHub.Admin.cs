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

/// <summary>Домен «Администрирование и аудит» хаба (партиал).</summary>
public partial class ChatHub
{
    // ---------- Администрирование (только Admin, таблица 1.1.3) ----------

    public async Task<SimpleStatusPayload> BanUser(BanUserPayload? p)
    {
        if (!IsAdmin()) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || p.TargetId <= 0 || !_users.UserExists(p.TargetId))
            return new SimpleStatusPayload { Status = "NotFound" };
        if (p.TargetId == UserId)
            return new SimpleStatusPayload { Status = "CannotBanSelf" };
        if (p.Reason.Length > ProtocolLimits.MaxBanReasonLength || Validators.HasControlCharacters(p.Reason))
            return new SimpleStatusPayload { Status = "InvalidReason" };

        int adminId = UserId!.Value;
        _users.SetUserActive(p.TargetId, false);
        _sessions.RevokeAllForUser(p.TargetId); // отзыв сессий при бане

        var targetConns = _registry.GetConnections(p.TargetId).ToList();
        foreach (var connId in targetConns)
        {
            // заблокированный клиент получит событие и отключится сам
            await Clients.Client(connId).SendAsync("Banned", new BannedPayload { Reason = p.Reason });
        }

        // серверное принуждение: отвязываем соединения забаненного от userId —
        // все хаб-методы начнут отвечать Forbidden/игнорировать до отключения клиента
        foreach (var connId in targetConns)
            _registry.Unregister(connId, out _);
        if (targetConns.Count > 0)
            await Clients.AllExcept(targetConns).SendAsync("UserOffline",
                new OnlineStatusPayload { UserId = p.TargetId });

        // при бане — удаление из каналов;
        // Owner каждого канала выполнит ротацию GroupKey по событию ChannelMemberRemoved
        foreach (var channelId in _channels.DeleteUserFromAllChannels(p.TargetId))
        {
            // targetConns захвачен ДО Unregister выше: после анрегистрации реестр пуст,
            // и повторный GetConnections вернул бы пустой список — соединения забаненного
            // остались бы в группах каналов и продолжали получать шифртекст и метаданные
            foreach (var connId in targetConns)
                await Groups.RemoveFromGroupAsync(connId, channelId);
            await Clients.Group(channelId).SendAsync("ChannelMemberRemoved",
                new ChannelMemberRemovedPayload { ChannelId = channelId, UserId = p.TargetId });
        }

        WriteAudit(adminId, "BanUser", p.TargetId, "Ok");
        _log.ForContext("Audit", true).Information("AUDIT {Action} adminId={AdminId} targetId={TargetId}",
            "BanUser", adminId, p.TargetId);

        return new SimpleStatusPayload { Status = "Ok" };
    }

    public Task<SimpleStatusPayload> UnbanUser(UnbanUserPayload? p)
    {
        if (!IsAdmin()) return Task.FromResult(new SimpleStatusPayload { Status = "Forbidden" });
        if (p == null || p.TargetId <= 0 || !_users.UserExists(p.TargetId))
            return Task.FromResult(new SimpleStatusPayload { Status = "NotFound" });

        int adminId = UserId!.Value;
        _users.SetUserActive(p.TargetId, true);

        WriteAudit(adminId, "UnbanUser", p.TargetId, "Ok");
        _log.ForContext("Audit", true).Information("AUDIT {Action} adminId={AdminId} targetId={TargetId}",
            "UnbanUser", adminId, p.TargetId);

        return Task.FromResult(new SimpleStatusPayload { Status = "Ok" });
    }

    public Task<SimpleStatusPayload> ChangeRole(ChangeRolePayload? p)
    {
        if (!IsAdmin()) return Task.FromResult(new SimpleStatusPayload { Status = "Forbidden" });
        if (p == null || p.TargetId <= 0 || !_users.UserExists(p.TargetId))
            return Task.FromResult(new SimpleStatusPayload { Status = "NotFound" });
        if (p.TargetId == UserId)
            // защита от потери последнего Admin
            return Task.FromResult(new SimpleStatusPayload { Status = "CannotChangeOwnRole" });
        if (p.Role is not ("Admin" or "Employee"))
            return Task.FromResult(new SimpleStatusPayload { Status = "InvalidRole" });

        int adminId = UserId!.Value;
        _users.SetUserRole(p.TargetId, p.Role);

        WriteAudit(adminId, "ChangeRole", p.TargetId, "Ok");
        _log.ForContext("Audit", true).Information("AUDIT {Action} adminId={AdminId} targetId={TargetId} role={Role}",
            "ChangeRole", adminId, p.TargetId, p.Role);

        return Task.FromResult(new SimpleStatusPayload { Status = "Ok" });
    }

    /// <summary>Смена пароля: проверка текущего, отзыв всех сессий.</summary>
    public async Task<SimpleStatusPayload> ChangePassword(ChangePasswordPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null) return new SimpleStatusPayload { Status = "Error" };

        if (!_users.VerifyPasswordForUser(uid, p.CurrentPassword, out _))
        {
            WriteAudit(uid, "ChangePassword", uid, "WrongPassword");
            return new SimpleStatusPayload { Status = "WrongPassword" };
        }
        if (p.NewPassword == p.CurrentPassword)
        {
            WriteAudit(uid, "ChangePassword", uid, "SamePassword");
            return new SimpleStatusPayload { Status = "SamePassword" };
        }
        if (!Validators.IsValidPassword(p.NewPassword))
            return new SimpleStatusPayload { Status = "WeakPassword" };

        _users.UpdatePassword(uid, p.NewPassword);
        _sessions.RevokeAllForUser(uid);

        WriteAudit(uid, "ChangePassword", uid, "Ok");
        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId}", "ChangePassword", uid);
        _log.Information("Password changed, all sessions revoked userId={UserId}", uid);

        return new SimpleStatusPayload { Status = "Ok" };
    }


    // ---------- Аудит (просмотр только Admin) ----------

    public Task<AuditLogResponsePayload?> GetAuditLog(GetAuditLogPayload? p)
    {
        if (!IsAdmin()) return Task.FromResult<AuditLogResponsePayload?>(null);

        int limit = p is { Limit: > 0 and <= ProtocolLimits.MaxAuditLogLimit } ? p.Limit : ProtocolLimits.DefaultAuditLogLimit;
        int offset = p is { Offset: > 0 } ? p.Offset : 0;

        return Task.FromResult<AuditLogResponsePayload?>(new AuditLogResponsePayload
        {
            TotalCount = _audit.GetAuditLogCount(),
            Entries = _audit.GetAuditLog(limit, offset)
        });
    }

}
