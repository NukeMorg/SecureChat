namespace SecureChat.Export;

/// <summary>Рендерер статистики в документ (Excel/Word).</summary>
public interface IStatsRenderer
{
    void Render(ChatStats stats, string filePath);
}
