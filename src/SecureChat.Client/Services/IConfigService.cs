namespace SecureChat.Client.Services;

/// <summary>
/// Работа с %APPDATA%\SecureChat\config.json: предзаполнение формы входа,
/// сохранение сессии (токен и приватный ключ шифруются через DPAPI) и
/// автологин по сохранённому JWT (Hello-рукопожатие). Абстракция — для DI и тестов.
/// </summary>
public interface IConfigService
{
    /// <summary>Адрес сервера: override из config.json → "Server:Url" из appsettings.json → dev-константа.</summary>
    string ServerUrl { get; }

    /// <summary>Читает сохранённые ключи и предзаполнение формы входа; null — файла нет.</summary>
    SavedCredentials? ReadSavedCredentials();

    /// <summary>Сохраняет сессию пользователя. При rememberMe=false (в т.ч. после регистрации) автологин отключён.</summary>
    void SaveSession(AutoLoginSession session, bool rememberMe, string? login);

    /// <summary>Отключает автологин, не трогая сохранённые ключи.</summary>
    void ClearAutoLoginState();

    /// <summary>Читает сохранённую сессию для автологина; null — автологин невозможен.</summary>
    AutoLoginSession? ReadAutoLoginConfig();

    /// <summary>Блокирующая попытка автологина по сохранённому токену (Hello-рукопожатие) с таймаутом.</summary>
    AutoLoginSession? TryAutoLoginBlocking(AutoLoginSession saved, int timeoutMs);
}
