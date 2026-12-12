using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SecureChat.Core;
using SecureChat.Export;

namespace SecureChat.Client.Printing;

/// <summary>
/// Опции печати: вложения, кастомный водяной знак (текст, цвет, размер, прозрачность, угол).
/// </summary>
public partial class PrintOptionsWindow : Window
{
    public bool IncludeFiles => IncludeFilesCheck.IsChecked == true;
    public bool UseWatermark => WatermarkCheck.IsChecked == true;
    public bool IsWatermarkPanelExpanded => WatermarkSettingsPanel.Visibility == Visibility.Visible;
    public bool StartPreview { get; private set; }
    public bool SaveXps { get; private set; }

    public PrintOptionsWindow()
        : this(includeFiles: false, watermark: null, expandWatermarkPanel: false)
    {
    }

    public PrintOptionsWindow(bool includeFiles, WatermarkOptions? watermark, bool expandWatermarkPanel = false)
    {
        InitializeComponent();
        IncludeFilesCheck.IsChecked = includeFiles;
        ApplyOptions(watermark ?? WatermarkOptions.LoadSaved());
        WatermarkSettingsPanel.Visibility = expandWatermarkPanel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyOptions(WatermarkOptions opts)
    {
        WatermarkCheck.IsChecked = opts.Enabled;
        WatermarkTextBox.Text = string.IsNullOrWhiteSpace(opts.Text)
            ? WatermarkOptions.DefaultTemplate
            : opts.Text;
        FontSizeSlider.Value = Math.Clamp(opts.FontSize, 18, 72);
        OpacitySlider.Value = Math.Clamp(opts.OpacityPercent, 5, 60);
        AngleSlider.Value = Math.Clamp(opts.Angle, -60, 60);

        var match = WatermarkColorCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, opts.ColorHex, StringComparison.OrdinalIgnoreCase));
        WatermarkColorCombo.SelectedItem = match ?? WatermarkColorCombo.Items[0];

        UpdateLabels();
        UpdateWatermarkPanelState();
    }

    public WatermarkOptions BuildWatermarkOptions()
    {
        var opts = new WatermarkOptions
        {
            Enabled = UseWatermark,
            Text = string.IsNullOrWhiteSpace(WatermarkTextBox.Text)
                ? WatermarkOptions.DefaultTemplate
                : WatermarkTextBox.Text.Trim(),
            FontSize = FontSizeSlider.Value,
            OpacityPercent = OpacitySlider.Value,
            Angle = AngleSlider.Value,
            ColorHex = (WatermarkColorCombo.SelectedValue as string) ?? "#1E88E5"
        };
        opts.Save();
        return opts;
    }

    private void WatermarkCheck_Changed(object sender, RoutedEventArgs e) => UpdateWatermarkPanelState();

    /// <summary>Кнопка «...»: показать/скрыть панель параметров вотермарки (компактный режим по умолчанию).</summary>
    private void WatermarkOptions_Click(object sender, RoutedEventArgs e)
    {
        bool show = WatermarkSettingsPanel.Visibility != Visibility.Visible;
        WatermarkSettingsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateWatermarkPanelState()
    {
        if (WatermarkSettingsPanel == null) return;
        bool enabled = WatermarkCheck.IsChecked == true;
        WatermarkSettingsPanel.IsEnabled = enabled;
        WatermarkSettingsPanel.Opacity = enabled ? 1.0 : 0.45;
        WatermarkOptionsButton.IsEnabled = enabled;
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateLabels();

    private void UpdateLabels()
    {
        if (FontSizeLabel != null) FontSizeLabel.Text = $"{(int)FontSizeSlider.Value} px";
        if (OpacityLabel != null) OpacityLabel.Text = $"{(int)OpacitySlider.Value}%";
        if (AngleLabel != null) AngleLabel.Text = $"{(int)AngleSlider.Value}°";
    }

    private void ResetWatermark_Click(object sender, RoutedEventArgs e) => ApplyOptions(new WatermarkOptions());

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        StartPreview = false;
        SaveXps = false;
        DialogResult = true;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        StartPreview = true;
        SaveXps = false;
        DialogResult = true;
    }

    private void SaveXps_Click(object sender, RoutedEventArgs e)
    {
        StartPreview = false;
        SaveXps = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    /// <summary>Сбор строк чата с учётом опции «без вложений».</summary>
    public static List<ChatExportRow> CollectRows(IEnumerable<ChatExportRow> textRows,
        IEnumerable<ChatExportRow>? fileRows, bool includeFiles)
    {
        var rows = new List<ChatExportRow>(textRows);
        if (includeFiles) rows.AddRange(fileRows ?? new List<ChatExportRow>());
        return rows.OrderBy(r => r.TimestampUtc).ToList();
    }
}
