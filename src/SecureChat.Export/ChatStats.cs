namespace SecureChat.Export;

/// <summary>Результат агрегации: один расчёт → несколько рендеров (Excel/Word), агрегаты идентичны.</summary>
public class ChatStats
{
    public int TotalMessages { get; init; }
    public int ActiveUsers { get; init; }
    public string TopUser { get; init; } = "";
    public List<KeyValuePair<string, int>> ByHour { get; init; } = new();
    public List<ChatExportRow> Rows { get; init; } = new();
    public DateTime PeriodFromUtc { get; init; }
    public DateTime PeriodToUtc { get; init; }
}
