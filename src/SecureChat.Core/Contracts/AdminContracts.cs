using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SecureChat.Core;

/// <summary>
/// Запись журнала аудита. Action/Result — English-константы.
/// </summary>
public class AuditLogEntry
{
    [JsonPropertyName("Id")] public long Id { get; set; }
    [JsonPropertyName("Timestamp")] public string Timestamp { get; set; } = "";
    [JsonPropertyName("ActorId")] public int? ActorId { get; set; }
    [JsonPropertyName("Action")] public string Action { get; set; } = "";
    [JsonPropertyName("TargetId")] public int? TargetId { get; set; }
    [JsonPropertyName("Result")] public string Result { get; set; } = "";
    [JsonPropertyName("IpAddress")] public string IpAddress { get; set; } = "";
}

/// <summary>
/// Запрос блокировки пользователя (только Admin).
/// </summary>
public class BanUserPayload
{
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
    [JsonPropertyName("Reason")] public string Reason { get; set; } = "";
}

/// <summary>
/// Запрос разблокировки пользователя (только Admin).
/// </summary>
public class UnbanUserPayload
{
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
}

/// <summary>
/// Запрос смены роли (только Admin): "Admin" | "Employee".
/// </summary>
public class ChangeRolePayload
{
    [JsonPropertyName("TargetId")] public int TargetId { get; set; }
    [JsonPropertyName("Role")] public string Role { get; set; } = "Employee";
}

/// <summary>
/// Уведомление о блокировке аккаунта (сервер → заблокированный клиент).
/// </summary>
public class BannedPayload
{
    [JsonPropertyName("Reason")] public string Reason { get; set; } = "";
}

/// <summary>
/// Запрос журнала аудита (только Admin): постранично, свежие сверху.
/// </summary>
public class GetAuditLogPayload
{
    [JsonPropertyName("Limit")] public int Limit { get; set; } = 200;
    [JsonPropertyName("Offset")] public int Offset { get; set; } = 0;
}

/// <summary>
/// Ответ с журналом аудита.
/// </summary>
public class AuditLogResponsePayload
{
    [JsonPropertyName("TotalCount")] public long TotalCount { get; set; }
    [JsonPropertyName("Entries")] public List<AuditLogEntry> Entries { get; set; } = new();
}
