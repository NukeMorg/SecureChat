using SecureChat.Client.Services;
using SecureChat.Crypto;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты клиентских сервисов: кэш публичных ключей, менеджер сессионных ключей диалогов,
/// нормализация URL хаба и DPAPI-защита секретов.
/// </summary>
public class ClientServicesTests
{
    [Fact]
    public async Task ContactPublicKeyService_FetchesCachesAndHandlesUnknown()
    {
        var network = new FakeNetworkService();
        network.PublicKeys[11] = "PK-11";
        var service = new ContactPublicKeyService(network);

        Assert.Equal("PK-11", await service.ResolveAsync(11));
        Assert.Equal("PK-11", await service.ResolveAsync(11));
        Assert.Single(network.PublicKeyRequests);
        Assert.Null(await service.ResolveAsync(99));

        service.Set(5, "PK-5");
        Assert.Equal("PK-5", service.GetCached(5));
    }

    [Fact]
    public void DialogManager_GeneratesDistinctKeys_AndZeroesOnClear()
    {
        var manager = new DialogManager(new CryptoService());
        byte[] k1 = manager.GetOrCreateSessionKey(1);
        byte[] k2 = manager.GetOrCreateSessionKey(2);

        Assert.Same(k1, manager.GetOrCreateSessionKey(1));
        Assert.Equal(32, k1.Length);
        Assert.NotEqual(k1, k2);

        manager.ClearSessionKeys();
        Assert.Null(manager.GetSessionKey(1));
        Assert.True(k1.All(b => b == 0));
    }

    [Theory]
    [InlineData("http://localhost:9000/", "http://localhost:9000/hub")]
    [InlineData("wss://chat.example.com/", "https://chat.example.com/hub")]
    [InlineData("localhost:9000", "http://localhost:9000/hub")]
    [InlineData("   ws://chat.local:8080/   ", "http://chat.local:8080/hub")]
    public void NormalizeHubUrl_FormatsCorrectly(string input, string expected) =>
        Assert.Equal(expected, NetworkService.NormalizeHubUrl(input));

    [Theory]
    [InlineData("Токен-сессии-12345")]
    [InlineData("")]
    public void SecretProtector_ProtectAndUnprotect_RoundTrips(string secret)
    {
        string protectedValue = SecretProtector.Protect(secret);
        Assert.True(SecretProtector.IsProtected(protectedValue));
        Assert.Equal(secret, SecretProtector.Unprotect(protectedValue));
    }

    [Fact]
    public void SecretProtector_HandlesLegacyPlaintextAndCorruptedData()
    {
        Assert.False(SecretProtector.IsProtected("plain-token"));
        Assert.Equal("plain-token", SecretProtector.Unprotect("plain-token"));
        Assert.Null(SecretProtector.Unprotect("dpapi:not-base64!!"));
        Assert.Null(SecretProtector.Unprotect("dpapi:" + Convert.ToBase64String(new byte[] { 1, 2, 3, 4 })));
    }
}
