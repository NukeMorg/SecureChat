namespace SecureChat.Export;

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
