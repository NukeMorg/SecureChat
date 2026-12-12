using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SecureChat.Core;

/// <summary>
/// Запрос публичного ключа пользователя.
/// </summary>
public class GetPublicKeyPayload
{
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
}

/// <summary>
/// Ответ с публичным ключом.
/// </summary>
public class PublicKeyResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
    [JsonPropertyName("PublicKey")] public string PublicKey { get; set; } = "";
}

/// <summary>
/// Запрос информации о пользователе.
/// </summary>
public class GetUserInfoPayload
{
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
}

/// <summary>
/// Ответ с информацией о пользователе.
/// </summary>
public class UserInfoResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
    [JsonPropertyName("UserId")] public int UserId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
}

/// <summary>
/// Краткая информация о пользователе для списка контактов.
/// </summary>
public class UserInfo
{
    [JsonPropertyName("Id")] public int Id { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("IsOnline")] public bool IsOnline { get; set; }
}

/// <summary>
/// Список контактов.
/// </summary>
public class ContactListPayload
{
    [JsonPropertyName("Contacts")] public List<UserInfo> Contacts { get; set; } = new();
}

/// <summary>
/// Запрос на добавление контакта по уникальному Username.
/// </summary>
public class AddContactPayload
{
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
}

/// <summary>
/// Ответ на добавление контакта.
/// </summary>
public class AddContactResponsePayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
    [JsonPropertyName("ContactId")] public int ContactId { get; set; }
    [JsonPropertyName("Username")] public string Username { get; set; } = "";
    [JsonPropertyName("DisplayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("PublicKey")] public string PublicKey { get; set; } = "";
    [JsonPropertyName("IsOnline")] public bool IsOnline { get; set; }
}

/// <summary>
/// Запрос на выход из личного чата (удаление контакта, опционально — с удалением истории переписки).
/// </summary>
public class RemoveContactPayload
{
    [JsonPropertyName("ContactId")] public int ContactId { get; set; }
    [JsonPropertyName("DeleteHistory")] public bool DeleteHistory { get; set; }
}

/// <summary>
/// Уведомление об изменении онлайн-статуса пользователя.
/// </summary>
public class OnlineStatusPayload
{
    [JsonPropertyName("UserId")] public int UserId { get; set; }
}
