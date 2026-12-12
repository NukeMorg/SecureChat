using System;
using System.Threading.Tasks;
using SecureChat.Core;
using SecureChat.Crypto;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Client.Services;

/// <summary>
/// Жизненный цикл GroupKey канала: ротация (раздача RSA-обёрнутых копий участникам +
/// анонс) и приём доставки. Крипто-ядро — <see cref="ChannelCrypto"/>; сервис — оркестрация.
/// </summary>
public interface IChannelKeyService
{
    /// <summary>
    /// Ротация: новый CSPRNG-ключ, установка себе, доставка каждому участнику через 1-1 E2E,
    /// анонс ChannelKeyRotated в группу. null — список участников недоступен.
    /// </summary>
    Task<long?> RotateAsync(string channelId);

    /// <summary>Приём GroupKey: расшифровка своим приватным ключом, сброс ratchet-цепочек.</summary>
    bool AcceptGroupKey(GroupKeyDeliveryPayload payload);

    /// <summary>
    /// Расшифровка живого канального сообщения (MessageKey из ratchet, replay-защита).
    /// null — нет ключа/replay или неверный тег (подробности — в логе).
    /// </summary>
    string? DecryptLiveText(string channelId, int senderId, long chainIteration,
        string nonceB64, string ciphertextB64, string tagB64);

    /// <summary>
    /// Расшифровка записи истории канала (ключ выводится детерминированно из GroupKey).
    /// null — нет GroupKey или неверный тег.
    /// </summary>
    string? DecryptHistoryText(string channelId, int senderId, long chainIteration,
        string nonceB64, string ciphertextB64, string tagB64);
}

public sealed class ChannelKeyService : IChannelKeyService
{
    private readonly INetworkService _network;
    private readonly CryptoService _crypto;
    private readonly ChannelCrypto _channelCrypto;
    private readonly IContactPublicKeyService _publicKeys;
    private readonly ISessionContext _sessions;
    private static readonly ILogger Log = Serilog.Log.ForContext<ChannelKeyService>();

    public ChannelKeyService(INetworkService network, CryptoService crypto, ChannelCrypto channelCrypto,
        IContactPublicKeyService publicKeys, ISessionContext sessions)
    {
        _network = network;
        _crypto = crypto;
        _channelCrypto = channelCrypto;
        _publicKeys = publicKeys;
        _sessions = sessions;
    }

    public async Task<long?> RotateAsync(string channelId)
    {
        var session = _sessions.Current ?? throw new InvalidOperationException("Сессия не установлена");
        int selfUserId = session.UserId;

        byte[] newKey = _crypto.GenerateSessionKey();
        long version = _channelCrypto.SetGroupKey(channelId, newKey);

        var members = await _network.GetChannelMembersAsync(new JoinChannelPayload { ChannelId = channelId });
        if (members == null) return null;

        foreach (var member in members.Members)
        {
            // Для себя тоже сохраняем RSA-обёрнутую копию ключа на сервере,
            // чтобы восстановить GroupKey после перезапуска клиента через JoinChannel.
            string? pubKey = member.UserId == selfUserId
                ? session.PublicKeyPem
                : await _publicKeys.ResolveAsync(member.UserId);
            if (string.IsNullOrEmpty(pubKey))
            {
                Log.Warning("Skip key delivery: no public key userId={UserId} channelId={ChannelId}",
                    member.UserId, channelId);
                continue;
            }
            byte[] encKey = _crypto.RsaEncrypt(pubKey, newKey);
            await _network.SendGroupKeyDeliveryAsync(new GroupKeyDeliveryPayload
            {
                ChannelId = channelId,
                TargetId = member.UserId,
                Version = version,
                EncryptedKey = Convert.ToBase64String(encKey)
            });
        }

        await _network.SendChannelKeyRotatedAsync(new ChannelKeyRotatedPayload
        { ChannelId = channelId, Version = version });
        Log.Information("GroupKey rotated channelId={ChannelId} version={Version} members={Count}",
            channelId, version, members.Members.Count);
        return version;
    }

    public bool AcceptGroupKey(GroupKeyDeliveryPayload payload)
    {
        try
        {
            var session = _sessions.Current ?? throw new InvalidOperationException("Сессия не установлена");
            byte[] encKey = Convert.FromBase64String(payload.EncryptedKey);
            byte[] groupKey = _crypto.RsaDecrypt(session.PrivateKeyPem, encKey);
            _channelCrypto.SetGroupKey(payload.ChannelId, groupKey, payload.Version);
            Log.Information("GroupKey accepted channelId={ChannelId} version={Version}",
                payload.ChannelId, payload.Version);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to accept GroupKey channelId={ChannelId}", payload.ChannelId);
            return false;
        }
    }

    public string? DecryptLiveText(string channelId, int senderId, long chainIteration,
        string nonceB64, string ciphertextB64, string tagB64)
    {
        byte[]? key = _channelCrypto.GetMessageKey(channelId, senderId, chainIteration);
        if (key == null)
        {
            Log.Warning("Channel message dropped (no key or replay) channelId={ChannelId} senderId={SenderId} iteration={Iteration}",
                channelId, senderId, chainIteration);
            return null;
        }

        try
        {
            return Decode(_crypto.AesGcmDecrypt(key, FromB64(nonceB64), FromB64(ciphertextB64), FromB64(tagB64)));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Channel message decrypt failed channelId={ChannelId} senderId={SenderId} iteration={Iteration}",
                channelId, senderId, chainIteration);
            return null;
        }
    }

    public string? DecryptHistoryText(string channelId, int senderId, long chainIteration,
        string nonceB64, string ciphertextB64, string tagB64)
    {
        byte[]? key = _channelCrypto.DeriveMessageKeyAt(channelId, senderId, chainIteration);
        if (key == null) return null;

        try
        {
            return Decode(_crypto.AesGcmDecrypt(key, FromB64(nonceB64), FromB64(ciphertextB64), FromB64(tagB64)));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "History decrypt failed channelId={ChannelId} senderId={SenderId} iteration={Iteration}",
                channelId, senderId, chainIteration);
            return null;
        }
    }

    private static byte[] FromB64(string value) => Convert.FromBase64String(value);

    private static string Decode(byte[] plain) => System.Text.Encoding.UTF8.GetString(plain);
}
