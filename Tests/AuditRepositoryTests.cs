using System.Linq;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="AuditRepository"/>: append-only запись и постраничное чтение.</summary>
public class AuditRepositoryTests : DatabaseTestBase
{
    [Fact]
    public void WriteAudit_GetAuditLog_RoundTrip()
    {
        int userId = RegisterTestUser("audit@test.local");

        Audit.WriteAudit(userId, "CreateChannel", targetId: null, result: "Ok", ip: "127.0.0.1", userAgent: "test-agent");
        Audit.WriteAudit(null, "FailedLogin", targetId: null, result: "InvalidCredentials", ip: "10.1.1.1");

        Assert.True(Audit.GetAuditLogCount() >= 2);

        var entries = Audit.GetAuditLog(limit: 100, offset: 0);
        var ours = entries.Where(e => e.Action == "CreateChannel").ToList();
        Assert.NotEmpty(ours);
        var entry = ours[^1];
        Assert.Equal(userId, entry.ActorId);
        Assert.Equal("Ok", entry.Result);
        Assert.Equal("127.0.0.1", entry.IpAddress);
        Assert.False(string.IsNullOrEmpty(entry.Timestamp));
    }
}
