using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

    public bool CanManageMembers => _channel.IsChannelManager || _isServerAdmin;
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
