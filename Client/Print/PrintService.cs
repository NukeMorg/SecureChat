using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using SecureChat.Core;

namespace SecureChat.Client.Print;

/// <summary>
/// Печать чата (только клиент): FlowDocument + PrintDialog.
/// Шапка (чат, дата, участник), тело (сообщения), номера страниц через обёртку пагинатора.
/// </summary>
public class PrintService
{
    private readonly string _userName;

    public PrintService(string userName)
    {
        _userName = userName;
    }

    /// <summary>Построение FlowDocument: шапка + строки + фон-водяной знак (текст по умолчанию).</summary>
    public FlowDocument BuildDocument(string chatTitle, IReadOnlyList<ChatExportRow> rows, string? watermarkText)
    {
        var wm = string.IsNullOrEmpty(watermarkText)
            ? null
            : new WatermarkOptions { Enabled = true, Text = watermarkText };
        return BuildDocument(chatTitle, rows, wm, resolvedText: watermarkText);
    }

    /// <summary>Построение FlowDocument с настраиваемым водяным знаком.</summary>
    public FlowDocument BuildDocument(string chatTitle, IReadOnlyList<ChatExportRow> rows,
        WatermarkOptions? watermark, string? resolvedText = null)
    {
        var culture = CultureInfo.CurrentCulture;

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(60),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12
        };

        if (watermark is { Enabled: true })
        {
            string text = resolvedText ?? watermark.ResolveText(_userName, chatTitle, DateTime.Now);
            if (!string.IsNullOrWhiteSpace(text))
                doc.Background = CreateWatermarkBrush(text, watermark);
        }

        doc.Blocks.Add(new Paragraph(
            new Run($"SecureChat Enterprise — {chatTitle}"))
        { FontSize = 16, FontWeight = FontWeights.Bold });

        doc.Blocks.Add(new Paragraph(
            new Run($"Напечатал: {_userName} · {DateTime.Now.ToString("g", culture)}"))
        { FontSize = 10, Foreground = Brushes.Gray });

        // разделитель под шапкой (нижняя граница абзаца)
        doc.Blocks.Add(new Paragraph { Margin = new Thickness(0, 2, 0, 10), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Brushes.LightGray });

        foreach (var r in rows)
        {
            var p = new Paragraph
            {
                Margin = new Thickness(0, 2, 0, 2),
                Inlines =
                {
                    new Run($"{r.TimestampUtc.ToLocalTime().ToString("g", culture)}  ")
                    { Foreground = Brushes.Gray, FontSize = 10 },
                    new Run(r.Sender) { FontWeight = FontWeights.SemiBold },
                    new Run(":  " + r.Text)
                }
            };
            doc.Blocks.Add(p);
        }

        return doc;
    }

    /// <summary>Настраиваемый водяной знак на фоне каждой страницы.</summary>
    private static Brush CreateWatermarkBrush(string text, WatermarkOptions options)
    {
        double fontSize = Math.Clamp(options.FontSize, 14, 96);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            fontSize,
            new SolidColorBrush(options.ResolveColor()),
            1.25);

        double tileW = Math.Max(360, formatted.Width + 90);
        double tileH = Math.Max(260, formatted.Height + 180);
        double cx = tileW / 2.0;
        double cy = tileH / 2.0;

        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.PushTransform(new RotateTransform(options.Angle, cx, cy));
            ctx.DrawText(formatted, new Point((tileW - formatted.Width) / 2.0, (tileH - formatted.Height) / 2.0));
        }

        return new VisualBrush(visual)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, tileW, tileH),
            ViewportUnits = BrushMappingMode.Absolute,
            Opacity = 1
        };
    }
}
