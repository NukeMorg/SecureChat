using System.Text;
using SecureChat.Client.Services;
using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="ChannelKeyService"/>: ротация GroupKey (раздача всем кроме себя +
/// анонс), сквозная расшифровка у получателя через ratchet, приём GroupKey, расшифровка
/// живых сообщений и истории (включая replay-отказ).
/// Отправитель и получатель — разные экземпляры ChannelCrypto с общим GroupKey,
/// как в реальном канале.
/// </summary>
public class ChannelKeyServiceTests
{
    private const string ChannelId = "ch-1";
    private const int SelfId = 7;      // тестируемый получатель (сессия)
    private const int SenderId = 11;   // другой участник, шлющий сообщения

    private sealed class Fixture
    {
        public FakeNetworkService Network { get; } = new();
        public CryptoService Crypto { get; } = new();
        /// <summary>Крипто-ядро ПОЛУЧАТЕЛЯ (self) — ровно то, что использует сервис.</summary>
        public ChannelCrypto ReceiverCrypto { get; } = new();
        /// <summary>Крипто-ядро ОТПРАВИТЕЛЯ — отдельный участник с тем же GroupKey.</summary>
        public ChannelCrypto SenderCrypto { get; } = new();
        public SessionContext Sessions { get; } = new();
        public ChannelKeyService Service { get; }

        public Fixture()
        {
            var (pub, priv) = Crypto.GenerateRsaKeyPair();
            Sessions.Set(new UserSession(SelfId, "self_user", "Self", "token", "url", pub, priv, "Employee"));
            var publicKeys = new ContactPublicKeyService(Network);
            Service = new ChannelKeyService(Network, Crypto, ReceiverCrypto, publicKeys, Sessions);
        }

        public (string PublicPem, string PrivatePem) NewKeyPair() => Crypto.GenerateRsaKeyPair();

        /// <summary>Установить общий ключ канала обоим участникам (как после раздачи).</summary>
        public void ShareGroupKey()
        {
            byte[] groupKey = Crypto.GenerateSessionKey();
            ReceiverCrypto.SetGroupKey(ChannelId, groupKey);
            SenderCrypto.SetGroupKey(ChannelId, groupKey);
        }

        public (long Iteration, byte[] Nonce, byte[] Ciphertext, byte[] Tag) SendFromSender(string text)
        {
            var (messageKey, iteration) = SenderCrypto.GetNextMessageKey(ChannelId, SenderId)!.Value;
            var (ct, nonce, tag) = Crypto.AesGcmEncrypt(messageKey, Encoding.UTF8.GetBytes(text));
            return (iteration, nonce, ct, tag);
        }
    }

    private static ChannelMemberDto Member(int id) => new()
    {
        UserId = id,
        Username = $"user_{id}",
        DisplayName = $"U{id}",
        Role = "Member"
    };

    // ---------- Ротация ----------

    [Fact]
    public async Task RotateAsync_DeliversKeyToAllMembersIncludingSelf_AndAnnounces()
    {
        var fx = new Fixture();
        var (memberPub, _) = fx.NewKeyPair();
        fx.Network.PublicKeys[SenderId] = memberPub;
        fx.Network.ChannelMembersResponse = new ChannelMembersPayload
        {
            ChannelId = ChannelId,
            Members = [Member(SelfId), Member(SenderId)]
        };

        long version = await fx.Service.RotateAsync(ChannelId) ?? throw new InvalidOperationException();

        Assert.Equal(0, version); // первая версия ключа канала
        Assert.Equal(2, fx.Network.SentGroupKeyDeliveries.Count); // доставляется всем, включая себя (для восстановления после перезапуска)
        var selfDelivery = fx.Network.SentGroupKeyDeliveries.Single(d => d.TargetId == SelfId);
        var memberDelivery = fx.Network.SentGroupKeyDeliveries.Single(d => d.TargetId == SenderId);
        Assert.Equal(version, selfDelivery.Version);
        Assert.Equal(version, memberDelivery.Version);

        // Копия для себя расшифровывается собственным приватным ключом и совпадает с установленным GroupKey
        byte[] decryptedSelfKey = fx.Crypto.RsaDecrypt(fx.Sessions.Current!.PrivateKeyPem,
            Convert.FromBase64String(selfDelivery.EncryptedKey));
        Assert.Equal(fx.ReceiverCrypto.GetGroupKey(ChannelId), decryptedSelfKey);

        var rotation = Assert.Single(fx.Network.SentKeyRotations);
        Assert.Equal(ChannelId, rotation.ChannelId);
        Assert.Equal(version, rotation.Version);
    }

    [Fact]
    public async Task RotateAsync_DeliveredKey_DecryptableByRecipient_EndToEnd()
    {
        var fx = new Fixture();
        var (memberPub, memberPriv) = fx.NewKeyPair();
        fx.Network.PublicKeys[SenderId] = memberPub;
        fx.Network.ChannelMembersResponse = new ChannelMembersPayload
        {
            ChannelId = ChannelId,
            Members = [Member(SelfId), Member(SenderId)]
        };

        long version = await fx.Service.RotateAsync(ChannelId) ?? throw new InvalidOperationException();

        // участник расшифровывает доставленный ключ СВОИМ приватным ключом
        var delivery = fx.Network.SentGroupKeyDeliveries.Single(d => d.TargetId == SenderId);
        byte[] groupKey = fx.Crypto.RsaDecrypt(memberPriv, Convert.FromBase64String(delivery.EncryptedKey));

        // владелец (self) шлёт сообщение через свой ratchet — ключ уже установлен ротацией
        var (messageKey, iteration) = fx.ReceiverCrypto.GetNextMessageKey(ChannelId, SelfId)!.Value;
        var (ct, nonce, tag) = fx.Crypto.AesGcmEncrypt(messageKey, Encoding.UTF8.GetBytes("секрет"));

        // участник устанавливает полученный ключ и расшифровывает сообщение владельца
        var memberCrypto = new ChannelCrypto();
        memberCrypto.SetGroupKey(ChannelId, groupKey, version);
        byte[]? recipientKey = memberCrypto.GetMessageKey(ChannelId, SelfId, iteration);

        Assert.NotNull(recipientKey);
        Assert.Equal("секрет", Encoding.UTF8.GetString(fx.Crypto.AesGcmDecrypt(recipientKey!, nonce, ct, tag)));
    }

    [Fact]
    public async Task RotateAsync_MembersUnavailable_ReturnsNull()
    {
        var fx = new Fixture();
        fx.Network.ChannelMembersResponse = null;

        Assert.Null(await fx.Service.RotateAsync(ChannelId));
        Assert.Empty(fx.Network.SentKeyRotations);
    }

    // ---------- Приём GroupKey ----------

    [Fact]
    public void AcceptGroupKey_ValidPayload_SetsKey()
    {
        var fx = new Fixture();

        byte[] newKey = fx.Crypto.GenerateSessionKey();
        byte[] encKey = fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, newKey); // ключ зашифрован получателю (self)

        bool ok = fx.Service.AcceptGroupKey(new GroupKeyDeliveryPayload
        {
            ChannelId = ChannelId, TargetId = SelfId, Version = 3,
            EncryptedKey = Convert.ToBase64String(encKey)
        });

        Assert.True(ok);
        Assert.Equal(3, fx.ReceiverCrypto.GetKeyVersion(ChannelId));

        // под новым ключом сообщение отправителя расшифровывается (ratchet начался заново)
        var senderCrypto = new ChannelCrypto();
        senderCrypto.SetGroupKey(ChannelId, newKey);
        var (messageKey, iteration) = senderCrypto.GetNextMessageKey(ChannelId, SenderId)!.Value;
        var (ct, nonce, tag) = fx.Crypto.AesGcmEncrypt(messageKey, Encoding.UTF8.GetBytes("после ротации"));
        byte[]? liveKey = fx.ReceiverCrypto.GetMessageKey(ChannelId, SenderId, iteration);

        Assert.NotNull(liveKey);
        Assert.Equal("после ротации", Encoding.UTF8.GetString(fx.Crypto.AesGcmDecrypt(liveKey!, nonce, ct, tag)));
    }

    [Fact]
    public void AcceptGroupKey_GarbagePayload_ReturnsFalse()
    {
        var fx = new Fixture();

        Assert.False(fx.Service.AcceptGroupKey(new GroupKeyDeliveryPayload
        { ChannelId = ChannelId, TargetId = SelfId, Version = 1, EncryptedKey = "not-base64!!" }));
    }

    // ---------- Расшифровка живых сообщений ----------

    [Fact]
    public void DecryptLiveText_RoundTrip_And_ReplayRejected()
    {
        var fx = new Fixture();
        fx.ShareGroupKey();

        var (iteration, nonce, ct, tag) = fx.SendFromSender("привет");

        Assert.Equal("привет", fx.Service.DecryptLiveText(ChannelId, SenderId, iteration,
            Convert.ToBase64String(nonce), Convert.ToBase64String(ct), Convert.ToBase64String(tag)));

        // replay: та же итерация второй раз — ключ уже изъят
        Assert.Null(fx.Service.DecryptLiveText(ChannelId, SenderId, iteration,
            Convert.ToBase64String(nonce), Convert.ToBase64String(ct), Convert.ToBase64String(tag)));
    }

    [Fact]
    public void DecryptLiveText_TamperedCiphertext_ReturnsNull()
    {
        var fx = new Fixture();
        fx.ShareGroupKey();

        var (iteration, _, _, _) = fx.SendFromSender("привет");
        // чужой шифртекст под той же итерацией — тег не сойдётся
        var (ct2, n2, t2) = fx.Crypto.AesGcmEncrypt(new byte[32], Encoding.UTF8.GetBytes("другое"));

        Assert.Null(fx.Service.DecryptLiveText(ChannelId, SenderId, iteration,
            Convert.ToBase64String(n2), Convert.ToBase64String(ct2), Convert.ToBase64String(t2)));
    }

    [Fact]
    public void DecryptLiveText_NoGroupKey_ReturnsNull()
    {
        var fx = new Fixture(); // ключ канала не установлен

        Assert.Null(fx.Service.DecryptLiveText(ChannelId, SenderId, 0,
            Convert.ToBase64String(new byte[12]), Convert.ToBase64String(new byte[4]), Convert.ToBase64String(new byte[16])));
    }

    // ---------- Расшифровка истории ----------

    [Fact]
    public void DecryptHistoryText_RoundTrip_WithoutAdvancingCursor()
    {
        var fx = new Fixture();
        fx.ShareGroupKey();

        var (iter0, n0, ct0, t0) = fx.SendFromSender("первое");
        var (iter1, n1, ct1, t1) = fx.SendFromSender("второе");

        // история выводит ключи детерминированно — курсор получателя не двигается
        Assert.Equal("первое", fx.Service.DecryptHistoryText(ChannelId, SenderId, iter0,
            Convert.ToBase64String(n0), Convert.ToBase64String(ct0), Convert.ToBase64String(t0)));
        Assert.Equal("второе", fx.Service.DecryptHistoryText(ChannelId, SenderId, iter1,
            Convert.ToBase64String(n1), Convert.ToBase64String(ct1), Convert.ToBase64String(t1)));

        // живое сообщение расшифровывается как обычно (курсор не пострадал)
        var (iter2, n2, ct2, t2) = fx.SendFromSender("третье");
        Assert.Equal("третье", fx.Service.DecryptLiveText(ChannelId, SenderId, iter2,
            Convert.ToBase64String(n2), Convert.ToBase64String(ct2), Convert.ToBase64String(t2)));
    }
}
