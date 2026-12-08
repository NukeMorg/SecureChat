using SecureChat.Core;

namespace SecureChat.Client.Services;

/// <summary>
/// Нейтральные UI-тексты результата серверных операций: без стектрейсов и
/// внутренних деталей (анти-enumeration на стороне клиента). Вынесено из
/// ViewModel — единый источник формулировок для админ-операций, каналов и статусов.
/// </summary>
public static class ChatTexts
{
    /// <summary>Нейтральные тексты ошибок сервера.</summary>
    public static string MapErrorText(string errorCode) => errorCode switch
    {
        "MessageRejected" => "Сообщение отклонено сервером: проверьте размер и формат.",
        "InvalidDisplayName" or "InvalidUserName" => "Некорректное отображаемое имя (1–100 символов).",
        "InvalidUsername" => "Некорректный Username (3–32 символа: латиница a-z, цифры 0-9, _).",
        "UnknownClient" => "Сессия недействительна. Выполните вход заново.",
        _ => $"Ошибка: {errorCode}"
    };

    /// <summary>Нейтральные тексты результатов админ-операций и смены пароля.</summary>
    public static string MapAdminError(string? status) => status switch
    {
        "Forbidden" => "Недостаточно прав.",
        "NotFound" => "Пользователь не найден.",
        "CannotBanSelf" => "Нельзя заблокировать себя.",
        "CannotChangeOwnRole" => "Нельзя изменить собственную роль.",
        "InvalidReason" => "Некорректная причина блокировки.",
        "InvalidRole" => "Недопустимая роль.",
        "WrongPassword" => "Текущий пароль неверен.",
        "SamePassword" => "Новый пароль должен отличаться от текущего.",
        "WeakPassword" => "Пароль: минимум 8 символов, хотя бы одна буква и одна цифра.",
        "EditWindowExpired" => "Срок редактирования истёк (15 минут).",
        "NotSupported" => "Редактирование доступно только в личных чатах.",
        "NotConnected" => "Нет подключения к серверу.",
        _ => "ошибка сервера."
    };

    /// <summary>Нейтральные тексты результатов операций с каналами.</summary>
    public static string MapChannelError(string? status) => status switch
    {
        "Forbidden" => "Недостаточно прав (доступно владельцу и админам канала).",
        "NotFound" => "Канал или пользователь не найден.",
        "InvalidName" => "Название: 1–100 символов, без управляющих символов.",
        "InvalidUsername" => "Некорректный Username (3–32 символа: a-z, 0-9, _, не только цифры).",
        "InvalidType" => "Недопустимый тип чата (Группа или Канал).",
        "InvalidRole" => "Недопустимая роль участника.",
        "NameExists" => "Канал с таким названием уже существует.",
        "AlreadyMember" => "Пользователь уже участник канала.",
        "CannotRemoveOwner" => "Нельзя удалить владельца канала.",
        "CannotRemoveSelf" => "Нельзя удалить себя.",
        "CannotChangeOwnerRole" => "Роль владельца канала изменить нельзя.",
        "NotConnected" => "Нет подключения к серверу.",
        _ => "ошибка сервера."
    };

    /// <summary>Глифы статусов доставки в стиле Telegram: Sent → ✓, Delivered → ✓✓ (серые), Read → ✓✓ (акцентные).</summary>
    public static string MapStatusGlyph(string status) => status switch
    {
        "Sending" => "◷",
        "Sent" or "UserOffline" => "✓",
        "Delivered" or "Read" => "✓✓",
        _ => status
    };

    /// <summary>Размер файла: число по CurrentCulture, единицы — из локализованных ресурсов.</summary>
    public static string FormatFileSize(long bytes) =>
        FileSizeFormatter.Format(bytes,
            LocalizationSource.Get("UnitBytes"),
            LocalizationSource.Get("UnitKilobytes"),
            LocalizationSource.Get("UnitMegabytes"));
}
