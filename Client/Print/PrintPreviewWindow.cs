using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using PrintDialog = System.Windows.Controls.PrintDialog;
using Size = System.Windows.Size;
using System.Windows.Documents;
using System.Printing;
using System.Windows.Xps;
using Serilog;

namespace SecureChat.Client.Print;

/// <summary>
/// Предпросмотр печати: FlowDocument в просмотрщике + кнопка печати.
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

        var printButton = new Button
        {
            Content = "Печать...",
            Width = 100,
            Height = 26,
            Margin = new Thickness(8)
        };
        printButton.Click += PrintButton_Click;

        var viewer = new FlowDocumentScrollViewer { Document = doc };
        var panel = new DockPanel();
        DockPanel.SetDock(printButton, Dock.Bottom);
        panel.Children.Add(printButton);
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
    }
}

