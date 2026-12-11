namespace SecureChat.Core;

/// <summary>
/// Единый источник лимитов протокола (DRY): сервер валидирует по ним,
/// клиент показывает те же ограничения до отправки. Изменение значения — в одном месте.
/// </summary>
public static class ProtocolLimits
{
    // ---------- Сообщения ----------
    /// <summary>Максимальная длина текста сообщения в символах (клиент и сервер).</summary>
    public const int MaxMessageTextLength = 4000;
    /// <summary>Лимит шифртекста текстового сообщения в base64-символах (4 КБ UTF-8 + GCM-накладные).</summary>
    public const int MaxCipherBase64Text = 16_500;
    /// <summary>Лимит шифртекста файлового сообщения в base64-символах (25 МБ + base64-накладные).</summary>
    public const int MaxCipherBase64File = 35_000_000;
    /// <summary>Максимальный размер вложения в байтах (25 МБ).</summary>
    public const long MaxFileBytes = 25 * 1024 * 1024;

    // ---------- Редактирование ----------
    /// <summary>Окно редактирования Direct-сообщения (сервер — жёсткая проверка, клиент — UX).</summary>
    public const int EditWindowMinutes = 15;

    // ---------- Профиль ----------
    /// <summary>Максимальная длина email (RFC 5321).</summary>
    public const int MaxEmailLength = 254;
    public const int MinUsernameLength = 3;
    public const int MaxUsernameLength = 32;
    public const int MaxDisplayNameLength = 100;
    public const int MaxStatusLength = 100;
    public const int MaxChannelNameLength = 100;
    public const int MaxBanReasonLength = 200;
    /// <summary>Аватар: лимит base64-строки (после декодирования — MaxAvatarBytes).</summary>
    public const int MaxAvatarBase64Length = 2_800_000;
    /// <summary>Аватар: лимит декодированного PNG в байтах.</summary>
    public const long MaxAvatarBytes = 2 * 1024 * 1024;

    // ---------- История ----------
    /// <summary>Размер страницы истории (Direct и каналы).</summary>
    public const int HistoryPageSize = 50;

    // ---------- Аудит ----------
    /// <summary>Записей аудита за запрос по умолчанию / максимум.</summary>
    public const int DefaultAuditLogLimit = 200;
    public const int MaxAuditLogLimit = 500;

    // ---------- Rate limiting ----------
    /// <summary>Неудачные входы: окно и лимит на email ИЛИ IP.</summary>
    public const int LoginWindowMinutes = 15;
    public const int MaxLoginAttempts = 5;
    /// <summary>Письма с кодом: окно и лимит на email.</summary>
    public const int EmailSendWindowMinutes = 15;
    public const int MaxEmailSendsPerWindow = 3;
    /// <summary>Проверка кода подтверждения: окно, лимит попыток и TTL кода.</summary>
    public const int CodeVerifyWindowMinutes = 10;
    public const int MaxVerificationCodeAttempts = 5;
    public const int VerificationCodeTtlMinutes = 10;
    /// <summary>Сообщения (Direct и каналы): окно и лимит на соединение (антиспам).</summary>
    public const int MessageRateWindowSeconds = 10;
    public const int MaxMessagesPerWindow = 30;
    /// <summary>Создание каналов: окно и лимит на пользователя (анти-сквоттинг уникальных имён).</summary>
    public const int ChannelCreateWindowMinutes = 60;
    public const int MaxChannelCreatesPerWindow = 10;
}
