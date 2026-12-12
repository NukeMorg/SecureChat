using SecureChat.Server;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="ConnectionRegistry"/>: привязка соединений, ребинд и потокобезопасность.</summary>
public class ConnectionRegistryTests
{
    [Fact]
    public void Register_TracksMultipleConnectionsIdempotently()
    {
        var registry = new ConnectionRegistry();
        Assert.Null(registry.GetUserId("no-such-conn"));

        registry.Register(1, "conn-A");
        registry.Register(1, "conn-A");
        registry.Register(1, "conn-B");

        Assert.Equal(1, registry.GetUserId("conn-A"));
        Assert.True(registry.IsOnline(1));
        Assert.Equal(2, registry.GetConnections(1).Count);
    }

    [Fact]
    public void Unregister_GoesOfflineOnlyAfterLastConnection()
    {
        var registry = new ConnectionRegistry();
        Assert.False(registry.Unregister("ghost", out _));

        registry.Register(1, "conn-A");
        registry.Register(1, "conn-B");

        Assert.False(registry.Unregister("conn-A", out _));
        Assert.True(registry.IsOnline(1));
        Assert.Equal(["conn-B"], registry.GetConnections(1));

        Assert.True(registry.Unregister("conn-B", out int uid));
        Assert.Equal(1, uid);
        Assert.False(registry.IsOnline(1));
    }

    [Fact]
    public void Register_RebindingConnectionRemovesOldUserLink()
    {
        var registry = new ConnectionRegistry();
        registry.Register(1, "conn-A");
        registry.Register(2, "conn-A");

        Assert.Equal(2, registry.GetUserId("conn-A"));
        Assert.False(registry.IsOnline(1));
        Assert.True(registry.IsOnline(2));
    }

    [Fact]
    public async Task ConcurrentRegisterUnregister_RemainsConsistent()
    {
        var registry = new ConnectionRegistry();
        var tasks = Enumerable.Range(1, 8).Select(async worker =>
        {
            for (int i = 0; i < 150; i++)
            {
                string conn = $"conn-{worker}-{i}";
                registry.Register(worker, conn);
                Assert.Equal(worker, registry.GetUserId(conn));
                registry.Unregister(conn, out _);
            }
            await Task.Yield();
        });

        await Task.WhenAll(tasks);
        for (int w = 1; w <= 8; w++) Assert.False(registry.IsOnline(w));
    }
}
