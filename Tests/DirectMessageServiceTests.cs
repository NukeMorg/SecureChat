using System.Text;
using SecureChat.Client.Services;
using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="DirectMessageService"/>: композиция текстового payload'а и файлов
/// (RSA-обёртки ключей получателю и себе), расшифровка входящих/истории, кэш ключей.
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
            var publicKeys = new ContactPublicKeyService(Network);
            Service = new DirectMessageService(Network, Crypto, Dialogs, publicKeys, Sessions);
        }
    }

    [Fact]
    public async Task ComposeTextAsync_BuildsPayload_WrappedForReceiverAndSelf()
    {
        var fx = new Fixture();

        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "привет", replyToMessageId: null, "m-1");

        Assert.NotNull(payload);
        Assert.Equal(ReceiverId, payload!.ReceiverId);
        Assert.Equal("m-1", payload.MessageId);
        Assert.Equal("Text", payload.ContentType);
        Assert.NotNull(payload.EncryptedData);
        Assert.NotNull(payload.EncryptedKey);
        Assert.NotNull(payload.EncryptedKeySelf);

        // EncryptedKey расшифровывается приватным ключом ПОЛУЧАТЕЛЯ и даёт
        // тот же сессионный ключ, что закэширован у отправителя
        byte[] sessionKey = fx.Dialogs.GetSessionKey(ReceiverId)!;
        byte[] receiverKey = fx.Crypto.RsaDecrypt(fx.ReceiverKeys.PrivatePem,
            Convert.FromBase64String(payload.EncryptedKey));
        Assert.Equal(sessionKey, receiverKey);

        // EncryptedKeySelf расшифровывается своим приватным ключом
        byte[] selfKey = fx.Crypto.RsaDecrypt(fx.Sessions.Current!.PrivateKeyPem,
            Convert.FromBase64String(payload.EncryptedKeySelf));
        Assert.Equal(sessionKey, selfKey);

        // шифртекст расшифровывается сессионным ключом
        Assert.Equal("привет", Encoding.UTF8.GetString(fx.Crypto.AesGcmDecrypt(sessionKey,
            Convert.FromBase64String(payload.EncryptedData.Nonce),
            Convert.FromBase64String(payload.EncryptedData.Ciphertext),
            Convert.FromBase64String(payload.EncryptedData.Tag))));
    }

    [Fact]
    public async Task ComposeTextAsync_ReplyTo_CarriedIntoPayload()
    {
        var fx = new Fixture();

        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "text", replyToMessageId: "m-orig", "m-2");

        Assert.Equal("m-orig", payload!.ReplyToMessageId);
    }

    [Fact]
    public async Task ComposeTextAsync_NoPublicKey_ReturnsNull()
    {
        var fx = new Fixture();
        fx.Network.PublicKeys.Remove(ReceiverId); // ответа не будет

        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "text", null, "m-3");

        Assert.Null(payload);
        Assert.Null(fx.Dialogs.GetSessionKey(ReceiverId)); // ключ диалога не создан зря
    }

    [Fact]
    public async Task PrepareFileAsync_ReturnsDecryptableWrappers()
    {
        var fx = new Fixture();

        var prepared = await fx.Service.PrepareFileAsync(ReceiverId);

        Assert.NotNull(prepared);
        byte[] sessionKey = prepared.Value.SessionKey;
        Assert.Equal(32, sessionKey.Length);

        byte[] receiverKey = fx.Crypto.RsaDecrypt(fx.ReceiverKeys.PrivatePem,
            Convert.FromBase64String(prepared.Value.EncryptedKey));
        Assert.Equal(sessionKey, receiverKey);

        byte[] selfKey = fx.Crypto.RsaDecrypt(fx.Sessions.Current!.PrivateKeyPem,
            Convert.FromBase64String(prepared.Value.EncryptedKeySelf));
        Assert.Equal(sessionKey, selfKey);
    }

    [Fact]
    public async Task PrepareFileAsync_NoPublicKey_ReturnsNull()
    {
        var fx = new Fixture();
        fx.Network.PublicKeys.Remove(ReceiverId);

        Assert.Null(await fx.Service.PrepareFileAsync(ReceiverId));
    }

    [Fact]
    public void ResolveIncomingKey_DecryptsAndCaches()
    {
        var fx = new Fixture();
        byte[] sessionKey = fx.Crypto.GenerateSessionKey();
        string encKey = Convert.ToBase64String(
            fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, sessionKey));

        byte[]? resolved = fx.Service.ResolveIncomingKey(ReceiverId, encKey);

        Assert.Equal(sessionKey, resolved);
        // второй раз — из кэша, без EncryptedKey
        Assert.Equal(sessionKey, fx.Service.ResolveIncomingKey(ReceiverId, null));
    }

    [Fact]
    public void ResolveIncomingKey_NoKeyAndNoEncrypted_ReturnsNull()
    {
        var fx = new Fixture();

        Assert.Null(fx.Service.ResolveIncomingKey(ReceiverId, null));
    }

    [Fact]
    public void ResolveHistoryKey_SelfMessage_UsesEncryptedKeySelf()
    {
        var fx = new Fixture();
        byte[] sessionKey = fx.Crypto.GenerateSessionKey();
        string encKeySelf = Convert.ToBase64String(
            fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, sessionKey));

        byte[]? resolved = fx.Service.ResolveHistoryKey(ReceiverId, SelfId, SelfId,
            encryptedKey: null, encryptedKeySelf: encKeySelf);

        Assert.Equal(sessionKey, resolved);
    }

    [Fact]
    public void ResolveHistoryKey_IncomingMessage_UsesEncryptedKey()
    {
        var fx = new Fixture();
        byte[] sessionKey = fx.Crypto.GenerateSessionKey();
        string encKey = Convert.ToBase64String(
            fx.Crypto.RsaEncrypt(fx.Sessions.Current!.PublicKeyPem, sessionKey));

        byte[]? resolved = fx.Service.ResolveHistoryKey(ReceiverId, SelfId, ReceiverId,
            encryptedKey: encKey, encryptedKeySelf: null);

        Assert.Equal(sessionKey, resolved);
        // закэширован — последующие записи без ключей расшифровываются из кэша
        Assert.Equal(sessionKey, fx.Service.ResolveHistoryKey(ReceiverId, SelfId, ReceiverId,
            encryptedKey: null, encryptedKeySelf: null));
    }

    [Fact]
    public void ResolveHistoryKey_NothingAvailable_ReturnsNull()
    {
        var fx = new Fixture();

        Assert.Null(fx.Service.ResolveHistoryKey(ReceiverId, SelfId, ReceiverId,
            encryptedKey: null, encryptedKeySelf: null));
    }

    [Fact]
    public async Task DecryptText_RoundTrip()
    {
        var fx = new Fixture();
        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "你好 🚀", null, "m-4");
        Assert.NotNull(payload);
        Assert.NotNull(payload.EncryptedData);
        byte[] sessionKey = fx.Dialogs.GetSessionKey(ReceiverId)!;

        string text = fx.Service.DecryptText(sessionKey,
            payload.EncryptedData.Nonce, payload.EncryptedData.Ciphertext, payload.EncryptedData.Tag);

        Assert.Equal("你好 🚀", text);
    }

    [Fact]
    public async Task DecryptText_WrongKey_Throws()
    {
        var fx = new Fixture();
        var payload = await fx.Service.ComposeTextAsync(ReceiverId, "text", null, "m-5");
        Assert.NotNull(payload);
        Assert.NotNull(payload.EncryptedData);
        byte[] wrongKey = fx.Crypto.GenerateSessionKey();

        Assert.ThrowsAny<Exception>(() => fx.Service.DecryptText(wrongKey,
            payload.EncryptedData.Nonce, payload.EncryptedData.Ciphertext, payload.EncryptedData.Tag));
    }
}
