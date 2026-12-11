using System.Text;
using SecureChat.Client.Services;
using SecureChat.Crypto;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="DirectMessageService"/>: композиция RSA/AES-GCM payload'ов,
/// расшифровка входящих/истории, кэширование ключей.
/// </summary>
public class DirectMessageServiceTests
{
    private const int SelfId = 7;
    private const int ReceiverId = 11;

    private sealed class Fixture
    {
        public FakeNetworkService Network { get; } = new();
        public CryptoService Crypto { get; } = new();
        public DialogManager Dialogs { get; } = new(new CryptoService());
        public SessionContext Sessions { get; } = new();
        public (string PublicPem, string PrivatePem) ReceiverKeys { get; }
        public DirectMessageService Service { get; }

        public Fixture()
        {
            ReceiverKeys = Crypto.GenerateRsaKeyPair();
            var (selfPub, selfPriv) = Crypto.GenerateRsaKeyPair();
            Sessions.Set(new UserSession(SelfId, "self_user", "Self", "token", "url", selfPub, selfPriv, "Employee"));
            Network.PublicKeys[ReceiverId] = ReceiverKeys.PublicPem;
            Service = new DirectMessageService(Network, Crypto, Dialogs, new ContactPublicKeyService(Network), Sessions);
        }
    }

    [Fact]
    public async Task ComposeTextAsync_WrapsForReceiverAndSelf_AndCarriesReply()
    {
        var fx = new Fixture();

        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "привет", replyToMessageId: "m-orig", "m-1");

        Assert.NotNull(payload);
        Assert.Equal(ReceiverId, payload!.ReceiverId);
        Assert.Equal("m-orig", payload.ReplyToMessageId);
        byte[] sessionKey = fx.Dialogs.GetSessionKey(ReceiverId)!;
        Assert.Equal(sessionKey, fx.Crypto.RsaDecrypt(fx.ReceiverKeys.PrivatePem, Convert.FromBase64String(payload.EncryptedKey!)));
        Assert.Equal(sessionKey, fx.Crypto.RsaDecrypt(fx.Sessions.Current!.PrivateKeyPem, Convert.FromBase64String(payload.EncryptedKeySelf!)));
        Assert.Equal("привет", fx.Service.DecryptText(sessionKey,
            payload.EncryptedData!.Nonce, payload.EncryptedData.Ciphertext, payload.EncryptedData.Tag));
    }

    [Fact]
    public async Task PrepareFileAsync_ReturnsWrappers_AndMissingPublicKeyReturnsNull()
    {
        var fx = new Fixture();

        var prepared = await fx.Service.PrepareFileAsync(ReceiverId);
        Assert.NotNull(prepared);
        Assert.Equal(32, prepared!.Value.SessionKey.Length);
        Assert.Equal(prepared.Value.SessionKey,
            fx.Crypto.RsaDecrypt(fx.ReceiverKeys.PrivatePem, Convert.FromBase64String(prepared.Value.EncryptedKey)));

        const int unknownId = 999;
        Assert.Null(await fx.Service.ComposeTextAsync(unknownId, "text", null, "m-2"));
        Assert.Null(await fx.Service.PrepareFileAsync(unknownId));
        Assert.Null(fx.Dialogs.GetSessionKey(unknownId));
    }

    [Fact]
    public void ResolveIncomingKey_DecryptsCachesAndHandlesMissing()
    {
        var fx = new Fixture();
        Assert.Null(fx.Service.ResolveIncomingKey(ReceiverId, null));

        byte[] sessionKey = fx.Crypto.GenerateSessionKey();
        string encKey = Convert.ToBase64String(fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, sessionKey));

        Assert.Equal(sessionKey, fx.Service.ResolveIncomingKey(ReceiverId, encKey));
        Assert.Equal(sessionKey, fx.Service.ResolveIncomingKey(ReceiverId, null));
    }

    [Fact]
    public void ResolveHistoryKey_UsesSelfOrReceiverKey_AndCaches()
    {
        var fx = new Fixture();
        Assert.Null(fx.Service.ResolveHistoryKey(ReceiverId, SelfId, ReceiverId, null, null));

        byte[] sessionKey = fx.Crypto.GenerateSessionKey();
        string enc = Convert.ToBase64String(fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, sessionKey));

        Assert.Equal(sessionKey, fx.Service.ResolveHistoryKey(ReceiverId, SelfId, SelfId, null, enc));
        fx.Dialogs.ClearSessionKeys();
        Assert.Equal(sessionKey, fx.Service.ResolveHistoryKey(ReceiverId, SelfId, ReceiverId, enc, null));
        Assert.Equal(sessionKey, fx.Service.ResolveHistoryKey(ReceiverId, SelfId, ReceiverId, null, null));
    }

    [Fact]
    public async Task DecryptText_UnicodeRoundTrip_AndWrongKeyThrows()
    {
        var fx = new Fixture();
        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "你好 🚀", null, "m-4");
        byte[] sessionKey = fx.Dialogs.GetSessionKey(ReceiverId)!;

        Assert.Equal("你好 🚀", fx.Service.DecryptText(sessionKey,
            payload!.EncryptedData!.Nonce, payload.EncryptedData.Ciphertext, payload.EncryptedData.Tag));

        byte[] wrongKey = fx.Crypto.GenerateSessionKey();
        Assert.ThrowsAny<Exception>(() => fx.Service.DecryptText(wrongKey,
            payload.EncryptedData.Nonce, payload.EncryptedData.Ciphertext, payload.EncryptedData.Tag));
    }
}
