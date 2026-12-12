using System.Text.Json.Serialization;

namespace SecureChat.Core;

/// <summary>
/// Запрос отправки кода подтверждения на Email.
/// </summary>
public class SendEmailCodePayload
{
    [JsonPropertyName("Email")] public string Email { get; set; } = "";
    [JsonPropertyName("Purpose")] public string Purpose { get; set; } = "Register"; // "Register" или "Login"
}

/// <summary>
/// Ответ на запрос отправки кода.
/// </summary>
public class SendEmailCodeResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = ""; // "Ok", "InvalidEmail", "RateLimit", "SendFailed"
    [JsonPropertyName("Message")] public string Message { get; set; } = "";
}

/// <summary>
/// Запрос авторизации по email/паролю.
/// </summary>
public class LoginPayload
{
    [JsonPropertyName("Email")] public string Email { get; set; } = "";
    [JsonPropertyName("Password")] public string Password { get; set; } = "";
}

/// <summary>
/// Ответ на авторизацию.
/// </summary>
public class LoginResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = ""; // "Ok", "InvalidCredentials", "RateLimited", "Banned"
    [JsonPropertyName("UserId")] public int UserId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("Token")] public string Token { get; set; } = "";
    [JsonPropertyName("Role")] public string Role { get; set; } = "Employee";
}

/// <summary>
/// Регистрация с обязательным подтверждением кодом из письма.
/// </summary>
public class RegisterAccountPayload
{
    [JsonPropertyName("Email")] public string Email { get; set; } = "";
    [JsonPropertyName("Code")] public string Code { get; set; } = "";       // код из письма
    [JsonPropertyName("Password")] public string Password { get; set; } = "";
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("PublicKey")] public string PublicKey { get; set; } = "";
}

/// <summary>
/// Ответ на регистрацию.
/// </summary>
public class RegisterAccountResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = ""; // "Ok", "InvalidCode", "CodeExpired", "CodeLocked", "UserExists", "UsernameTaken", "InvalidEmail", "WeakPassword", "InvalidUsername", "InvalidDisplayName", "Error"
    [JsonPropertyName("AssignedId")] public int AssignedId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("Token")] public string Token { get; set; } = "";
    [JsonPropertyName("Role")] public string Role { get; set; } = "Employee";
}

/// <summary>
/// Приветствие после подключения (идентификация клиента).
/// </summary>
public class HelloPayload
{
    [JsonPropertyName("ClientId")] public int ClientId { get; set; }
    [JsonPropertyName("Token")] public string? Token { get; set; }
}

/// <summary>
/// Ответ на Hello.
/// </summary>
public class HelloResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
    [JsonPropertyName("UserId")] public int UserId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("Role")] public string Role { get; set; } = "Employee";
}

/// <summary>
/// Смена пароля: текущий + новый. После успеха все сессии отзываются.
/// </summary>
public class ChangePasswordPayload
{
    [JsonPropertyName("CurrentPassword")] public string CurrentPassword { get; set; } = "";
    [JsonPropertyName("NewPassword")] public string NewPassword { get; set; } = "";
}

/// <summary>
/// Публикация/обновление публичного RSA-ключа (вход с нового устройства, где ключи
/// сгенерированы заново). Сервер проверяет формат PEM и сохраняет; сессия должна быть активна.
/// </summary>
public class UpdatePublicKeyPayload
{
    [JsonPropertyName("PublicKey")] public string PublicKey { get; set; } = "";
}
