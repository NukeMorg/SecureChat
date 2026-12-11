using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using PrintDialog = System.Windows.Controls.PrintDialog;
using Size = System.Windows.Size;
using System.Windows.Documents;
using System.Printing;
using System.Windows.Xps;
using Serilog;

namespace SecureChat.Client.Printing;

/// <summary>Чем закончился предпросмотр печати: закрыт, выполнена печать или возврат в настройки.</summary>
public enum PrintPreviewResult
{
    Closed,
    Printed,
    BackToOptions
}

/// <summary>
/// Предпросмотр печати: FlowDocument в просмотрщике + кнопки «Назад» (возврат к настройкам) и «Печать».
/// </summary>
public class PrintPreviewWindow : Window
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PrintPreviewWindow>();

    private readonly FlowDocument _doc;
    private readonly string _title;
    private readonly string _userName;
    private readonly int _rowsCount;
    private readonly bool _includeFiles;
    private readonly bool _useWatermark;

    /// <summary>Результат закрытия: Closed по умолчанию, Printed после печати, BackToOptions по кнопке «Назад».</summary>
    public PrintPreviewResult Result { get; private set; } = PrintPreviewResult.Closed;

    public PrintPreviewWindow(FlowDocument doc, string title,
        string userName = "", int rowsCount = 0, bool includeFiles = false, bool useWatermark = false)
    {
        _doc = doc;
        _title = title;
        _userName = userName;
        _rowsCount = rowsCount;
        _includeFiles = includeFiles;
        _useWatermark = useWatermark;
        Title = $"Предпросмотр печати — {title}";
        Width = 820;
        Height = 620;

        var backButton = new Button
        {
            Content = "← Назад",
            Width = 90,
            Height = 26,
            Margin = new Thickness(8, 8, 0, 8),
            ToolTip = "Вернуться к настройкам печати"
        };
        backButton.Click += (_, _) =>
        {
            Result = PrintPreviewResult.BackToOptions;
            Close();
        };

        var printButton = new Button
        {
            Content = "Печать...",
            Width = 100,
            Height = 26,
            Margin = new Thickness(8)
        };
        printButton.Click += PrintButton_Click;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(backButton);
        buttons.Children.Add(printButton);

        var viewer = new FlowDocumentScrollViewer { Document = doc };
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(viewer);
        Content = panel;
    }

    private void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;

        _doc.PageWidth = dlg.PrintableAreaWidth;
        _doc.PageHeight = dlg.PrintableAreaHeight;
        var paginator = new PageNumberPaginator(((IDocumentPaginatorSource)_doc).DocumentPaginator)
        {
            PageSize = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight)
        };

        // Отправка на печать через XpsDocumentWriter (WPF)
        PrintQueue? queue = dlg.PrintQueue;
        var writer = PrintQueue.CreateXpsDocumentWriter(queue);

        if (dlg.PrintTicket != null)
            writer.Write(paginator, dlg.PrintTicket);
        else
            writer.Write(paginator);

        string printerName = queue?.Name ?? "Unknown";
        Log.Information("Chat printed from preview {Chat} printer={Printer} pages={Pages} rows={Rows}",
            _title, printerName, paginator.PageCount, _rowsCount);
        Log.ForContext("Audit", true).Information(
            "AUDIT {Action} user={User} chat={Chat} printer={Printer} pages={Pages} rows={Rows} includeFiles={IncludeFiles} watermark={Watermark} success=true",
            "PrintChatFromPreview", _userName, _title, printerName, paginator.PageCount, _rowsCount,
            _includeFiles, _useWatermark);

        Result = PrintPreviewResult.Printed;
        Close();
    }
}
