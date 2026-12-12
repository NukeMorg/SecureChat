using Microsoft.Extensions.Options;
using SecureChat.Server;
using SecureChat.Server.Configuration;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="RateLimiter"/> и <see cref="EmailService"/>.</summary>
public class RateLimiterAndEmailTests
{
    [Fact]
    public void RateLimiter_EnforcesLimitPerKey_AndResets()
    {
        var limiter = new RateLimiter();
        var window = TimeSpan.FromSeconds(10);

        Assert.True(limiter.TryAcquire("conn-A", 2, window));
        Assert.True(limiter.TryAcquire("conn-A", 2, window));
        Assert.False(limiter.TryAcquire("conn-A", 2, window));
        Assert.True(limiter.TryAcquire("conn-B", 2, window));

        limiter.Reset("conn-A");
        Assert.True(limiter.TryAcquire("conn-A", 2, window));
    }

    [Fact]
    public void RateLimiter_ResetsAfterWindowExpires()
    {
        var limiter = new RateLimiter();
        var tiny = TimeSpan.FromMilliseconds(50);

        Assert.True(limiter.TryAcquire("conn-1", 1, tiny));
        Assert.False(limiter.TryAcquire("conn-1", 1, tiny));
        Thread.Sleep(80);
        Assert.True(limiter.TryAcquire("conn-1", 1, tiny));
    }

    [Fact]
    public void EmailService_GeneratesSixDigitRandomCodes()
    {
        var service = new EmailService(Options.Create(new SmtpOptions()));
        var codes = Enumerable.Range(0, 30).Select(_ => service.GenerateVerificationCode()).ToList();

        Assert.All(codes, c => Assert.Matches(@"^\d{6}$", c));
        Assert.True(codes.Distinct().Count() > 1);
    }

    [Fact]
    public async Task EmailService_DevModeAndEmptyCredentials_ReturnTrueWithoutThrow()
    {
        var dev = new EmailService(Options.Create(new SmtpOptions { UseRealSmtp = false }));
        var emptyReal = new EmailService(Options.Create(new SmtpOptions { UseRealSmtp = true }));

        Assert.True(await dev.SendVerificationCodeAsync("user@example.com", "123456"));
        Assert.True(await emptyReal.SendVerificationCodeAsync("user@example.com", "654321"));
    }
}
