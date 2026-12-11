using System.Text.Json.Serialization;

namespace SecureChat.Core;

/// <summary>
/// Базовый конверт сообщения: тип + произвольный payload (JSON).
/// Используется только в legacy-режиме сырого WebSocket и удаляется после миграции на SignalR.
/// </summary>
public class BaseMessage
{
    [JsonPropertyName("Type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("Payload")]
    public System.Text.Json.JsonElement Payload { get; set; }
}

/// <summary>
/// Зашифрованные данные (AES-GCM: nonce + ciphertext + tag).
/// </summary>
public class EncryptedData
{
    [JsonPropertyName("Nonce")] public string Nonce { get; set; } = "";
    [JsonPropertyName("Ciphertext")] public string Ciphertext { get; set; } = "";
    [JsonPropertyName("Tag")] public string Tag { get; set; } = "";
}

/// <summary>
/// Универсальный ответ со статусом.
/// </summary>
public class SimpleStatusPayload
{
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
}
