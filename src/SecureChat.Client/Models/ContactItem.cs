using System.ComponentModel;

namespace SecureChat.Client.Models;

// Элемент списка контактов с уведомлением UI об изменениях (INotifyPropertyChanged)
public class ContactItem : INotifyPropertyChanged
{
    private string _name = "";                       // Отображаемое имя из профиля (DisplayName)
    private string _username = "";                   // Уникальный хэндл (Username)
    private bool _isOnline;                          // Статус присутствия
    private string _statusText = "не в сети";        // Текст статуса для UI

    public int Id { get; set; }

    /// <summary>Уникальный хэндл пользователя (без символа '@').</summary>
    public string Username
    {
        get => _username;
        set
        {
            _username = value ?? "";
            OnPropertyChanged(nameof(Username));
            OnPropertyChanged(nameof(UsernameTag));
            OnPropertyChanged(nameof(Name));
        }
    }

    /// <summary>Хэндл с '@' для отображения в UI и подсказках (или ID, если хэндл не задан).</summary>
    public string UsernameTag => string.IsNullOrWhiteSpace(_username) ? $"ID: {Id}" : $"@{_username}";

    // Отображаемое имя из профиля; если оно пустое — fallback на @username или "User {Id}", чтобы UI не ломался
    public string Name
    {
        get => !string.IsNullOrWhiteSpace(_name)
            ? _name
            : (!string.IsNullOrWhiteSpace(_username) ? $"@{_username}" : $"User {Id}");
        set
        {
            _name = value;
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(RawName));
        }
    }

    // Имя без fallback (для внутреннего использования / обновления)
    public string RawName
    {
        get => _name;
        set
        {
            _name = value;
            OnPropertyChanged(nameof(Name));      // Name зависит от _name
            OnPropertyChanged(nameof(RawName));
        }
    }

    // Онлайн-статус: при изменении обновляет и StatusText
    public bool IsOnline
    {
        get => _isOnline;
        set
        {
            _isOnline = value;
            OnPropertyChanged(nameof(IsOnline));
            StatusText = _isOnline ? "в сети" : "не в сети";
        }
    }

    // Текст статуса для отображения
    public string StatusText
    {
        get => _statusText;
        set
        {
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    // Непрочитанные сообщения: счётчик сбрасывается при открытии диалога
    private int _unreadCount;
    public int UnreadCount
    {
        get => _unreadCount;
        set
        {
            _unreadCount = value;
            OnPropertyChanged(nameof(UnreadCount));
            OnPropertyChanged(nameof(UnreadCountDisplay));
            OnPropertyChanged(nameof(UnreadBadge));
        }
    }

    /// <summary>Счётчик непрочитанных для бейджа: свыше 99 — сокращается до «99+».</summary>
    public string UnreadCountDisplay => _unreadCount > 99 ? "99+" : _unreadCount.ToString();

    public string UnreadBadge => _unreadCount > 0 ? $"● {UnreadCountDisplay}" : "";

    public event PropertyChangedEventHandler? PropertyChanged;
    // Уведомление UI об изменении свойства
    protected void OnPropertyChanged(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}