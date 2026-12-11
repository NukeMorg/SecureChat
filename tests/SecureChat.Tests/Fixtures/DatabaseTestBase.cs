using SecureChat.Server;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Общая база тестов данных: временная БД на тест + фабрика (схема/миграции) +
/// все репозитории. Каждый тест-класс наследуется и тестирует свой репозиторий;
/// соседние репозитории доступны для раскладки данных (например, каналы для сообщений).
/// </summary>
[Collection(nameof(ServerDatabaseCollection))]
public abstract class DatabaseTestBase : IDisposable
{
    private readonly TempDbDirectory _tempDir;

    protected SqliteConnectionFactory Factory { get; }
    protected IUserRepository Users { get; }
    protected IThrottleRepository Throttle { get; }
    protected IMessageRepository Messages { get; }
    protected IChannelRepository Channels { get; }
    protected IAuditRepository Audit { get; }

    protected DatabaseTestBase()
    {
        _tempDir = new TempDbDirectory();
        Factory = new SqliteConnectionFactory(_tempDir.ConnectionString);
        Factory.Initialize();
        Users = new UserRepository(Factory);
        Throttle = new ThrottleRepository(Factory);
        Messages = new MessageRepository(Factory);
        Channels = new ChannelRepository(Factory);
        Audit = new AuditRepository(Factory);
    }

    private int _userSeq;

    protected int RegisterTestUser(string email, string password = "Passw0rd!x", string name = "User", string? username = null)
    {
        string finalUsername = username ?? $"user_{System.Threading.Interlocked.Increment(ref _userSeq)}";
        return Users.RegisterUser(email, password, finalUsername, name, "-----BEGIN PUBLIC KEY-----TEST-----END PUBLIC KEY-----")
            ?? throw new InvalidOperationException($"RegisterUser failed for {email}");
    }

    public void Dispose() => _tempDir.Dispose();
}
