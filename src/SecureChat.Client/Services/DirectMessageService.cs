using System;
using System.Text;
using System.Threading.Tasks;
using SecureChat.Core;
using SecureChat.Crypto;

namespace SecureChat.Client.Services;

/// <summary>
/// Крипто-оркестрация Direct-переписки (RSA-2048 обёртка сессионного ключа + AES-256-GCM):
/// композиция исходящих payload'ов и расшифровка входящих/истории. Тексты и UI — в ViewModel.
/// </summary>
public interface IDirectMessageService
{
    /// <summary>
    /// Готовый payload текстового сообщения. null — не удалось получить публичный ключ получателя.
    /// </summary>
    Task<SendMessagePayload?> ComposeTextAsync(int receiverId, string text,
        string? replyToMessageId, string messageId);

    /// <summary>
    /// Ключевые материалы для отправки файла: RSA-обёртки ключа для получателя и себя +
    /// сессионный ключ для AES-GCM. null — нет публичного ключа получателя.
    /// </summary>
    Task<(string EncryptedKey, string EncryptedKeySelf, byte[] SessionKey)?> PrepareFileAsync(int receiverId);

    /// <summary>Сессионный ключ отправителя: из кэша или RSA-расшифровкой EncryptedKey (кэшируется).</summary>
    byte[]? ResolveIncomingKey(int senderId, string? encryptedKey);

    /// <summary>
    /// Сессионный ключ для записи истории: приоритет ключей из самой записи
    /// (EncryptedKeySelf для своих, EncryptedKey для чужих), иначе кэш диалога.
    /// </summary>
    byte[]? ResolveHistoryKey(int contactId, int selfUserId, int senderId,
        string? encryptedKey, string? encryptedKeySelf);

    /// <summary>AES-256-GCM расшифровка + UTF-8; бросает исключение при неверном теге.</summary>
    string DecryptText(byte[] sessionKey, string nonceB64, string ciphertextB64, string tagB64);
}

public sealed class DirectMessageService : IDirectMessageService
{
    private readonly INetworkService _network;
    private readonly CryptoService _crypto;
    private readonly DialogManager _dialogs;
    private readonly IContactPublicKeyService _publicKeys;
    private readonly ISessionContext _sessions;

    public DirectMessageService(INetworkService network, CryptoService crypto, DialogManager dialogs,
        IContactPublicKeyService publicKeys, ISessionContext sessions)
    {
        _network = network;
        _crypto = crypto;
        _dialogs = dialogs;
        _publicKeys = publicKeys;
        _sessions = sessions;
    }

    private (string PublicKeyPem, string PrivateKeyPem) SelfKeys =>
        _sessions.Current is { } s
            ? (s.PublicKeyPem, s.PrivateKeyPem)
            : throw new InvalidOperationException("Сессия не установлена");

    public async Task<SendMessagePayload?> ComposeTextAsync(int receiverId, string text,
        string? replyToMessageId, string messageId)
    {
        string? pubKey = await _publicKeys.ResolveAsync(receiverId);
        if (pubKey == null) return null;

        byte[] sessionKey = _dialogs.GetOrCreateSessionKey(receiverId);
        byte[] encKey = _crypto.RsaEncrypt(pubKey, sessionKey);
        byte[] encKeySelf = _crypto.RsaEncrypt(SelfKeys.PublicKeyPem, sessionKey);
        var (ct, nonce, tag) = _crypto.AesGcmEncrypt(sessionKey, Encoding.UTF8.GetBytes(text));

        return new SendMessagePayload
        {
            ReceiverId = receiverId,
            MessageId = messageId,
            EncryptedKey = Convert.ToBase64String(encKey),
            EncryptedKeySelf = Convert.ToBase64String(encKeySelf),
            EncryptedData = new EncryptedData
            {
                Nonce = Convert.ToBase64String(nonce),
                Ciphertext = Convert.ToBase64String(ct),
                Tag = Convert.ToBase64String(tag)
            },
            ContentType = "Text",
            ReplyToMessageId = replyToMessageId
        };
    }

    public async Task<(string EncryptedKey, string EncryptedKeySelf, byte[] SessionKey)?> PrepareFileAsync(int receiverId)
    {
        string? pubKey = await _publicKeys.ResolveAsync(receiverId);
        if (pubKey == null) return null;

        byte[] sessionKey = _dialogs.GetOrCreateSessionKey(receiverId);
        byte[] encKey = _crypto.RsaEncrypt(pubKey, sessionKey);
        byte[] encKeySelf = _crypto.RsaEncrypt(SelfKeys.PublicKeyPem, sessionKey);
        return (Convert.ToBase64String(encKey), Convert.ToBase64String(encKeySelf), sessionKey);
    }

    public byte[]? ResolveIncomingKey(int senderId, string? encryptedKey)
    {
        byte[]? sessionKey = _dialogs.GetSessionKey(senderId);
        if (encryptedKey == null) return sessionKey;

        try
        {
            // EncryptedKey пришёл от другого клиента через сервер и может быть мусором:
            // исключение не должно вылетать из обработчика входящего сообщения
            byte[] encKey = Convert.FromBase64String(encryptedKey);
            byte[] decKey = _crypto.RsaDecrypt(SelfKeys.PrivateKeyPem, encKey);
            _dialogs.SetSessionKey(senderId, decKey);
            return decKey;
        }
        catch (Exception ex) when (ex is FormatException
            or System.Security.Cryptography.CryptographicException)
        {
            return sessionKey; // некорректная обёртка — пробуем кэшированный ключ
        }
    }

    public byte[]? ResolveHistoryKey(int contactId, int selfUserId, int senderId,
        string? encryptedKey, string? encryptedKeySelf)
    {
        if (senderId == selfUserId)
        {
            byte[]? cached = _dialogs.GetSessionKey(contactId);
            if (cached != null) return cached;

            if (encryptedKeySelf == null) return null;
            byte[] encKeySelf = Convert.FromBase64String(encryptedKeySelf);
            byte[] decKey = _crypto.RsaDecrypt(SelfKeys.PrivateKeyPem, encKeySelf);
            _dialogs.SetSessionKey(contactId, decKey);
            return decKey;
        }

        if (encryptedKey != null)
        {
            byte[] encKey = Convert.FromBase64String(encryptedKey);
            byte[] decKey = _crypto.RsaDecrypt(SelfKeys.PrivateKeyPem, encKey);
            _dialogs.SetSessionKey(contactId, decKey);
            return decKey;
        }

        return _dialogs.GetSessionKey(contactId);
    }

    public string DecryptText(byte[] sessionKey, string nonceB64, string ciphertextB64, string tagB64)
    {
        byte[] plain = _crypto.AesGcmDecrypt(sessionKey,
            Convert.FromBase64String(nonceB64),
            Convert.FromBase64String(ciphertextB64),
            Convert.FromBase64String(tagB64));
        return Encoding.UTF8.GetString(plain);
    }
}
