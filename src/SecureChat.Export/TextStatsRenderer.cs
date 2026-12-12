using System.Globalization;
using System.Text;

namespace SecureChat.Export;

/// <summary>
/// Экспорт чата в текстовом виде: красивый отчёт в консоль и сохранение в .txt.
/// Агрегаты идентичны Excel/Word-рендерам (один ChatAggregator); formula injection
/// обезвреживается тем же CellText.Sanitize (префикс ').
/// </summary>
public class TextStatsRenderer : IStatsRenderer
{
    private const int MaxBarLength = 20;

    public void Render(ChatStats stats, string filePath) =>
        File.WriteAllText(filePath, BuildReport(stats), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    /// <summary>Построение отчёта (вывод в консоль, сохранение в файл и тесты).</summary>
    public static string BuildReport(ChatStats stats)
    {
        var culture = CultureInfo.CurrentCulture;
        var sb = new StringBuilder();

        string rule = new('═', 56);
        sb.AppendLine(rule);
        sb.AppendLine("  SecureChat Enterprise — отчёт по чату");
        sb.AppendLine(rule);

        if (stats.PeriodFromUtc != default)
        {
            sb.AppendLine($"{"Период:",-17}{stats.PeriodFromUtc.ToLocalTime().ToString("g", culture)} — {stats.PeriodToUtc.ToLocalTime().ToString("g", culture)}");
        }
        sb.AppendLine($"{"Всего сообщений:",-17}{stats.TotalMessages.ToString("N0", culture)}");
        sb.AppendLine($"{"Участников:",-17}{stats.ActiveUsers.ToString("N0", culture)}");
        if (!string.IsNullOrEmpty(stats.TopUser))
            sb.AppendLine($"{"Самый активный:",-17}{CellText.Sanitize(stats.TopUser)}");

        sb.AppendLine();
        sb.AppendLine("Сообщения по часам:");
        if (stats.ByHour.Count == 0)
        {
            sb.AppendLine("  (нет данных)");
        }
        else
        {
            int max = stats.ByHour.Max(kv => kv.Value);
            foreach (var (hour, count) in stats.ByHour)
            {
                int bar = Math.Max(count * MaxBarLength / max, 1);
                sb.AppendLine($"  {hour}  {new string('█', bar)} {count.ToString("N0", culture)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Сообщения:");
        if (stats.Rows.Count == 0)
        {
            sb.AppendLine("  (нет сообщений)");
        }
        else
        {
            foreach (var r in stats.Rows)
            {
                sb.AppendLine($"[{r.TimestampUtc.ToLocalTime().ToString("g", culture)}] {CellText.Sanitize(r.Sender)}: {CellText.Sanitize(r.Text)}");
            }
        }

        return sb.ToString();
    }
}
