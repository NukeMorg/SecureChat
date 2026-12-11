using System.Globalization;
using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты нормализации текста, форматирования размеров файлов и санитизации имён файлов.</summary>
public class TextAndPathTests
{
    [Fact]
    public void NormalizeToNfc_ComposesCombiningChars_AndIsIdempotent()
    {
        Assert.Equal("café", TextNormalizer.NormalizeToNfc("cafe\u0301"));
        Assert.Equal("й", TextNormalizer.NormalizeToNfc("\u0438\u0306"));

        string mixed = "cafe\u0301 и\u0306 тест";
        string once = TextNormalizer.NormalizeToNfc(mixed);
        Assert.Equal(once, TextNormalizer.NormalizeToNfc(once));
        Assert.Equal("Простой текст", TextNormalizer.NormalizeToNfc("Простой текст"));
    }

    [Fact]
    public void FileSizeFormatter_FormatsByCultureAndUnits()
    {
        var ru = new CultureInfo("ru-RU");
        var en = new CultureInfo("en-US");

        Assert.Equal("1\u00A0023 Б", FileSizeFormatter.Format(1023, "Б", "КБ", "МБ", ru));
        Assert.Equal("1,023 B", FileSizeFormatter.Format(1023, "B", "KB", "MB", en));
        Assert.Equal("2,0 КБ", FileSizeFormatter.Format(2048, "Б", "КБ", "МБ", ru));
        Assert.Equal("1.5 KB", FileSizeFormatter.Format(1536, "B", "KB", "MB", en));
        Assert.Equal("1.50 MB", FileSizeFormatter.Format((long)(1.5 * 1024 * 1024), "B", "KB", "MB", en));
    }

    [Theory]
    [InlineData(@"..\..\evil.exe", "evil.exe")]
    [InlineData(@"C:\Users\victim\Desktop\report.docx", "report.docx")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData("nul.txt", "received_file")]
    [InlineData("..", "received_file")]
    [InlineData("report.pdf", "report.pdf")]
    public void GetSafeFileName_SanitizesPathsAndReservedNames(string input, string expected) =>
        Assert.Equal(expected, PathSanitizer.GetSafeFileName(input));

    [Fact]
    public void PathSanitizer_StripsInvalidCharsAndFallsBack()
    {
        Assert.Equal("filename.xlsx", PathSanitizer.SanitizeFileName("file:name?.xlsx"));
        Assert.Equal("export", PathSanitizer.SanitizeFileName("???"));

        string safe = PathSanitizer.GetSafeFileName("report:<2026>?.pdf");
        Assert.DoesNotContain(':', safe);
        Assert.EndsWith(".pdf", safe);
    }
}
