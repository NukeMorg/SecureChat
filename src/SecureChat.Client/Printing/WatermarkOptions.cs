using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace SecureChat.Client.Printing;

/// <summary>
/// Настройки водяного знака при печати и экспорте в XPS: текст (с подстановками
/// {user}, {date}, {chat}), размер шрифта, прозрачность, угол и цвет.
/// </summary>
public sealed class WatermarkOptions
{
    public const string DefaultTemplate = "Конфиденциально · {user} · {date}";

    public bool Enabled { get; set; } = true;
    public string Text { get; set; } = DefaultTemplate;
    public double FontSize { get; set; } = 42;
    public double OpacityPercent { get; set; } = 12; // ~30/255 альфа
    public double Angle { get; set; } = -30;
    public string ColorHex { get; set; } = "#1E88E5";

    public string ResolveText(string userName, string chatTitle, DateTime now)
    {
        string raw = string.IsNullOrWhiteSpace(Text) ? DefaultTemplate : Text.Trim();
        return raw
            .Replace("{user}", userName, StringComparison.OrdinalIgnoreCase)
            .Replace("{chat}", chatTitle, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", now.ToString("g", CultureInfo.CurrentCulture), StringComparison.OrdinalIgnoreCase);
    }

    public Color ResolveColor()
    {
        byte alpha = (byte)Math.Clamp(Math.Round(OpacityPercent / 100.0 * 255.0), 8, 200);
        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(ColorHex) is Color parsed)
                return Color.FromArgb(alpha, parsed.R, parsed.G, parsed.B);
        }
        catch
        {
            // fallback на фирменный синий при некорректном hex
        }
        return Color.FromArgb(alpha, 0x1E, 0x88, 0xE5);
    }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SecureChat",
        "watermark.json");

    public static WatermarkOptions LoadSaved()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new WatermarkOptions();
            var loaded = JsonSerializer.Deserialize<WatermarkOptions>(File.ReadAllText(SettingsPath));
            return loaded ?? new WatermarkOptions();
        }
        catch
        {
            return new WatermarkOptions();
        }
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this));
        }
        catch
        {
            // не блокируем печать при ошибке сохранения пользовательских настроек
        }
    }
}
