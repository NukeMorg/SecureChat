using Microsoft.Extensions.Options;
using SecureChat.Server;
using SecureChat.Server.Auth;
using SecureChat.Server.Configuration;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты SessionRepository: выпуск/валидация по jti, срок, активность, ревокация.</summary>
[Collection(nameof(ServerDatabaseCollection))]
public class SessionRepositoryTests : IDisposable
{
    private readonly TempDbDirectory _tempDir;
    private readonly IUserRepository _users;
    private readonly IJwtTokenService _tokens;
    private readonly ISessionRepository _sessions;

    public SessionRepositoryTests()
    {
        _tempDir = new TempDbDirectory();
        var factory = new SqliteConnectionFactory(_tempDir.ConnectionString);
        factory.Initialize();
        _users = new UserRepository(factory);
        _tokens = new JwtTokenService(Options.Create(new JwtOptions
        {
            Secret = "session-repo-test-secret-0123456789abcdef-0123456789abcdef"
        }));
        _sessions = new SessionRepository(factory, _tokens);
        _sessions.Initialize();
    }

    public void Dispose() => _tempDir.Dispose();

    private int RegisterUser(string email) =>
        _users.RegisterUser(email, "Passw0rd!x", $"u_{Guid.NewGuid():N}"[..16], "User", "PK")
        ?? throw new InvalidOperationException($"RegisterUser failed for {email}");

    [Fact]
    public void Create_Validate_RoundTrip_AndRejectsUnknownOrTampered()
    {
        int userId = RegisterUser("sess@test.local");
        var issued = _tokens.Issue(userId, "User", "Employee");
        _sessions.Create(userId, issued);

        Assert.Equal(userId, _sessions.Validate(issued.Token));
        Assert.Null(_sessions.Validate("no-such-token"));
        Assert.Null(_sessions.Validate(issued.Token[..^3] + "xxx"));
    }

    [Fact]
    public void Validate_ExpiredOrInactiveUser_ReturnsNull()
    {
        int userId = RegisterUser("inactive@test.local");
        var expired = new IssuedToken(_tokens.Issue(userId, "User", "Employee").Token,
            Guid.NewGuid().ToString("N"), DateTime.UtcNow.AddMinutes(-1));
        _sessions.Create(userId, expired);
        Assert.Null(_sessions.Validate(expired.Token));

        var active = _tokens.Issue(userId, "User", "Employee");
        _sessions.Create(userId, active);
        _users.SetUserActive(userId, false);
        Assert.Null(_sessions.Validate(active.Token));
    }

    [Fact]
    public void Revoke_AndRevokeAllForUser_InvalidateSessions()
    {
        int userId = RegisterUser("revoke@test.local");
        var t1 = _tokens.Issue(userId, "User", "Employee");
        var t2 = _tokens.Issue(userId, "User", "Employee");
        _sessions.Create(userId, t1);
        _sessions.Create(userId, t2);

        _sessions.Revoke(t1.Token);
        Assert.Null(_sessions.Validate(t1.Token));
        Assert.Equal(userId, _sessions.Validate(t2.Token));

        _sessions.RevokeAllForUser(userId);
        Assert.Null(_sessions.Validate(t2.Token));
    }
}
