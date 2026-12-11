using System.Text.Json.Serialization;

namespace SecureChat.Core;

/// <summary>
/// Запрос на обновление профиля (смена отображаемого имени).
/// </summary>
public class UpdateProfilePayload
{
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
}

/// <summary>
/// Уведомление об обновлении профиля пользователя.
/// </summary>
public class UserProfileUpdatedPayload
{
    [JsonPropertyName("UserId")] public int UserId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
}

/// <summary>
/// Обновление статуса пользователя (≤ 100 символов).
/// </summary>
public class UpdateStatusPayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
}

/// <summary>
/// Загрузка аватара: PNG (после клиентского re-encode), ≤ 2 МБ.
/// </summary>
public class UploadAvatarPayload
{
    [JsonPropertyName("DataBase64")] public string DataBase64 { get; set; } = "";
}

/// <summary>
/// Запрос профиля пользователя.
/// </summary>
public class GetUserProfilePayload
{
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
}

/// <summary>
/// Профиль пользователя: публичные данные.
/// </summary>
public class UserProfileDto
{
    [JsonPropertyName("UserId")] public int UserId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
    [JsonPropertyName("Role")] public string Role { get; set; } = "Employee";
    [JsonPropertyName("IsOnline")] public bool IsOnline { get; set; }
    [JsonPropertyName("AvatarBase64")] public string? AvatarBase64 { get; set; }
}
