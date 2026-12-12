using SecureChat.Crypto;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты групповой криптографии (Sender Keys ratchet, replay-защита, ротация)
/// и базовых примитивов <see cref="CryptoService"/> (AES-256-GCM, RSA-2048).
/// </summary>
public class ChannelCryptoTests
{
    private static byte[] Key(int seed)
    {
        var key = new byte[32];
        new Random(seed).NextBytes(key);
        return key;
    }

    private static (ChannelCrypto Sender, ChannelCrypto Receiver) Pair(int seed)
    {
        byte[] groupKey = Key(seed);
        var sender = new ChannelCrypto();
        sender.SetGroupKey("ch1", groupKey);
        var receiver = new ChannelCrypto();
        receiver.SetGroupKey("ch1", groupKey);
        return (sender, receiver);
    }

    [Fact]
    public void ChainKeyAndSendReceive_DeterministicPerSender_AndAdvances()
    {
        var groupKey = Key(1);
        Assert.Equal(ChannelCrypto.DeriveInitialChainKey(groupKey, 7), ChannelCrypto.DeriveInitialChainKey(groupKey, 7));
        Assert.NotEqual(ChannelCrypto.DeriveInitialChainKey(groupKey, 7), ChannelCrypto.DeriveInitialChainKey(groupKey, 8));

        var (sender, receiver) = Pair(2);
        var (k0, i0) = sender.GetNextMessageKey("ch1", senderId: 1)!.Value;
        var (k1, i1) = sender.GetNextMessageKey("ch1", senderId: 1)!.Value;
        Assert.Equal(0, i0);
        Assert.Equal(1, i1);
        Assert.NotEqual(k0, k1);
        Assert.Equal(k0, receiver.GetMessageKey("ch1", senderId: 1, i0));
    }

    [Fact]
    public void Receiver_CatchesUp_AndRejectsReplay()
    {
        var (sender, receiver) = Pair(4);
        byte[]? keyAt3 = null;
        for (int i = 0; i < 4; i++)
        {
            var (key, iter) = sender.GetNextMessageKey("ch1", 3)!.Value;
            if (iter == 3) keyAt3 = key;
        }

        Assert.Equal(keyAt3, receiver.GetMessageKey("ch1", senderId: 3, iteration: 3));
        Assert.Null(receiver.GetMessageKey("ch1", senderId: 3, iteration: 0));
        Assert.Null(receiver.GetMessageKey("ch1", senderId: 3, iteration: 3));
        Assert.NotNull(receiver.GetMessageKey("ch1", senderId: 3, iteration: 4));
    }

    [Fact]
    public void Rotation_ResetsChains_AndSameVersionIsIdempotent()
    {
        var crypto = new ChannelCrypto();
        Assert.Null(crypto.GetNextMessageKey("unknown", 1));

        long v0 = crypto.SetGroupKey("ch1", Key(6));
        var (oldKey, i0) = crypto.GetNextMessageKey("ch1", 2)!.Value;
        Assert.Equal(v0, crypto.SetGroupKey("ch1", Key(6), v0));
        var (_, i1) = crypto.GetNextMessageKey("ch1", 2)!.Value;
        Assert.Equal(0, i0);
        Assert.Equal(1, i1);

        long v2 = crypto.SetGroupKey("ch1", Key(66), version: 5);
        Assert.Equal(5, v2);
        var (newKey, newIter) = crypto.GetNextMessageKey("ch1", 2)!.Value;
        Assert.Equal(0, newIter);
        Assert.NotEqual(oldKey, newKey);
    }

    [Fact]
    public void HistoryAndCursor_DeriveWithoutStateMutation_AndAdvanceCursorPast()
    {
        var (sender, receiver) = Pair(7);
        var expected = Enumerable.Range(0, 5).Select(_ => sender.GetNextMessageKey("ch1", 4)!.Value).ToList();

        Assert.Equal(expected[4].MessageKey, receiver.DeriveMessageKeyAt("ch1", 4, 4));
        Assert.NotEqual(receiver.DeriveMessageKeyAt("ch1", 4, 2), receiver.DeriveMessageKeyAt("ch1", 4, 4));

        var restarted = new ChannelCrypto();
        restarted.SetGroupKey("ch1", receiver.GetGroupKey("ch1")!, 0);
        restarted.AdvanceCursorPast("ch1", 4, 2);
        restarted.AdvanceCursorPast("ch1", 4, 1);
        var (nextKey, nextIter) = restarted.GetNextMessageKey("ch1", 4)!.Value;
        Assert.Equal(3, nextIter);
        Assert.Equal(expected[3].MessageKey, nextKey);
    }

    [Fact]
    public void Reset_WipesAllSessionState()
    {
        var crypto = new ChannelCrypto();
        crypto.SetGroupKey("ch1", Key(1));
        crypto.GetNextMessageKey("ch1", 5);
        crypto.Reset();

        Assert.False(crypto.HasGroupKey("ch1"));
        Assert.Equal(-1, crypto.GetKeyVersion("ch1"));
        Assert.Null(crypto.GetGroupKey("ch1"));
        Assert.Null(crypto.GetNextMessageKey("ch1", 5));
    }

    [Fact]
    public void CryptoService_AesGcmAndRsa_RoundTripAndTamperDetection()
    {
        var crypto = new CryptoService();
        byte[] key = crypto.GenerateSessionKey();
        byte[] plain = "Привет, SecureChat!"u8.ToArray();

        var (ct, nonce, tag) = crypto.AesGcmEncrypt(key, plain);
        Assert.Equal(plain, crypto.AesGcmDecrypt(key, nonce, ct, tag));

        ct[0] ^= 0xFF;
        Assert.ThrowsAny<Exception>(() => crypto.AesGcmDecrypt(key, nonce, ct, tag));

        var (pub, priv) = crypto.GenerateRsaKeyPair();
        Assert.Equal(key, crypto.RsaDecrypt(priv, crypto.RsaEncrypt(pub, key)));
    }
}
