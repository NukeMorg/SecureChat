using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SecureChat.Core;

/// <summary>
/// Исходящее сообщение (текст или файл).
/// </summary>
public class SendMessagePayload
{
    [JsonPropertyName("ReceiverId")] public int ReceiverId { get; set; }
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("EncryptedKey")] public string? EncryptedKey { get; set; }         // ключ для получателя
    [JsonPropertyName("EncryptedKeySelf")] public string? EncryptedKeySelf { get; set; } // ключ для себя
    [JsonPropertyName("EncryptedData")] public EncryptedData? EncryptedData { get; set; }
    [JsonPropertyName("ContentType")] public string ContentType { get; set; } = "Text";  // "Text" | "File"
    [JsonPropertyName("FileName")] public string? FileName { get; set; }
    [JsonPropertyName("FileSize")] public long FileSize { get; set; }
    [JsonPropertyName("FileTransferId")] public string? FileTransferId { get; set; }
    [JsonPropertyName("ReplyToMessageId")] public string? ReplyToMessageId { get; set; }
}

/// <summary>
/// Входящее сообщение от другого пользователя.
/// </summary>
public class IncomingMessagePayload
{
    [JsonPropertyName("SenderId")] public int SenderId { get; set; }
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("EncryptedKey")] public string? EncryptedKey { get; set; }
    [JsonPropertyName("EncryptedData")] public EncryptedData? EncryptedData { get; set; }
    [JsonPropertyName("ContentType")] public string ContentType { get; set; } = "Text";
    [JsonPropertyName("FileName")] public string? FileName { get; set; }
    [JsonPropertyName("FileSize")] public long FileSize { get; set; }
    [JsonPropertyName("FileTransferId")] public string? FileTransferId { get; set; }
    [JsonPropertyName("ReplyToMessageId")] public string? ReplyToMessageId { get; set; }
}

/// <summary>
/// Подтверждение доставки/прочтения сообщения.
/// </summary>
public class AckPayload
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
}

/// <summary>
/// Уведомление о смене статуса доставки.
/// </summary>
public class DeliveryStatusPayload
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
}

/// <summary>
/// Запрос истории переписки с контактом: курсорная пагинация (до 50 сообщений старее BeforeTimestamp).
/// </summary>
public class GetHistoryRequestPayload
{
    [JsonPropertyName("ContactId")] public int ContactId { get; set; }
    [JsonPropertyName("BeforeTimestamp")] public string? BeforeTimestamp { get; set; }
    [JsonPropertyName("Limit")] public int Limit { get; set; } = 50;
}

/// <summary>
/// Одно сообщение из истории (расшифровывается на клиенте).
/// </summary>
public class HistoryMessage
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("SenderId")] public int SenderId { get; set; }
    [JsonPropertyName("ReceiverId")] public int ReceiverId { get; set; }
    [JsonPropertyName("EncryptedKey")] public string? EncryptedKey { get; set; }
    [JsonPropertyName("EncryptedKeySelf")] public string? EncryptedKeySelf { get; set; }
    [JsonPropertyName("Nonce")] public string? Nonce { get; set; }
    [JsonPropertyName("Ciphertext")] public string? Ciphertext { get; set; }
    [JsonPropertyName("Tag")] public string? Tag { get; set; }
    [JsonPropertyName("ContentType")] public string ContentType { get; set; } = "Text";
    [JsonPropertyName("FileName")] public string? FileName { get; set; }
    [JsonPropertyName("FileSize")] public long FileSize { get; set; }
    [JsonPropertyName("FileTransferId")] public string? FileTransferId { get; set; }
    [JsonPropertyName("Timestamp")] public string Timestamp { get; set; } = "";
    [JsonPropertyName("Status")] public string Status { get; set; } = "";
    [JsonPropertyName("ReplyToMessageId")] public string? ReplyToMessageId { get; set; }
    [JsonPropertyName("IsEdited")] public bool IsEdited { get; set; }
    [JsonPropertyName("IsDeleted")] public bool IsDeleted { get; set; }
}

/// <summary>
/// Ответ с историей сообщений (отсортирована по возрастанию времени).
/// </summary>
public class HistoryResponsePayload
{
    [JsonPropertyName("ContactId")] public int ContactId { get; set; }
    [JsonPropertyName("Messages")] public List<HistoryMessage> Messages { get; set; } = new();
    [JsonPropertyName("HasMore")] public bool HasMore { get; set; }
}

/// <summary>
/// Запрос на очистку истории личного чата без удаления контакта.
/// </summary>
public class ClearDirectHistoryPayload
{
    [JsonPropertyName("ContactId")] public int ContactId { get; set; }
}

/// <summary>
/// Редактирование сообщения (только автор, окно 15 минут): новый шифртекст AES-GCM.
/// Поддерживается только для Direct-чатов (в каналах ratchet не позволяет перешифровать старую итерацию).
/// </summary>
public class EditMessagePayload
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("Nonce")] public string Nonce { get; set; } = "";
    [JsonPropertyName("Ciphertext")] public string Ciphertext { get; set; } = "";
    [JsonPropertyName("Tag")] public string Tag { get; set; } = "";
}

/// <summary>
/// Удаление сообщения: автор — своё, Admin — любое (с аудитом). Soft-delete.
/// </summary>
public class DeleteMessagePayload
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
}

/// <summary>Событие: сообщение отредактировано (новый шифртекст для расшифровки).</summary>
public class MessageEditedPayload
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
    [JsonPropertyName("Nonce")] public string Nonce { get; set; } = "";
    [JsonPropertyName("Ciphertext")] public string Ciphertext { get; set; } = "";
    [JsonPropertyName("Tag")] public string Tag { get; set; } = "";
}

/// <summary>Событие: сообщение удалено (soft-delete).</summary>
public class MessageDeletedPayload
{
    [JsonPropertyName("MessageId")] public string MessageId { get; set; } = "";
}
