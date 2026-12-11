using System.ComponentModel;

namespace SecureChat.Client.Models;

/// <summary>
/// Элемент списка чатов (левая панель): канал-группа («пишут все») или канал-трансляция
/// («публикуют владелец и админы»).
/// </summary>
public class ChannelItem : INotifyPropertyChanged
{
    private string _name = "";
    private string _subtitle = "";
    private string _type = "Group";        // "Group" | "Channel"
    private string _myRole = "Member";     // "Owner" | "Admin" | "Member" — моя роль в этом чате

    public string Id { get; set; } = "";
    public int OwnerId { get; set; }

    private bool _isOwner;
    public bool IsOwner
    {
        get => _isOwner;
        set { _isOwner = value; OnPropertyChanged(nameof(IsOwner)); OnPropertyChanged(nameof(CanPost)); }
    }

    /// <summary>Тип чата: "Group" (пишут все) или "Channel" (трансляция).</summary>
    public string Type
    {
        get => _type;
        set { _type = value; OnPropertyChanged(nameof(Type)); OnPropertyChanged(nameof(IsBroadcast)); OnPropertyChanged(nameof(CanPost)); }
    }

    /// <summary>Моя роль в чате; приходит с сервера (ChannelDto.MyRole) и обновляется событием ChannelMemberRoleChanged.</summary>
    public string MyRole
    {
        get => _myRole;
        set { _myRole = value; OnPropertyChanged(nameof(MyRole)); OnPropertyChanged(nameof(CanPost)); OnPropertyChanged(nameof(IsChannelManager)); }
    }

    /// <summary>Трансляция: публиковать могут только владелец и админы.</summary>
    public bool IsBroadcast => _type == "Channel";

    /// <summary>Могу ли я публиковать в этот чат.</summary>
    // роль из ChannelDto.MyRole — единственный источник прав, согласный с серверной
    // проверкой IsChannelManager (владелец всегда имеет роль "Owner" в ChannelMembers):
    // флаг _isOwner делал клиентскую проверку шире серверной
    public bool CanPost => !IsBroadcast || _myRole is "Owner" or "Admin";

    /// <summary>Менеджер чата (управление участниками, ротация ключа).</summary>
    public bool IsChannelManager => _myRole is "Owner" or "Admin";

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(nameof(Name)); }
    }

    public string Subtitle
    {
        get => _subtitle;
        set { _subtitle = value; OnPropertyChanged(nameof(Subtitle)); }
    }

    // Непрочитанные сообщения канала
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

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
