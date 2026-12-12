using System.Text;
using SecureChat.Client.Services;
using SecureChat.Core;
using SecureChat.Crypto;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="ChannelKeyService"/>: ротация GroupKey, приём доставки,
/// расшифровка живых сообщений (с replay-отказом) и истории.
/// </summary>
public class ChannelKeyServiceTests
{
    private const string ChannelId = "ch-1";
    private const int SelfId = 7;
    private const int SenderId = 11;

    private sealed class Fixture
    {
        public FakeNetworkService Network { get; } = new();
        public CryptoService Crypto { get; } = new();
        public ChannelCrypto ReceiverCrypto { get; } = new();
        public ChannelCrypto SenderCrypto { get; } = new();
        public SessionContext Sessions { get; } = new();
        public ChannelKeyService Service { get; }

        public Fixture()
        {
            var (pub, priv) = Crypto.GenerateRsaKeyPair();
            Sessions.Set(new UserSession(SelfId, "self_user", "Self", "token", "url", pub, priv, "Employee"));
            Service = new ChannelKeyService(Network, Crypto, ReceiverCrypto, new ContactPublicKeyService(Network), Sessions);
        }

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
        UserId = id, Username = $"user_{id}", DisplayName = $"U{id}", Role = "Member"
    };

    [Fact]
    public async Task RotateAsync_DeliversDecryptableKeyToAllMembers_AndAnnounces()
    {
        var fx = new Fixture();
        var (memberPub, memberPriv) = fx.Crypto.GenerateRsaKeyPair();
        fx.Network.PublicKeys[SenderId] = memberPub;
        fx.Network.ChannelMembersResponse = new ChannelMembersPayload
        {
            ChannelId = ChannelId, Members = [Member(SelfId), Member(SenderId)]
        };

        long version = await fx.Service.RotateAsync(ChannelId) ?? throw new InvalidOperationException();
        Assert.Equal(0, version);
        Assert.Equal(2, fx.Network.SentGroupKeyDeliveries.Count);
        Assert.Single(fx.Network.SentKeyRotations);

        var delivery = fx.Network.SentGroupKeyDeliveries.Single(d => d.TargetId == SenderId);
        byte[] groupKey = fx.Crypto.RsaDecrypt(memberPriv, Convert.FromBase64String(delivery.EncryptedKey));
        Assert.Equal(fx.ReceiverCrypto.GetGroupKey(ChannelId), groupKey);

        var (messageKey, iteration) = fx.ReceiverCrypto.GetNextMessageKey(ChannelId, SelfId)!.Value;
        var (ct, nonce, tag) = fx.Crypto.AesGcmEncrypt(messageKey, Encoding.UTF8.GetBytes("секрет"));

        var memberCrypto = new ChannelCrypto();
        memberCrypto.SetGroupKey(ChannelId, groupKey, version);
        byte[] recipientKey = memberCrypto.GetMessageKey(ChannelId, SelfId, iteration)!;
        Assert.Equal("секрет", Encoding.UTF8.GetString(fx.Crypto.AesGcmDecrypt(recipientKey, nonce, ct, tag)));
    }

    [Fact]
    public async Task RotateAsync_MembersUnavailable_ReturnsNull()
    {
        var fx = new Fixture();
        fx.Network.ChannelMembersResponse = null;

        Assert.Null(await fx.Service.RotateAsync(ChannelId));
        Assert.Empty(fx.Network.SentKeyRotations);
    }

    [Fact]
    public void AcceptGroupKey_ValidSetsKey_AndGarbageReturnsFalse()
    {
        var fx = new Fixture();
        Assert.False(fx.Service.AcceptGroupKey(new GroupKeyDeliveryPayload
        { ChannelId = ChannelId, TargetId = SelfId, Version = 1, EncryptedKey = "not-base64!!" }));

        byte[] newKey = fx.Crypto.GenerateSessionKey();
        byte[] encKey = fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, newKey);
        Assert.True(fx.Service.AcceptGroupKey(new GroupKeyDeliveryPayload
        {
            ChannelId = ChannelId, TargetId = SelfId, Version = 3, EncryptedKey = Convert.ToBase64String(encKey)
        }));
        Assert.Equal(3, fx.ReceiverCrypto.GetKeyVersion(ChannelId));
    }

    [Fact]
    public void DecryptLiveText_RoundTrip_RejectsReplayTamperAndMissingKey()
    {
        var fx = new Fixture();
        Assert.Null(fx.Service.DecryptLiveText(ChannelId, SenderId, 0,
            Convert.ToBase64String(new byte[12]), Convert.ToBase64String(new byte[4]), Convert.ToBase64String(new byte[16])));

        fx.ShareGroupKey();
        var (iteration, nonce, ct, tag) = fx.SendFromSender("привет");
        Assert.Equal("привет", fx.Service.DecryptLiveText(ChannelId, SenderId, iteration,
            Convert.ToBase64String(nonce), Convert.ToBase64String(ct), Convert.ToBase64String(tag)));

        // replay
        Assert.Null(fx.Service.DecryptLiveText(ChannelId, SenderId, iteration,
            Convert.ToBase64String(nonce), Convert.ToBase64String(ct), Convert.ToBase64String(tag)));

        // tampered ciphertext
        var (iter2, _, _, _) = fx.SendFromSender("привет 2");
        var (ctBad, nBad, tBad) = fx.Crypto.AesGcmEncrypt(new byte[32], Encoding.UTF8.GetBytes("другое"));
        Assert.Null(fx.Service.DecryptLiveText(ChannelId, SenderId, iter2,
            Convert.ToBase64String(nBad), Convert.ToBase64String(ctBad), Convert.ToBase64String(tBad)));
    }

    [Fact]
    public void DecryptHistoryText_DoesNotAdvanceLiveCursor()
    {
        var fx = new Fixture();
        fx.ShareGroupKey();

        var (iter0, n0, ct0, t0) = fx.SendFromSender("первое");
        var (iter1, n1, ct1, t1) = fx.SendFromSender("второе");

        Assert.Equal("первое", fx.Service.DecryptHistoryText(ChannelId, SenderId, iter0,
            Convert.ToBase64String(n0), Convert.ToBase64String(ct0), Convert.ToBase64String(t0)));
        Assert.Equal("второе", fx.Service.DecryptHistoryText(ChannelId, SenderId, iter1,
            Convert.ToBase64String(n1), Convert.ToBase64String(ct1), Convert.ToBase64String(t1)));

        var (iter2, n2, ct2, t2) = fx.SendFromSender("третье");
        Assert.Equal("третье", fx.Service.DecryptLiveText(ChannelId, SenderId, iter2,
            Convert.ToBase64String(n2), Convert.ToBase64String(ct2), Convert.ToBase64String(t2)));
    }
}
