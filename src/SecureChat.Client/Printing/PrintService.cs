using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Xps;
using Serilog;
using SecureChat.Client.Services;
using SecureChat.Core;
using SecureChat.Export;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace SecureChat.Client.Printing;

/// <summary>
/// Печать чата (только клиент): весь поток «настройки → предпросмотр (с «Назад») → печать/XPS»
/// в <see cref="RunChatPrintFlow"/>; сам документ — FlowDocument + PrintDialog.
/// Шапка (чат, дата, участник), тело (сообщения), номера страниц через обёртку пагинатора.
/// </summary>
public class PrintService
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PrintService>();

    private readonly string _userName;

    public PrintService(string userName)
    {
        _userName = userName;
    }

    // ---------- Поток печати: цикл «настройки → предпросмотр» ----------

    /// <summary>
    /// Полный поток печати чата. Настройки и предпросмотр показываются в цикле:
    /// кнопка «Назад» в предпросмотре открывает новый экземпляр PrintOptionsWindow
    /// с сохранением всех ранее выбранных параметров и вотермарки.
    /// </summary>
    public void RunChatPrintFlow(Window owner, string chatTitle,
        IReadOnlyList<ChatExportRow> textRows, IReadOnlyList<ChatExportRow>? fileRows)
    {
        bool includeFiles = false;
        WatermarkOptions? watermark = null;
        bool expandWatermarkPanel = false;
        bool consoleReportShown = false;

        while (true)
        {
            // Закрытое после ShowDialog() окно WPF нельзя показать повторно — каждый шаг цикла создаёт новое окно с прошлым состоянием.
            var options = new PrintOptionsWindow(includeFiles, watermark, expandWatermarkPanel)
            {
                Owner = owner
            };
            if (options.ShowDialog() != true) return;

            includeFiles = options.IncludeFiles;
            watermark = options.BuildWatermarkOptions();
            expandWatermarkPanel = options.IsWatermarkPanelExpanded;

            var rows = PrintOptionsWindow.CollectRows(textRows, fileRows, includeFiles);
            if (rows.Count == 0)
            {
                MessageBox.Show("В чате нет сообщений для печати.", "Печать",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Автоматический вывод отчёта и статистики в консоль — один раз за сессию печати
            if (!consoleReportShown)
            {
                consoleReportShown = true;
                try
                {
                    var stats = ChatAggregator.Aggregate(rows);
                    ConsoleOutput.Show(TextStatsRenderer.BuildReport(stats));
                    Log.Information("Chat printed report to console rows={Count}", rows.Count);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Auto console output on print failed");
                }
            }

            var doc = BuildDocument(chatTitle, rows, watermark);

            if (options.SaveXps)
            {
                SaveXps(chatTitle, rows, doc, includeFiles, options.UseWatermark);
                return;
            }
            if (!options.StartPreview)
            {
                Print(chatTitle, rows, doc, includeFiles, options.UseWatermark);
                return;
            }

            Log.Information("Chat print preview opened {Chat} rows={Rows}", chatTitle, rows.Count);
            Log.ForContext("Audit", true).Information(
                "AUDIT {Action} user={User} chat={Chat} rows={Rows} includeFiles={IncludeFiles} watermark={Watermark} success=true",
                "PrintPreview", _userName, chatTitle, rows.Count, includeFiles, options.UseWatermark);

            var preview = new PrintPreviewWindow(doc, chatTitle, _userName, rows.Count,
                includeFiles, options.UseWatermark)
            { Owner = owner };
            preview.ShowDialog();

            if (preview.Result != PrintPreviewResult.BackToOptions) return;
        }
    }

    private void SaveXps(string chatTitle, IReadOnlyList<ChatExportRow> rows, FlowDocument doc,
        bool includeFiles, bool useWatermark)
    {
        var xpsDlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Сохранить как XPS (PDF-альтернатива)",
            Filter = "Документ XPS (*.xps)|*.xps",
            FileName = PathSanitizer.SanitizeFileName($"chat-{DateTime.Now:yyyyMMdd-HHmm}", "chat") + ".xps"
        };
        if (xpsDlg.ShowDialog() != true) return;

        doc.PageWidth = 793.7;  // A4 96dpi
        doc.PageHeight = 1122.5;
        var xpsPaginator = new PageNumberPaginator(((IDocumentPaginatorSource)doc).DocumentPaginator)
        {
            PageSize = new Size(doc.PageWidth, doc.PageHeight)
        };
        using var xps = new System.Windows.Xps.Packaging.XpsDocument(
            xpsDlg.FileName, FileAccess.ReadWrite);
        var xpsWriter = System.Windows.Xps.Packaging.XpsDocument.CreateXpsDocumentWriter(xps);
        xpsWriter.Write(xpsPaginator);

        Log.Information("Chat saved to XPS {File} rows={Rows}", xpsDlg.FileName, rows.Count);
        Log.ForContext("Audit", true).Information(
            "AUDIT {Action} user={User} chat={Chat} pages={Pages} rows={Rows} includeFiles={IncludeFiles} watermark={Watermark} file={File} success=true",
            "PrintXps", _userName, chatTitle, xpsPaginator.PageCount, rows.Count,
            includeFiles, useWatermark, Path.GetFileName(xpsDlg.FileName));

        MessageBox.Show($"Сохранено: {xpsDlg.FileName}", "Экспорт",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Print(string chatTitle, IReadOnlyList<ChatExportRow> rows, FlowDocument doc,
        bool includeFiles, bool useWatermark)
    {
        var printDialog = new PrintDialog();
        if (printDialog.ShowDialog() != true) return;

        doc.PageWidth = printDialog.PrintableAreaWidth;
        doc.PageHeight = printDialog.PrintableAreaHeight;
        var paginator = new PageNumberPaginator(((IDocumentPaginatorSource)doc).DocumentPaginator)
        {
            PageSize = new Size(printDialog.PrintableAreaWidth, printDialog.PrintableAreaHeight)
        };

        // Отправка на печать через XpsDocumentWriter (WPF): FlowDocument → paginator → XPS-поток принтера.
        // PrintDialog используется только для выбора принтера и параметров.
        PrintQueue? queue = printDialog.PrintQueue;
        var writer = queue != null
            ? PrintQueue.CreateXpsDocumentWriter(queue)
            : PrintQueue.CreateXpsDocumentWriter(queue)!;

        if (printDialog.PrintTicket != null)
            writer.Write(paginator, printDialog.PrintTicket);
        else
            writer.Write(paginator);

        string printerName = queue?.Name ?? "Unknown";
        Log.Information("Chat printed via XpsDocumentWriter {Chat} printer={Printer} pages={Pages} rows={Rows}",
            chatTitle, printerName, paginator.PageCount, rows.Count);
        Log.ForContext("Audit", true).Information(
            "AUDIT {Action} user={User} chat={Chat} printer={Printer} pages={Pages} rows={Rows} includeFiles={IncludeFiles} watermark={Watermark} success=true",
            "PrintChat", _userName, chatTitle, printerName, paginator.PageCount, rows.Count,
            includeFiles, useWatermark);
    }

    // ---------- Построение документа ----------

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
