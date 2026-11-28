namespace SecureChat.Core;

/// <summary>
/// Защита от formula injection в Excel: текст, начинающийся
/// с =, +, -, @, \t, \r, выписывается с префиксом ' — Excel трактует его как строку.
/// </summary>
public static class CellText
{
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            ? "'" + text
            : text;
    }
}

/// <summary>Санитизация имени файла: без пути, управляющих символов и зарезервированных знаков.</summary>
public static class PathSanitizer
{
    /// <summary>
    /// Безопасное имя файла из недоверенного источника (имя вложения от отправителя).
    /// Сначала Path.GetFileName — отсекает путь (включая "..\\", "C:\\", абсолютные пути,
    /// которые Path.Combine развернул бы в путь вне целевой папки), затем общая санитизация.
    /// Имена из одних точек (".", "..") и пустой результат — fallback.
    /// </summary>
    public static string GetSafeFileName(string? name, string fallback = "received_file")
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        string safe = SanitizeFileName(Path.GetFileName(name.Trim()), fallback);
        return safe.Trim('.').Length == 0 ? fallback : safe;
    }

    public static string SanitizeFileName(string? name, string fallback = "export")
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length > 100) cleaned = cleaned[..100];
        return cleaned.Length == 0 ? fallback : cleaned;
    }
}
