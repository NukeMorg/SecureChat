using SecureChat.Client.Services;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="ContactPublicKeyService"/>: кэширование, typed-запрос,
/// NotFound для неизвестного контакта, отсутствие повторных сетевых запросов.
/// </summary>
public class ContactPublicKeyServiceTests
{
    private static (FakeNetworkService Network, ContactPublicKeyService Service) Make()
    {
        var network = new FakeNetworkService();
        return (network, new ContactPublicKeyService(network));
    }

    [Fact]
    public async Task ResolveAsync_FetchesAndCaches()
    {
        var (network, service) = Make();
        network.PublicKeys[11] = "PK-11";

        var key = await service.ResolveAsync(11);

        Assert.Equal("PK-11", key);
        Assert.Equal("PK-11", service.GetCached(11));
    }

    [Fact]
    public async Task ResolveAsync_SecondCall_ServedFromCache()
    {
        var (network, service) = Make();
        network.PublicKeys[11] = "PK-11";

        await service.ResolveAsync(11);
        await service.ResolveAsync(11); // второй вызов не должен ходить в сеть

        Assert.Single(network.PublicKeyRequests);
    }

    [Fact]
    public async Task ResolveAsync_UnknownContact_ReturnsNull()
    {
        var (network, service) = Make(); // фейк ответит NotFound

        Assert.Null(await service.ResolveAsync(11));
    }

    [Fact]
    public void Set_GetCached_RoundTrip()
    {
        var (network, service) = Make();

        service.Set(5, "PK-5");

        Assert.Equal("PK-5", service.GetCached(5));
        Assert.Null(service.GetCached(6));
    }
}
