namespace SecureChat.Export;

/// <summary>Строка экспорта: расшифрованное сообщение чата (только клиент).</summary>
public class ChatExportRow
{
    public string Id { get; init; } = "";
    public string Sender { get; init; } = "";
    public string Text { get; init; } = "";
    public DateTime TimestampUtc { get; init; }
}
