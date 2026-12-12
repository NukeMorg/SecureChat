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

/// <summary>Домен «Аутентификация и сессии» хаба (партиал — состояние и хелперы в ChatHub.cs).</summary>
public partial class ChatHub
{
    // ---------- Аутентификация ----------
    // Запрос-ответные методы возвращают payload (typed Invoke) — клиенту не нужны
    // события-подтверждения и ручные таймауты. Push-события (UserOnline/IncomingMessage)
    // отправляются внутри метода: на первый вход клиент не подписан — недоставленные
    // pending-сообщения клиент добирает загрузкой истории при открытии диалога.

    public async Task<SendEmailCodeResponsePayload> SendEmailCode(SendEmailCodePayload? p)
    {
        if (p == null || !Validators.IsValidEmail(p.Email))
            return new SendEmailCodeResponsePayload { Status = "InvalidEmail", Message = "Некорректный адрес почты." };

        if (!_throttle.TryReserveEmailSend(p.Email,
                TimeSpan.FromMinutes(ProtocolLimits.EmailSendWindowMinutes),
                ProtocolLimits.MaxEmailSendsPerWindow))
        {
            _log.Warning("Email code rate limit for {MaskedEmail}", PiiMasker.Email(p.Email));
            return new SendEmailCodeResponsePayload { Status = "RateLimit", Message = "Слишком много запросов. Попробуйте через 15 минут." };
        }

        string code = _email.GenerateVerificationCode();
        _codes.Save(p.Email, code, TimeSpan.FromMinutes(ProtocolLimits.VerificationCodeTtlMinutes));

        bool sent = await _email.SendVerificationCodeAsync(p.Email, code);
        if (sent)
        {
            _log.Information("Verification code sent to {MaskedEmail}", PiiMasker.Email(p.Email));
            return new SendEmailCodeResponsePayload { Status = "Ok", Message = "Код подтверждения отправлен на почту." };
        }

        _log.Error("Failed to send email to {MaskedEmail}", PiiMasker.Email(p.Email));
        return new SendEmailCodeResponsePayload { Status = "SendFailed", Message = "Не удалось отправить письмо." };
    }

    public async Task<LoginResponsePayload> Login(LoginPayload? p)
    {
        // нейтральный ответ без раскрытия причины (анти-enumeration)
        if (p == null || !Validators.IsValidEmail(p.Email))
            return new LoginResponsePayload { Status = "InvalidCredentials" };

        _log.Information("Login attempt for {MaskedEmail}", PiiMasker.Email(p.Email));

        string ip = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (_throttle.IsLoginBlocked(p.Email, ip,
                TimeSpan.FromMinutes(ProtocolLimits.LoginWindowMinutes), ProtocolLimits.MaxLoginAttempts))
        {
            _log.Warning("Login rate limit exceeded for {MaskedEmail} ip={Ip}", PiiMasker.Email(p.Email), ip);
            return new LoginResponsePayload { Status = "RateLimited" };
        }

        var auth = _users.Authenticate(p.Email, p.Password);
        if (auth == null)
        {
            _throttle.RecordFailedLogin(p.Email, ip);
            WriteAudit(null, "FailedLogin", null, "InvalidCredentials");
            _log.Warning("Invalid credentials for {MaskedEmail}", PiiMasker.Email(p.Email));
            return new LoginResponsePayload { Status = "InvalidCredentials" };
        }

        int userId = auth.Value.id;
        string username = auth.Value.username;
        string displayName = auth.Value.displayName;

        if (!_users.IsUserActive(userId))
        {
            WriteAudit(userId, "Login", userId, "Banned");
            _log.Warning("Login rejected: banned userId={UserId}", userId);
            return new LoginResponsePayload { Status = "Banned" };
        }

        // выпуск JWT-сессии: подписанный токен клиенту, строка сессии (jti) — в репозиторий
        string role = _users.GetUserRole(userId);
        var issued = _tokens.Issue(userId, displayName, role);
        _sessions.Create(userId, issued);

        _registry.Register(userId, Context.ConnectionId);
        RememberSessionToken(issued.Token);

        WriteAudit(userId, "Login", userId, "Ok");
        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} success=true", "Login", userId);
        _log.Information("Login successful userId={UserId}", userId);

        await NotifyOnlineStatus(userId);
        await PushPendingMessages(userId);
        await JoinChannelGroups(userId);

        return new LoginResponsePayload
        {
            Status = "Ok", UserId = userId, Username = username, DisplayName = displayName,
            Token = issued.Token, Role = role
        };
    }

    public async Task<RegisterAccountResponsePayload> RegisterAccount(RegisterAccountPayload? p)
    {
        if (p == null || !Validators.IsValidEmail(p.Email))
            return new RegisterAccountResponsePayload { Status = "InvalidEmail" };
        if (!Validators.IsValidPassword(p.Password))
            return new RegisterAccountResponsePayload { Status = "WeakPassword" };

        string normUsername = Validators.NormalizeUsername(p.Username);
        if (!Validators.ValidateUsername(normUsername))
            return new RegisterAccountResponsePayload { Status = "InvalidUsername" };

        string displayName = string.IsNullOrWhiteSpace(p.DisplayName)
            ? normUsername
            : p.DisplayName.Trim();
        if (!Validators.IsValidDisplayName(displayName))
            return new RegisterAccountResponsePayload { Status = "InvalidDisplayName" };

        if (await _users.IsUsernameTakenAsync(normUsername))
            return new RegisterAccountResponsePayload { Status = "UsernameTaken" };

        _log.Information("Registration request for {MaskedEmail} username={Username}", PiiMasker.Email(p.Email), normUsername);

        var verifyResult = _codes.VerifyAndConsume(p.Email, p.Code);
        if (verifyResult == CodeVerifyResult.Invalid)
        {
            _log.Warning("Invalid verification code for {MaskedEmail}", PiiMasker.Email(p.Email));
            return new RegisterAccountResponsePayload { Status = "InvalidCode" };
        }
        if (verifyResult == CodeVerifyResult.Blocked)
        {
            _log.Warning("Verification code attempts exceeded for {MaskedEmail}", PiiMasker.Email(p.Email));
            return new RegisterAccountResponsePayload { Status = "CodeLocked" };
        }
        if (verifyResult == CodeVerifyResult.Expired)
        {
            _log.Warning("Verification code expired for {MaskedEmail}", PiiMasker.Email(p.Email));
            return new RegisterAccountResponsePayload { Status = "CodeExpired" };
        }

        int? regId = _users.RegisterUser(p.Email, p.Password, normUsername, displayName, p.PublicKey);
        if (regId == null)
        {
            if (await _users.IsUsernameTakenAsync(normUsername))
                return new RegisterAccountResponsePayload { Status = "UsernameTaken" };

            _log.Warning("User already exists: {MaskedEmail}", PiiMasker.Email(p.Email));
            return new RegisterAccountResponsePayload { Status = "UserExists" };
        }

        int userId = regId.Value;
        string role = _users.GetUserRole(userId);
        var issued = _tokens.Issue(userId, displayName, role);
        _sessions.Create(userId, issued);

        _registry.Register(userId, Context.ConnectionId);
        RememberSessionToken(issued.Token);

        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} success=true", "Register", userId);
        _log.Information("New user registered userId={UserId} username={Username}", userId, normUsername);

        WriteAudit(userId, "Register", userId, "Ok");

        await NotifyOnlineStatus(userId);

        return new RegisterAccountResponsePayload
        {
            Status = "Ok", AssignedId = userId, Username = normUsername, DisplayName = displayName,
            Token = issued.Token, Role = role
        };
    }

    public async Task<HelloResponsePayload> Hello(HelloPayload? p)
    {
        if (p == null) return new HelloResponsePayload { Status = "UnknownClient" };

        // Идентификация только по JWT: подпись/срок проверяет IJwtTokenService,
        // строку сессии (jti) и активность пользователя — SessionRepository.
        int? userId = string.IsNullOrEmpty(p.Token) ? null : _sessions.Validate(p.Token);

        if (userId == null)
        {
            _log.Warning("Hello rejected: invalid or expired token");
            return new HelloResponsePayload { Status = "UnknownClient" };
        }

        _registry.Register(userId.Value, Context.ConnectionId);
        RememberSessionToken(p.Token);
        var user = _users.GetById(userId.Value);
        string username = user?.Username ?? $"user_{userId.Value}";
        string displayName = user?.DisplayName ?? $"User {userId.Value}";

        _log.Information("Hello: reconnect userId={UserId}", userId.Value);

        await NotifyOnlineStatus(userId.Value);
        await PushPendingMessages(userId.Value);
        await JoinChannelGroups(userId.Value);

        return new HelloResponsePayload
        {
            Status = "Ok", UserId = userId.Value, Username = username, DisplayName = displayName,
            Role = user?.Role ?? _users.GetUserRole(userId.Value)
        };
    }

    public async Task<SimpleStatusPayload> Logout()
    {
        if (_registry.GetUserId(Context.ConnectionId) is not int uid)
            return new SimpleStatusPayload { Status = "Ok" };

        if (Context.Items.TryGetValue(SessionTokenKey, out var tokenObj) && tokenObj is string token)
            _sessions.Revoke(token);

        _registry.Unregister(Context.ConnectionId, out _);
        Context.Items.Remove(SessionTokenKey);

        // соединение не рвём принудительно: клиент отключается сам сразу после ответа.
        // Но выводим его из групп каналов и наблюдаем исключение рассылки —
        // «мёртвое» соединение не должно получать групповые push'и молча
        try
        {
            foreach (var channelId in _channels.GetUserChannelIds(uid))
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, channelId);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to leave channel groups on logout userId={UserId}", uid);
        }

        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId}", "Logout", uid);

        try
        {
            await BroadcastUserOffline(uid);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "UserOffline broadcast failed on logout userId={UserId}", uid);
        }

        return new SimpleStatusPayload { Status = "Ok" };
    }

    private Task BroadcastUserOffline(int userId) =>
        Clients.AllExcept(Context.ConnectionId).SendAsync("UserOffline", new OnlineStatusPayload { UserId = userId });

}
