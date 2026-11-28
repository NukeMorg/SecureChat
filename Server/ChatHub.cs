using Microsoft.AspNetCore.SignalR;
using SecureChat.Core;
using SecureChat.Security;
using SecureChat.Server.Auth;
using Serilog;
using ILogger = Serilog.ILogger;
using Serilog.Context;
using System.Diagnostics;
using System.Globalization;

namespace SecureChat.Server;

/// <summary>
/// Хаб Direct-чатов. Аутентификация выполняется методами Login/RegisterAccount/Hello,
/// связка Context.ConnectionId ↔ UserId ведётся в ConnectionRegistry.
/// </summary>
public partial class ChatHub : Hub
{
    private readonly IUserRepository _users;
    private readonly IThrottleRepository _throttle;
    private readonly IMessageRepository _messages;
    private readonly IChannelRepository _channels;
    private readonly IAuditRepository _audit;
    private readonly IEmailService _email;
    private readonly ConnectionRegistry _registry;
    private readonly IJwtTokenService _tokens;
    private readonly ISessionRepository _sessions;
    private readonly IVerificationCodeStore _codes;
    private readonly RateLimiter _rateLimiter;
    private readonly ILogger _log = Serilog.Log.ForContext<ChatHub>();

    public ChatHub(IUserRepository users, IThrottleRepository throttle,
        IMessageRepository messages, IChannelRepository channels, IAuditRepository audit,
        IEmailService email, ConnectionRegistry registry,
        IJwtTokenService tokens, ISessionRepository sessions,
        IVerificationCodeStore codes, RateLimiter rateLimiter)
    {
        _users = users;
        _throttle = throttle;
        _messages = messages;
        _channels = channels;
        _audit = audit;
        _email = email;
        _registry = registry;
        _tokens = tokens;
        _sessions = sessions;
        _codes = codes;
        _rateLimiter = rateLimiter;
    }

    private int? UserId => _registry.GetUserId(Context.ConnectionId);

    private const string SessionTokenKey = "SessionToken";

    private void RememberSessionToken(string? token)
    {
        if (!string.IsNullOrEmpty(token)) Context.Items[SessionTokenKey] = token;
    }

    private string? Role() => UserId is int uid ? _users.GetUserRole(uid) : null;

    private bool IsAdmin() => Role() == "Admin";

    private string ClientIp =>
        Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private void WriteAudit(int? actorId, string action, int? targetId, string result) =>
        _audit.WriteAudit(actorId, action, targetId, result, ClientIp);

    // ---------- Жизненный цикл соединения ----------

    public override Task OnConnectedAsync()
    {
        _log.Debug("Connected connectionId={ConnectionId}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        // per-connection бакет антиспама больше не нужен — иначе он живёт вечно
        _rateLimiter.Reset($"msg:{Context.ConnectionId}");
        if (_registry.Unregister(Context.ConnectionId, out int userId))
        {
            if (exception != null)
                _log.Warning(exception, "Connection dropped userId={UserId} connectionId={ConnectionId}",
                    userId, Context.ConnectionId);
            _log.ForContext("Audit", true).Information(
                "AUDIT {Action} userId={UserId} connectionId={ConnectionId}",
                "Logout", userId, Context.ConnectionId);
            WriteAudit(userId, "Logout", userId, "Ok");
            await Clients.AllExcept(Context.ConnectionId).SendAsync("UserOffline",
                new OnlineStatusPayload { UserId = userId });
        }
        await base.OnDisconnectedAsync(exception);
    }

    // ---------- Вспомогательные ----------

    private Task Respond(string eventName, object payload) =>
        Clients.Caller.SendAsync(eventName, payload);

    private async Task NotifyOnlineStatus(int userId)
    {
        foreach (var contactId in _users.GetContactIds(userId))
        {
            if (_registry.IsOnline(contactId))
                await Respond("UserOnline", new OnlineStatusPayload { UserId = contactId });
        }
        await Clients.AllExcept(Context.ConnectionId).SendAsync("UserOnline",
            new OnlineStatusPayload { UserId = userId });
    }

    private async Task PushPendingMessages(int userId)
    {
        var pending = _messages.GetPendingMessages(userId);
        if (pending.Count == 0) return;

        _log.Information("Pushing {Count} pending messages to userId={UserId}", pending.Count, userId);
        foreach (var hm in pending)
        {
            using (LogContext.PushProperty("MessageId", hm.MessageId))
            {
                try
                {
                    await Respond("IncomingMessage", new IncomingMessagePayload
                    {
                        SenderId = hm.SenderId,
                        MessageId = hm.MessageId,
                        EncryptedKey = hm.EncryptedKey,
                        EncryptedData = new EncryptedData
                        {
                            Nonce = hm.Nonce ?? "",
                            Ciphertext = hm.Ciphertext ?? "",
                            Tag = hm.Tag ?? ""
                        },
                        ContentType = hm.ContentType,
                        FileName = hm.FileName,
                        FileSize = hm.FileSize,
                        FileTransferId = hm.FileTransferId
                    });
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Failed to deliver pending message messageId={MessageId}", hm.MessageId);
                    return;
                }
            }
        }
    }
}
