namespace SecureChat.Client.Services;

/// <summary>
/// Данные аутентифицированного пользователя: идентификация, JWT-токен, адрес сервера
/// и RSA-ключи для E2E. Создаётся один раз при входе (или автологине) и кладётся в
/// <see cref="ISessionContext"/>; ViewModel'и получают её через конструктор —
/// секреты больше не протягиваются параметрами через окна.
/// </summary>
public class UserSession
{
    public int UserId { get; }
    /// <summary>Уникальный хэндл пользователя.</summary>
    public string Username { get; set; }
    /// <summary>Отображаемое имя; обновляется при смене профиля (UpdateProfile).</summary>
    public string DisplayName { get; set; }
    public string Token { get; }
    public string ServerUrl { get; }
    public string PublicKeyPem { get; }
    public string PrivateKeyPem { get; }
    /// <summary>Серверная роль на момент входа ("Admin" | "Employee").</summary>
    public string Role { get; set; }

    public UserSession(int userId, string username, string displayName, string token, string serverUrl,
        string publicKeyPem, string privateKeyPem, string role)
    {
        UserId = userId;
        Username = username;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? username : displayName;
        Token = token;
        ServerUrl = serverUrl;
        PublicKeyPem = publicKeyPem;
        PrivateKeyPem = privateKeyPem;
        Role = string.IsNullOrEmpty(role) ? "Employee" : role;
    }
}

/// <summary>Текущая сессия приложения: заполняется при входе, очищается при смене аккаунта.</summary>
public interface ISessionContext
{
    UserSession? Current { get; }
    void Set(UserSession session);
    void Clear();
}

/// <summary>Singleton-реализация контекста сессии (регистрируется в DI).</summary>
public sealed class SessionContext : ISessionContext
{
    public UserSession? Current { get; private set; }
    public void Set(UserSession session) => Current = session;
    public void Clear() => Current = null;
}
