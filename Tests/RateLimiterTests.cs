using SecureChat.Server;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты RateLimiter: фиксированное окно, лимит на ключ, сброс и независимость ключей.
/// Антиспам-защита сообщений в хабе построена именно на этом классе.
/// </summary>
public class RateLimiterTests
{
    [Fact]
    public void TryAcquire_AllowsUpToLimit_ThenRejects()
    {
        var limiter = new RateLimiter();

        for (int i = 0; i < 5; i++)
            Assert.True(limiter.TryAcquire("conn-1", limit: 5, window: TimeSpan.FromSeconds(10)));

        Assert.False(limiter.TryAcquire("conn-1", limit: 5, window: TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void TryAcquire_KeysAreIndependent()
    {
        var limiter = new RateLimiter();

        Assert.True(limiter.TryAcquire("conn-A", limit: 1, window: TimeSpan.FromSeconds(10)));
        Assert.False(limiter.TryAcquire("conn-A", limit: 1, window: TimeSpan.FromSeconds(10)));
        Assert.True(limiter.TryAcquire("conn-B", limit: 1, window: TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Reset_ClearsBucket()
    {
        var limiter = new RateLimiter();

        Assert.True(limiter.TryAcquire("conn-1", limit: 1, window: TimeSpan.FromSeconds(10)));
        Assert.False(limiter.TryAcquire("conn-1", limit: 1, window: TimeSpan.FromSeconds(10)));

        limiter.Reset("conn-1");
        Assert.True(limiter.TryAcquire("conn-1", limit: 1, window: TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void TryAcquire_NewWindow_ResetsCounter()
    {
        var limiter = new RateLimiter();
        var tinyWindow = TimeSpan.FromMilliseconds(50);

        Assert.True(limiter.TryAcquire("conn-1", limit: 1, window: tinyWindow));
        Assert.False(limiter.TryAcquire("conn-1", limit: 1, window: tinyWindow));

        Thread.Sleep(80); // окно истекло — счётчик обнуляется

        Assert.True(limiter.TryAcquire("conn-1", limit: 1, window: tinyWindow));
    }
}
