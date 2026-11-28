using System.Text.RegularExpressions;

namespace SecureChat.Core;

/// <summary>
/// Серверная валидация входных данных.
/// Клиентская валидация — только UX; сервер проверяет всё сам.
/// Регулярные выражения — с RegexOptions.NonBacktracking (защита от ReDoS).
/// </summary>
public static partial class Validators
{
    /// <summary>Электронная почта: любая доменная зона, строгая проверка формата.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$", RegexOptions.NonBacktracking)]
    private static partial Regex EmailRegex();

    // Лимиты длин — из ProtocolLimits (единый источник, DRY):
    // дубликаты здесь приводили к расхождению серверной и клиентской проверки.
    private const int MinUserNameLength = 1;
    private const int MinPasswordLength = 8;

    public static bool IsValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email)
        && email.Length <= ProtocolLimits.MaxEmailLength
        && EmailRegex().IsMatch(email);

    /// <summary>Пароль: минимум 8 символов, хотя бы 1 буква и 1 цифра.</summary>
    public static bool IsValidPassword(string? password) =>
        !string.IsNullOrEmpty(password)
        && password.Length >= MinPasswordLength
        && password.Any(char.IsLetter)
        && password.Any(char.IsDigit);

    /// <summary>Имя пользователя: 1–100 символов, без запрещённых управляющих символов.</summary>
    public static bool IsValidUserName(string? userName) =>
        !string.IsNullOrWhiteSpace(userName)
        && userName.Length is >= MinUserNameLength and <= ProtocolLimits.MaxUserNameLength
        && !HasControlCharacters(userName);

    /// <summary>
    /// Управляющие символы запрещены, кроме \n и \t.
    /// </summary>
    public static bool HasControlCharacters(string text)
    {
        foreach (char c in text)
        {
            if (char.IsControl(c) && c != '\n' && c != '\t') return true;
        }
        return false;
    }

    /// <summary>Текст сообщения: 1–4000 символов, без запрещённых управляющих символов.</summary>
    public static bool IsValidMessageText(string? text) =>
        !string.IsNullOrEmpty(text)
        && text.Length <= ProtocolLimits.MaxMessageTextLength
        && !HasControlCharacters(text);

    /// <summary>
    /// Проверка, что строка — валидный публичный RSA-ключ в PEM (перед публикацией на сервер,
    /// например при UpdatePublicKey с нового устройства).
    /// Только SPKI («BEGIN PUBLIC KEY»): RSA.ImportFromPem принял бы и незащищённый
    /// приватный PKCS#8/PKCS#1, из-за чего в слот публичного ключа мог попасть приватный.
    /// </summary>
    public static bool IsValidRsaPublicKey(string? publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem) || publicKeyPem.Length > 10_000) return false;
        if (!publicKeyPem.Contains("BEGIN PUBLIC KEY")) return false;
        try
        {
            // Декодируем тело PEM вручную и парсим строго как SubjectPublicKeyInfo:
            // приватные структуры DER будут отвергнуты парсером независимо от заголовка.
            string base64 = string.Concat(publicKeyPem.Split('\n')
                .Where(l => !string.IsNullOrWhiteSpace(l.Trim()) && !l.TrimStart().StartsWith("-----")));
            using var rsa = System.Security.Cryptography.RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(base64), out _);
            return rsa.KeySize is >= 2048 and <= 8192;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException
            or FormatException or ArgumentException)
        {
            return false;
        }
    }
}
