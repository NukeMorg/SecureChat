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

/// <summary>Домен «Профиль и контакты» хаба (партиал).</summary>
public partial class ChatHub
{
    // ---------- Профиль: статус и аватар ----------

    public Task<SimpleStatusPayload> UpdateStatus(UpdateStatusPayload? p)
    {
        if (UserId is not int uid) return Task.FromResult(new SimpleStatusPayload { Status = "Forbidden" });
        if (p == null || p.Status.Length > ProtocolLimits.MaxStatusLength || Validators.HasControlCharacters(p.Status))
            return Task.FromResult(new SimpleStatusPayload { Status = "InvalidStatus" });

        _users.SetUserStatus(uid, p.Status);
        _log.Information("Status updated userId={UserId} length={Length}", uid, p.Status.Length);
        return Task.FromResult(new SimpleStatusPayload { Status = "Ok" });
    }

    public async Task<SimpleStatusPayload> UploadAvatar(UploadAvatarPayload? p)
    {
        if (UserId is not int uid) return new SimpleStatusPayload { Status = "Forbidden" };
        if (p == null || string.IsNullOrEmpty(p.DataBase64))
            return new SimpleStatusPayload { Status = "InvalidAvatar" };
        if (p.DataBase64.Length > ProtocolLimits.MaxAvatarBase64Length) // 2 МБ после декодирования
            return new SimpleStatusPayload { Status = "AvatarTooLarge" };

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(p.DataBase64);
        }
        catch (FormatException)
        {
            return new SimpleStatusPayload { Status = "InvalidAvatar" };
        }
        if (bytes.Length > ProtocolLimits.MaxAvatarBytes)
            return new SimpleStatusPayload { Status = "AvatarTooLarge" };

        // клиент перекодирует в PNG; сервер проверяет магические байты
        byte[] pngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (bytes.Length < pngSignature.Length || !bytes.AsSpan(0, pngSignature.Length).SequenceEqual(pngSignature))
            return new SimpleStatusPayload { Status = "InvalidAvatarFormat" };

        string avatarsDir = Path.Combine(Directory.GetCurrentDirectory(), "avatars");
        Directory.CreateDirectory(avatarsDir);
        string filePath = Path.Combine(avatarsDir, $"{uid}.png");
        await File.WriteAllBytesAsync(filePath, bytes);
        _users.SetAvatarPath(uid, filePath);

        _log.Information("Avatar updated userId={UserId} size={Size}B", uid, bytes.Length);
        return new SimpleStatusPayload { Status = "Ok" };
    }

    /// <summary>Профиль доступен себе и контактам (данные публичны только для контактов).</summary>
    public Task<UserProfileDto?> GetUserProfile(GetUserProfilePayload? p)
    {
        if (UserId is not int uid || p == null || p.TargetId <= 0)
            return Task.FromResult<UserProfileDto?>(null);
        if (p.TargetId != uid && !_users.GetContactIds(uid).Contains(p.TargetId))
            return Task.FromResult<UserProfileDto?>(null);

        var user = _users.GetById(p.TargetId);
        if (user == null)
            return Task.FromResult<UserProfileDto?>(null);

        string? avatarBase64 = null;
        if (user.AvatarPath != null && File.Exists(user.AvatarPath))
        {
            byte[] bytes = File.ReadAllBytes(user.AvatarPath);
            avatarBase64 = Convert.ToBase64String(bytes);
        }

        return Task.FromResult<UserProfileDto?>(new UserProfileDto
        {
            UserId = user.Id,
            Username = user.Username,
            DisplayName = user.DisplayName,
            Status = user.Status,
            Role = user.Role,
            IsOnline = _registry.IsOnline(user.Id),
            AvatarBase64 = avatarBase64
        });
    }


    // ---------- Профиль и контакты ----------

    public Task<ContactListPayload> GetContacts()
    {
        if (UserId is not int userId) return Task.FromResult(new ContactListPayload());

        var profiles = _users.GetContactProfiles(userId);
        var contacts = profiles.Select(u => new UserInfo
        {
            Id = u.Id,
            Username = u.Username,
            DisplayName = u.DisplayName,
            IsOnline = _registry.IsOnline(u.Id)
        }).ToList();

        _log.Debug("GetContacts userId={UserId} count={Count}", userId, contacts.Count);
        return Task.FromResult(new ContactListPayload { Contacts = contacts });
    }

    public Task<PublicKeyResponsePayload> GetPublicKey(GetPublicKeyPayload? p)
    {
        // только аутентифицированное соединение: иначе неаутентифицированный клиент
        // может перебором ID собирать данные пользователей
        if (UserId == null || p == null || p.TargetId <= 0)
            return Task.FromResult(new PublicKeyResponsePayload { Status = "NotFound" });
        string? key = _users.GetPublicKey(p.TargetId);
        return Task.FromResult(new PublicKeyResponsePayload
        { Status = key != null ? "Ok" : "NotFound", TargetId = p.TargetId, PublicKey = key ?? "" });
    }

    public Task<UserInfoResponsePayload> GetUserInfo(GetUserInfoPayload? p)
    {
        if (UserId == null || p == null || p.TargetId <= 0)
            return Task.FromResult(new UserInfoResponsePayload { Status = "NotFound" });
        var user = _users.GetById(p.TargetId);
        return Task.FromResult(new UserInfoResponsePayload
        {
            Status = user != null ? "Ok" : "NotFound",
            UserId = p.TargetId,
            Username = user?.Username ?? "",
            DisplayName = user?.DisplayName ?? ""
        });
    }

    /// <summary>
    /// Публикация/обновление публичного RSA-ключа: вход с нового устройства, где ключи
    /// сгенерированы заново. Без этого сообщения от контактов шифруются старым ключом,
    /// хранящимся на сервере, и новое устройство не может их расшифровать.
    /// </summary>
    public Task<SimpleStatusPayload> UpdatePublicKey(UpdatePublicKeyPayload? p)
    {
        if (UserId is not int uid) return Task.FromResult(new SimpleStatusPayload { Status = "Forbidden" });
        if (p == null || !Validators.IsValidRsaPublicKey(p.PublicKey))
            return Task.FromResult(new SimpleStatusPayload { Status = "InvalidPublicKey" });

        _users.UpdatePublicKey(uid, p.PublicKey);
        WriteAudit(uid, "UpdatePublicKey", uid, "Ok");
        _log.Information("Public key updated userId={UserId}", uid);
        return Task.FromResult(new SimpleStatusPayload { Status = "Ok" });
    }

    public async Task<AddContactResponsePayload> AddContact(AddContactPayload? p)
    {
        int? userId = UserId;
        if (userId == null || p == null)
            return new AddContactResponsePayload { Status = "NotFound" };

        string normUsername = Validators.NormalizeUsername(p.Username);
        if (!Validators.ValidateUsername(normUsername))
        {
            _log.Warning("AddContact: invalid username={Username} (userId={UserId})", p.Username, userId.Value);
            return new AddContactResponsePayload { Status = "InvalidUsername" };
        }

        var target = await _users.GetByUsernameAsync(normUsername);
        if (target == null)
        {
            _log.Warning("AddContact: username={Username} not found (userId={UserId})", normUsername, userId.Value);
            return new AddContactResponsePayload { Status = "NotFound" };
        }

        if (target.Id == userId.Value)
            return new AddContactResponsePayload
            {
                Status = "CannotAddSelf",
                ContactId = target.Id,
                Username = target.Username,
                DisplayName = target.DisplayName
            };

        _users.AddContact(userId.Value, target.Id);

        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} contactId={ContactId} username={Username}",
            "AddContact", userId.Value, target.Id, target.Username);

        bool isOnline = _registry.IsOnline(target.Id);
        if (isOnline)
            await Respond("UserOnline", new OnlineStatusPayload { UserId = target.Id });

        return new AddContactResponsePayload
        {
            Status = "Ok",
            ContactId = target.Id,
            Username = target.Username,
            DisplayName = target.DisplayName,
            PublicKey = target.PublicKey,
            IsOnline = isOnline
        };
    }

    public Task<SimpleStatusPayload> RemoveContact(RemoveContactPayload? p)
    {
        if (UserId is not int uid) return Task.FromResult(new SimpleStatusPayload { Status = "Forbidden" });
        if (p == null || p.ContactId <= 0) return Task.FromResult(new SimpleStatusPayload { Status = "NotFound" });

        _users.RemoveContact(uid, p.ContactId);
        if (p.DeleteHistory)
            _messages.DeleteDirectConversation(uid, p.ContactId);

        WriteAudit(uid, p.DeleteHistory ? "RemoveContactAndDeleteHistory" : "RemoveContact", p.ContactId, "Ok");
        _log.ForContext("Audit", true).Information(
            "AUDIT {Action} userId={UserId} contactId={ContactId} deleteHistory={DeleteHistory}",
            "RemoveContact", uid, p.ContactId, p.DeleteHistory);

        return Task.FromResult(new SimpleStatusPayload { Status = "Ok" });
    }

    public async Task UpdateProfile(UpdateProfilePayload? p)
    {
        int? userId = UserId;
        if (userId == null || p == null) return;

        string trimmed = p.DisplayName?.Trim() ?? "";
        if (!Validators.IsValidDisplayName(trimmed))
        {
            _log.Warning("Profile update rejected: invalid displayName userId={UserId}", userId.Value);
            await Respond("Error", new SimpleStatusPayload { Status = "InvalidDisplayName" });
            return;
        }

        _users.UpdateDisplayName(userId.Value, trimmed);
        string username = _users.GetUsername(userId.Value) ?? "";

        _log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} newDisplayName={NewName}",
            "ProfileUpdate", userId.Value, trimmed);

        var notification = new UserProfileUpdatedPayload
        {
            UserId = userId.Value,
            Username = username,
            DisplayName = trimmed
        };
        var contactConns = _users.GetContactIds(userId.Value).SelectMany(id => _registry.GetConnections(id)).ToList();
        if (contactConns.Count > 0)
            await Clients.Clients(contactConns).SendAsync("UserProfileUpdated", notification);
    }

}
