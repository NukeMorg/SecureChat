using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Core;

namespace SecureChat.Client.ViewModels;

/// <summary>Строка участника канала/группы в окне управления составом и ролями.</summary>
public partial class ChannelMemberItem : ObservableObject
{
    public int UserId { get; init; }
    public string Username { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public bool IsOnline { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoleLabel))]
    [NotifyPropertyChangedFor(nameof(IsOwner))]
    [NotifyPropertyChangedFor(nameof(IsAdmin))]
    private string _role = "Member";

    public bool IsOwner => Role == "Owner";
    public bool IsAdmin => Role == "Admin";

    public string RoleLabel => Role switch
    {
        "Owner" => "Владелец",
        "Admin" => "Админ",
        _ => "Участник"
    };

    public string PrimaryText => string.IsNullOrWhiteSpace(DisplayName)
        ? $"@{Username}"
        : DisplayName;

    public string SecondaryText => string.IsNullOrWhiteSpace(Username)
        ? $"ID: {UserId}"
        : $"@{Username} · ID: {UserId}";
}

/// <summary>
/// ViewModel окна участников и ролей канала/группы: просмотр состава, добавление по @username,
/// удаление (с ротацией GroupKey) и назначение/снятие администраторов.
/// </summary>
public partial class ChannelMembersViewModel : ObservableObject
{
    private readonly ChannelItem _channel;
    private readonly int _selfUserId;
    private readonly bool _isServerAdmin;
    private readonly INetworkService _network;
    private readonly IChannelKeyService _channelKeys;
    private readonly IDialogService _dialogs;

    public string WindowTitle => $"{(_channel.IsBroadcast ? "Канал" : "Группа")}: {_channel.Name}";
    public string ChannelSubtitle => _channel.IsBroadcast
        ? "Канал-трансляция: писать могут владелец и администраторы"
        : "Группа: писать могут все участники; администраторы управляют составом и удаляют сообщения";

    /// <summary>Управление составом: владелец, админ канала (роль Owner|Admin) или серверный Admin.</summary>
    public bool CanManageMembers => _channel.IsChannelManager || _isServerAdmin;

    /// <summary>Назначение/снятие админов: только владелец или серверный Admin (не админ канала).</summary>
    public bool CanAppointAdmins => _channel.IsOwner || _isServerAdmin;

    public ObservableCollection<ChannelMemberItem> Members { get; } = new();
    public ObservableCollection<string> ContactSuggestions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleAdminSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    [NotifyPropertyChangedFor(nameof(ToggleAdminButtonText))]
    private ChannelMemberItem? _selectedMember;

    [ObservableProperty] private string _newMemberUsername = "";
    [ObservableProperty] private bool _isBusy;

    public bool CanToggleAdminSelected =>
        CanAppointAdmins && SelectedMember != null && !SelectedMember.IsOwner && !IsBusy;

    public bool CanRemoveSelected =>
        CanManageMembers && SelectedMember != null && !SelectedMember.IsOwner &&
        SelectedMember.UserId != _selfUserId && (!SelectedMember.IsAdmin || CanAppointAdmins) && !IsBusy;

    public string ToggleAdminButtonText =>
        SelectedMember?.IsAdmin == true ? "Снять админа" : "Назначить админом";

    public event EventHandler? CloseRequested;
    public event EventHandler? MembershipChanged;

    public ChannelMembersViewModel(
        ChannelItem channel,
        int selfUserId,
        bool isServerAdmin,
        IEnumerable<ContactItem> contacts,
        INetworkService network,
        IChannelKeyService channelKeys,
        IDialogService dialogs)
    {
        _channel = channel;
        _selfUserId = selfUserId;
        _isServerAdmin = isServerAdmin;
        _network = network;
        _channelKeys = channelKeys;
        _dialogs = dialogs;

        foreach (var c in contacts)
        {
            if (!string.IsNullOrWhiteSpace(c.Username))
                ContactSuggestions.Add("@" + c.Username);
        }

        // роли меняются на лету (SignalR ChannelMemberRoleChanged): права окна и бейджи
        // участников обновляются сразу, без переоткрытия окна
        _channel.PropertyChanged += OnChannelPropertyChanged;
        _network.OnChannelMemberRoleChanged += OnNetworkRoleChanged;
    }

    /// <summary>Отписка от событий — вызывается окном при закрытии (ViewModel живёт, пока окно открыто).</summary>
    public void Detach()
    {
        _channel.PropertyChanged -= OnChannelPropertyChanged;
        _network.OnChannelMemberRoleChanged -= OnNetworkRoleChanged;
    }

    /// <summary>Права зависят от роли канала: смена MyRole (в том числе в MainViewModel) сразу пересчитывает их.</summary>
    private void OnChannelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChannelItem.MyRole)) NotifyRightsChanged();
    }

    private void OnNetworkRoleChanged(ChannelMemberRoleChangedPayload p)
    {
        if (p.ChannelId != _channel.Id) return;
        // события сети приходят из фоновых потоков — коллекцию и уведомления меняем на потоке UI
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) ApplyRoleChange(p);
        else dispatcher.Invoke(() => ApplyRoleChange(p));
    }

    private void ApplyRoleChange(ChannelMemberRoleChangedPayload p)
    {
        if (p.UserId == _selfUserId && _channel.MyRole != p.Role)
            _channel.MyRole = p.Role;            // → OnChannelPropertyChanged → права окна

        var member = Members.FirstOrDefault(m => m.UserId == p.UserId);
        if (member != null && member.Role != p.Role)
        {
            member.Role = p.Role;                // бейдж «Владелец»/«Админ»/«Участник» обновляется сам
            NotifyRightsChanged();               // CanRemoveSelected зависит от роли выбранного
        }
    }

    private void NotifyRightsChanged()
    {
        OnPropertyChanged(nameof(CanManageMembers));
        OnPropertyChanged(nameof(CanAppointAdmins));
        OnPropertyChanged(nameof(CanToggleAdminSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        OnPropertyChanged(nameof(ToggleAdminButtonText));
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var resp = await _network.GetChannelMembersAsync(new JoinChannelPayload { ChannelId = _channel.Id });
            if (resp == null) return;

            int? selectedId = SelectedMember?.UserId;
            Members.Clear();
            foreach (var m in resp.Members)
            {
                Members.Add(new ChannelMemberItem
                {
                    UserId = m.UserId,
                    Username = m.Username,
                    DisplayName = m.DisplayName,
                    IsOnline = m.IsOnline,
                    Role = m.Role
                });
            }

            if (selectedId.HasValue)
                SelectedMember = Members.FirstOrDefault(m => m.UserId == selectedId.Value);
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanToggleAdminSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
    }

    [RelayCommand]
    private async Task AddMemberAsync()
    {
        string raw = NewMemberUsername.Trim();
        if (string.IsNullOrEmpty(raw)) return;

        string normUsername = Validators.NormalizeUsername(raw);
        if (!Validators.ValidateUsername(normUsername))
        {
            _dialogs.ShowWarning("Некорректный Username: 3–32 символа (латиница a-z, цифры 0-9, _).", "Ошибка");
            return;
        }

        IsBusy = true;
        try
        {
            var resp = await _network.AddChannelMemberAsync(new AddChannelMemberPayload
            {
                ChannelId = _channel.Id,
                Username = normUsername
            });
            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось добавить участника: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
                return;
            }

            NewMemberUsername = "";
            await _channelKeys.RotateAsync(_channel.Id);
            await LoadAsync();
            MembershipChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleAdminAsync()
    {
        if (SelectedMember == null || SelectedMember.IsOwner) return;

        string targetRole = SelectedMember.IsAdmin ? "Member" : "Admin";
        IsBusy = true;
        try
        {
            var resp = await _network.SetChannelMemberRoleAsync(new SetChannelMemberRolePayload
            {
                ChannelId = _channel.Id,
                UserId = SelectedMember.UserId,
                Role = targetRole
            });

            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось изменить роль: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
                return;
            }

            SelectedMember.Role = targetRole;
            OnPropertyChanged(nameof(ToggleAdminButtonText));
            MembershipChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveMemberAsync()
    {
        if (SelectedMember == null || SelectedMember.IsOwner || SelectedMember.UserId == _selfUserId) return;

        var target = SelectedMember;
        if (!_dialogs.Confirm($"Удалить участника {target.PrimaryText} (@{target.Username})?", "Удаление участника"))
            return;

        IsBusy = true;
        try
        {
            var resp = await _network.RemoveChannelMemberAsync(new RemoveChannelMemberPayload
            {
                ChannelId = _channel.Id,
                UserId = target.UserId
            });
            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось удалить участника: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
                return;
            }

            await _channelKeys.RotateAsync(_channel.Id);
            await LoadAsync();
            MembershipChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
