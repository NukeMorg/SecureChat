using System.ComponentModel;

namespace SecureChat.Client.Models;

// Элемент списка контактов с уведомлением UI об изменениях (INotifyPropertyChanged)
public class ContactItem : INotifyPropertyChanged
{
    private string _name = "";                       // Имя, заданное пользователем в профиле (UserName)
    private bool _isOnline;                          // Статус присутствия
    private string _statusText = "не в сети";        // Текст статуса для UI

    public int Id { get; set; }

    // Отображаемое имя из профиля; если оно пустое — fallback на "User {Id}", чтобы UI не ломался
    public string Name
    {
        get => string.IsNullOrWhiteSpace(_name) ? $"User {Id}" : _name;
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
            OnPropertyChanged(nameof(UnreadBadge));
        }
    }

    public string UnreadBadge => _unreadCount > 0 ? $"● {_unreadCount}" : "";

    public event PropertyChangedEventHandler? PropertyChanged;
    // Уведомление UI об изменении свойства
    protected void OnPropertyChanged(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}