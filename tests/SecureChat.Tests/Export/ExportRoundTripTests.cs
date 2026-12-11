using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using SecureChat.Export;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты агрегации, защиты от formula injection и round-trip экспорта в Excel, Word и текст.
/// </summary>
public class ExportRoundTripTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "securechat-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static ChatStats SampleStats() =>
        ChatAggregator.Aggregate(new[]
        {
            new ChatExportRow { Id = "m1", Sender = "Аня", Text = "привет =)", TimestampUtc = new DateTime(2026, 1, 1, 9, 15, 0, DateTimeKind.Utc) },
            new ChatExportRow { Id = "m2", Sender = "Борис", Text = "=1+1+1", TimestampUtc = new DateTime(2026, 1, 1, 9, 30, 0, DateTimeKind.Utc) },
            new ChatExportRow { Id = "m3", Sender = "Аня", Text = "обычный текст", TimestampUtc = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc) }
        });

    [Fact]
    public void ChatAggregator_ComputesStats_HandlesEmpty_AndCapsAtMaxRows()
    {
        var stats = SampleStats();
        Assert.Equal(3, stats.TotalMessages);
        Assert.Equal(2, stats.ActiveUsers);
        Assert.Equal("Аня", stats.TopUser);
        Assert.Equal(2, stats.ByHour.First(h => h.Key == "09:00").Value);

        var empty = ChatAggregator.Aggregate(Array.Empty<ChatExportRow>());
        Assert.Equal(0, empty.TotalMessages);
        Assert.Empty(empty.ByHour);

        var many = Enumerable.Range(0, ChatAggregator.MaxRows + 100)
            .Select(i => new ChatExportRow { Id = $"m{i}", Sender = "u", Text = "t", TimestampUtc = DateTime.UtcNow });
        Assert.Equal(ChatAggregator.MaxRows, ChatAggregator.Aggregate(many).TotalMessages);
    }

    [Theory]
    [InlineData("=cmd()", "'=cmd()")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("\ttab", "'\ttab")]
    [InlineData("обычный текст", "обычный текст")]
    public void CellText_SanitizesDangerousPrefixes(string input, string expected) =>
        Assert.Equal(expected, CellText.Sanitize(input));

    [Fact]
    public void Excel_RoundTrip_AggregatesMatchAndInjectionNeutralized()
    {
        string path = Path.Combine(_dir, "test.xlsx");
        Directory.CreateDirectory(_dir);
        var stats = SampleStats();

        new ExcelStatsRenderer().Render(stats, path);
        Assert.True(File.Exists(path));

        using var workbook = new XLWorkbook(path);
        var ws = workbook.Worksheet("Экспорт");
        Assert.Equal(stats.TotalMessages.ToString("N0"), ws.Cell(3, 2).GetString());
        Assert.Equal(stats.TopUser, ws.Cell(5, 2).GetString());

        var dangerous = ws.Cell(15, 3);
        Assert.Equal("=1+1+1", dangerous.GetString());
        Assert.Equal(XLDataType.Text, dangerous.DataType);
        Assert.True(string.IsNullOrEmpty(dangerous.FormulaA1));
    }

    [Fact]
    public void Word_RoundTrip_DocumentOpensAndContainsAggregates()
    {
        string path = Path.Combine(_dir, "test.docx");
        Directory.CreateDirectory(_dir);
        var stats = SampleStats();

        new WordStatsRenderer().Render(stats, path);
        Assert.True(File.Exists(path));

        using var doc = WordprocessingDocument.Open(path, false);
        string allText = string.Concat(doc.MainDocumentPart!.Document.Body!
            .Descendants<DocumentFormat.OpenXml.Wordprocessing.Text>().Select(t => t.Text));

        Assert.Contains($"Всего сообщений: {stats.TotalMessages.ToString("N0")}", allText);
        Assert.Contains("Самый активный: Аня", allText);
        Assert.Contains("'=1+1+1", allText);
    }

    [Fact]
    public void Text_RoundTrip_FileAndEmptyReportRenderCorrectly()
    {
        string path = Path.Combine(_dir, "test.txt");
        Directory.CreateDirectory(_dir);
        var stats = SampleStats();

        new TextStatsRenderer().Render(stats, path);
        string text = File.ReadAllText(path);

        Assert.Contains($"Всего сообщений: {stats.TotalMessages.ToString("N0")}", text);
        Assert.Contains("'=1+1+1", text);

        string empty = TextStatsRenderer.BuildReport(new ChatStats());
        Assert.Contains("(нет данных)", empty);
        Assert.Contains("(нет сообщений)", empty);
    }
}
