using System;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="ThrottleRepository"/>: брутфорс-защита логина и лимит писем.</summary>
public class ThrottleRepositoryTests : DatabaseTestBase
{
    [Fact]
    public void IsLoginBlocked_BelowMaxAttempts_ReturnsFalse()
    {
        string email = "brute1@test.local";
        for (int i = 0; i < 4; i++) Throttle.RecordFailedLogin(email, "10.0.0.1");

        Assert.False(Throttle.IsLoginBlocked(email, "10.0.0.1", TimeSpan.FromMinutes(15), maxAttempts: 5));
    }

    [Fact]
    public void IsLoginBlocked_AtMaxAttempts_ReturnsTrue()
    {
        string email = "brute2@test.local";
        for (int i = 0; i < 5; i++) Throttle.RecordFailedLogin(email, "10.0.0.2");

        Assert.True(Throttle.IsLoginBlocked(email, "10.0.0.2", TimeSpan.FromMinutes(15), maxAttempts: 5));
    }

    [Fact]
    public void IsLoginBlocked_BlocksByIpRegardlessOfEmail()
    {
        for (int i = 0; i < 5; i++) Throttle.RecordFailedLogin($"victim{i}@test.local", "10.0.0.3");

        // та же IP, другой email — тоже заблокирован (условие Email OR IpAddress)
        Assert.True(Throttle.IsLoginBlocked("other@test.local", "10.0.0.3", TimeSpan.FromMinutes(15), maxAttempts: 5));
        // другая IP и другой email — не заблокирован
        Assert.False(Throttle.IsLoginBlocked("other@test.local", "10.0.0.99", TimeSpan.FromMinutes(15), maxAttempts: 5));
    }

    [Fact]
    public void TryReserveEmailSend_LimitsWithinWindow()
    {
        string email = "ratelimit@test.local";

        Assert.True(Throttle.TryReserveEmailSend(email, TimeSpan.FromMinutes(10), maxAttempts: 3));
        Assert.True(Throttle.TryReserveEmailSend(email, TimeSpan.FromMinutes(10), maxAttempts: 3));
        Assert.True(Throttle.TryReserveEmailSend(email, TimeSpan.FromMinutes(10), maxAttempts: 3));
        Assert.False(Throttle.TryReserveEmailSend(email, TimeSpan.FromMinutes(10), maxAttempts: 3));
    }

    [Fact]
    public void TryReserveEmailSend_PerEmailIndependent()
    {
        Assert.True(Throttle.TryReserveEmailSend("rateA@test.local", TimeSpan.FromMinutes(10), maxAttempts: 1));
        Assert.False(Throttle.TryReserveEmailSend("rateA@test.local", TimeSpan.FromMinutes(10), maxAttempts: 1));
        Assert.True(Throttle.TryReserveEmailSend("rateB@test.local", TimeSpan.FromMinutes(10), maxAttempts: 1));
    }
}
