using System.Collections.Generic;
using SecureChat.Core;
using SecureChat.Crypto;

namespace SecureChat.Client.Services;

// Хранилище сессионных ключей диалогов
// (публичные ключи собеседников кэшируются в MainViewModel._contactPublicKeys)
public class DialogManager
{
    private readonly CryptoService _crypto;
    private readonly Dictionary<int, byte[]> _sessionKeys = new();         // contactId -> AES-сессионный ключ

    public DialogManager(CryptoService crypto)
    {
        _crypto = crypto;
    }

    // Вернуть существующий сессионный ключ или сгенерировать новый
    public byte[] GetOrCreateSessionKey(int contactId)
    {
        if (_sessionKeys.TryGetValue(contactId, out var key))
            return key;
        key = _crypto.GenerateSessionKey();
        _sessionKeys[contactId] = key;
        return key;
    }

    // Получить сессионный ключ или null, если ещё не создан
    public byte[]? GetSessionKey(int contactId)
    {
        _sessionKeys.TryGetValue(contactId, out var key);
        return key;
    }

    public void SetSessionKey(int contactId, byte[] key)
    {
        _sessionKeys[contactId] = key;
    }

    /// <summary>
    /// Сброс всех сессионных ключей (смена аккаунта). Сервис — singleton в DI: без явного
    /// сброса ключи диалогов прежнего аккаунта переживали бы смену, и диалог нового аккаунта
    /// шифровался бы ключом, известным прежнему аккаунту.
    /// </summary>
    public void ClearSessionKeys()
    {
        foreach (var key in _sessionKeys.Values)
            Array.Clear(key, 0, key.Length);
        _sessionKeys.Clear();
    }
}