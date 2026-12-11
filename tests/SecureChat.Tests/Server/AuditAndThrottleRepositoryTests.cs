using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="AuditRepository"/> и <see cref="ThrottleRepository"/>.</summary>
public class AuditAndThrottleRepositoryTests : DatabaseTestBase
{
    [Fact]
    public void WriteAudit_GetAuditLog_RoundTrip()
    {
        int userId = RegisterTestUser("audit@test.local");

        Audit.WriteAudit(userId, "CreateChannel", targetId: null, result: "Ok", ip: "127.0.0.1", userAgent: "test-agent");
        Audit.WriteAudit(null, "FailedLogin", targetId: null, result: "InvalidCredentials", ip: "10.1.1.1");

        Assert.True(Audit.GetAuditLogCount() >= 2);
        var entry = Audit.GetAuditLog(limit: 100, offset: 0).Last(e => e.Action == "CreateChannel");
        Assert.Equal(userId, entry.ActorId);
        Assert.Equal("Ok", entry.Result);
        Assert.Equal("127.0.0.1", entry.IpAddress);
    }

    [Fact]
    public void IsLoginBlocked_BlocksByEmailOrIpAtThreshold()
    {
        for (int i = 0; i < 4; i++) Throttle.RecordFailedLogin("brute@test.local", "10.0.0.1");
        Assert.False(Throttle.IsLoginBlocked("brute@test.local", "10.0.0.1", TimeSpan.FromMinutes(15), maxAttempts: 5));

        Throttle.RecordFailedLogin("other@test.local", "10.0.0.1");
        Assert.True(Throttle.IsLoginBlocked("any@test.local", "10.0.0.1", TimeSpan.FromMinutes(15), maxAttempts: 5));
        Assert.False(Throttle.IsLoginBlocked("any@test.local", "10.0.0.99", TimeSpan.FromMinutes(15), maxAttempts: 5));
    }

    [Fact]
    public void TryReserveEmailSend_LimitsPerEmailWithinWindow()
    {
        for (int i = 0; i < 3; i++)
            Assert.True(Throttle.TryReserveEmailSend("rateA@test.local", TimeSpan.FromMinutes(10), maxAttempts: 3));

        Assert.False(Throttle.TryReserveEmailSend("rateA@test.local", TimeSpan.FromMinutes(10), maxAttempts: 3));
        Assert.True(Throttle.TryReserveEmailSend("rateB@test.local", TimeSpan.FromMinutes(10), maxAttempts: 3));
    }
}
