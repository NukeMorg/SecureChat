using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SecureChat.Core;
using Serilog;

namespace SecureChat.Client.Services;

/// <summary>Сессия, сохраняемая в config.json для автоматического входа.</summary>
public record AutoLoginSession(int UserId, string Username, string DisplayName, string Token, string PublicKey, string PrivateKey, string Role);

/// <summary>Сохранённые учётные данные для предзаполнения формы входа.</summary>
public sealed record SavedCredentials(string PublicKeyPem, string PrivateKeyPem, bool RememberMe, string Login);

/// <summary>
/// Работа с %APPDATA%\SecureChat\config.json: предзаполнение формы входа,
/// сохранение сессии (токен и приватный ключ шифруются через DPAPI) и
/// автоматический вход по сохранённому токену (Hello-рукопожатие).
/// Экземплярный сервис (singleton в DI) — не статический класс.
/// </summary>
public sealed class ConfigService : IConfigService
{
    /// <summary>Fallback-адрес для локальной разработки (без appsettings.json рядом с exe).</summary>
    public const string DefaultServerUrl = "ws://localhost:9000/";

    private readonly INetworkService _network;

    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(ConfigService));

    /// <inheritdoc />
    public string ServerUrl { get; }

    public ConfigService(INetworkService network, IConfiguration configuration)
    {
        _network = network;
        // Приоритет: override в config.json → "Server:Url" из appsettings.json → локальный dev-адрес.
        ServerUrl = ReadServerUrlOverride()
            ?? NonEmpty(configuration["Server:Url"])
            ?? DefaultServerUrl;
        Log.Information("Server URL: {ServerUrl}", ServerUrl);
    }

    private static string ConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SecureChat");

    private static string ConfigFile => Path.Combine(ConfigDir, "config.json");

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Ручной override адреса сервера ("ServerUrl" в config.json) — смена без пересборки клиента.</summary>
    private static string? ReadServerUrlOverride()
    {
        try
        {
            if (!File.Exists(ConfigFile)) return null;
            var cfg = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ConfigFile));
            if (cfg != null && cfg.TryGetValue("ServerUrl", out var url))
                return NonEmpty(url);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read ServerUrl from config.json");
        }
        return null;
    }

    /// <summary>Читает сохранённые ключи и предзаполнение формы входа; null — файла нет.</summary>
    public SavedCredentials? ReadSavedCredentials()
    {
        try
        {
            if (!File.Exists(ConfigFile)) return null;
            var cfg = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ConfigFile));
            if (cfg == null) return null;

            cfg.TryGetValue("PublicKey", out var pub);
            string? priv = null;
            if (cfg.TryGetValue("PrivateKey", out var privEnc))
                priv = SecretProtector.Unprotect(privEnc);
            bool remember = cfg.TryGetValue("RememberMe", out var rem) && rem == "true";
            cfg.TryGetValue("Login", out var login);

            return new SavedCredentials(pub ?? "", priv ?? "", remember, login ?? "");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read config.json");
            return null;
        }
    }

    /// <summary>Сохраняет сессию пользователя. При rememberMe=false (в т.ч. после регистрации) автологин отключён.</summary>
    public void SaveSession(AutoLoginSession session, bool rememberMe, string? login)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var cfg = new Dictionary<string, string>
            {
                ["ClientId"] = session.UserId.ToString(),
                ["Username"] = session.Username,
                ["DisplayName"] = session.DisplayName,
                // секреты шифруются через DPAPI (CurrentUser)
                ["Token"] = SecretProtector.Protect(session.Token),
                ["PublicKey"] = session.PublicKey,
                ["PrivateKey"] = SecretProtector.Protect(session.PrivateKey),
                ["Theme"] = App.CurrentTheme,
                ["RememberMe"] = rememberMe ? "true" : "false"
            };
            if (rememberMe && !string.IsNullOrWhiteSpace(login))
                cfg["Login"] = login;

            File.WriteAllText(ConfigFile, JsonSerializer.Serialize(cfg));
            Log.Debug("config.json saved");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save config.json");
        }
    }

    /// <summary>Отключает автологин, не трогая сохранённые ключи.</summary>
    public void ClearAutoLoginState()
    {
        try
        {
            if (!File.Exists(ConfigFile)) return;
            var cfg = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ConfigFile));
            if (cfg == null) return;
            cfg["RememberMe"] = "false";
            cfg.Remove("Login");
            File.WriteAllText(ConfigFile, JsonSerializer.Serialize(cfg));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to clear auto-login");
        }
    }

    /// <summary>Читает сохранённую сессию для автологина; null — автологин невозможен.</summary>
    public AutoLoginSession? ReadAutoLoginConfig()
    {
        try
        {
            if (!File.Exists(ConfigFile)) return null;
            var cfg = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ConfigFile));
            if (cfg == null) return null;
            if (!cfg.TryGetValue("RememberMe", out var rem) || rem != "true") return null;
            if (!cfg.TryGetValue("Token", out var tokenRaw) || string.IsNullOrEmpty(tokenRaw)) return null;
            if (!cfg.TryGetValue("PublicKey", out var pub) || string.IsNullOrEmpty(pub)) return null;
            if (!cfg.TryGetValue("PrivateKey", out var privRaw) || string.IsNullOrEmpty(privRaw)) return null;
            if (!cfg.TryGetValue("ClientId", out var idStr) || !int.TryParse(idStr, out var id)) return null;
            cfg.TryGetValue("Username", out var username);
            if (!cfg.TryGetValue("DisplayName", out var displayName) || string.IsNullOrEmpty(displayName))
                cfg.TryGetValue("UserName", out displayName);
            if (string.IsNullOrEmpty(displayName) && string.IsNullOrEmpty(username)) return null;

            string? token = SecretProtector.Unprotect(tokenRaw);
            string? privateKey = SecretProtector.Unprotect(privRaw);
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(privateKey)) return null;

            return new AutoLoginSession(id, username ?? "", displayName ?? username ?? "", token, pub, privateKey, "Employee");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read auto-login");
            return null;
        }
    }

    /// <summary>Блокирующая попытка автологина по сохранённому токену (Hello-рукопожатие) с таймаутом.</summary>
    public AutoLoginSession? TryAutoLoginBlocking(AutoLoginSession saved, int timeoutMs)
    {
        try
        {
            return Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                try
                {
                    await _network.ConnectAsync(ServerUrl, DefaultServerUrl).WaitAsync(cts.Token);

                    // Hello возвращает ответ прямо из вызова — событий-подтверждений не нужно
                    var resp = await _network.HelloAsync(
                        new HelloPayload { ClientId = saved.UserId, Token = saved.Token }).WaitAsync(cts.Token);
                    if (resp == null || resp.Status != "Ok") return null;

                    return new AutoLoginSession(
                        resp.UserId,
                        string.IsNullOrEmpty(resp.Username) ? saved.Username : resp.Username,
                        string.IsNullOrEmpty(resp.DisplayName) ? saved.DisplayName : resp.DisplayName,
                        saved.Token, saved.PublicKey, saved.PrivateKey,
                        string.IsNullOrEmpty(resp.Role) ? "Employee" : resp.Role);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "TryAutoLoginBlocking failed");
                    try { _network.Disconnect(); } catch { }
                    return null;
                }
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TryAutoLoginBlocking outer error");
            try { _network.Disconnect(); } catch { }
            return null;
        }
    }
}
