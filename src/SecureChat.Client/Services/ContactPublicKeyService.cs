using SecureChat.Core;

namespace SecureChat.Client.Services;

/// <summary>Публичные RSA-ключи собеседников: кэш + запрос (DIP: интерфейс для тестов).</summary>
public interface IContactPublicKeyService
{
    string? GetCached(int contactId);
    void Set(int contactId, string key);

    /// <summary>Сброс кэша (смена аккаунта — сервис singleton, ключи прежней сессии не живут).</summary>
    void Clear();

    /// <summary>
    /// Ключ контакта: из кэша либо типизированным запросом к серверу.
    /// null — получатель не найден или сервер не ответил.
    /// </summary>
    Task<string?> ResolveAsync(int contactId);
}

/// <summary>Реализация поверх typed-invoke GetPublicKey (событий и ручных таймаутов не требуется).</summary>
public sealed class ContactPublicKeyService : IContactPublicKeyService
{
    private readonly INetworkService _network;
    private readonly Dictionary<int, string> _cache = new();
    private readonly object _lock = new();

    public ContactPublicKeyService(INetworkService network) => _network = network;

    public string? GetCached(int contactId)
    {
        lock (_lock)
        {
            return _cache.TryGetValue(contactId, out var key) ? key : null;
        }
    }

    public void Set(int contactId, string key)
    {
        lock (_lock)
        {
            _cache[contactId] = key;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cache.Clear();
        }
    }

    public async Task<string?> ResolveAsync(int contactId)
    {
        var cached = GetCached(contactId);
        if (!string.IsNullOrEmpty(cached)) return cached;

        var resp = await _network.GetPublicKeyAsync(new GetPublicKeyPayload { TargetId = contactId });
        if (resp is not { Status: "Ok" }) return null;

        Set(contactId, resp.PublicKey);
        return resp.PublicKey;
    }
}
