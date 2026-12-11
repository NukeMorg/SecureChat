using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Core;
using SecureChat.Crypto;
using Serilog;

namespace SecureChat.Client.ViewModels;

/// <summary>Домен «Каналы» ViewModel: список, права, состав участников (партиал).</summary>
public partial class MainViewModel
{
    // ---------- Каналы: список, создание, участники, ротация ключа  ----------

    private async Task RefreshChannelsAsync()
    {
        var list = await _network.GetChannelsAsync();
        if (list == null) return;

        // Список обновляется на месте, а не пересоздаётся: существующие ChannelItem сохраняют
        // счётчик непрочитанных и остаются живыми ссылками (выбранный чат, открытое окно участников)
        var existing = _channels.ToDictionary(c => c.Id);
        var ordered = new List<ChannelItem>(list.Channels.Count);
        foreach (var c in list.Channels)
        {
            if (!existing.Remove(c.Id, out var item))
            {
                item = new ChannelItem();
                _channels.Add(item);
            }
            ApplyChannelDto(item, c);
            ordered.Add(item);
        }
        foreach (var left in existing.Values) // каналы, из которых нас исключили
            _channels.Remove(left);

        // порядок — как на сервере (по имени): новый канал встаёт на своё место
        for (int i = 0; i < ordered.Count; i++)
        {
            int at = _channels.IndexOf(ordered[i]);
            if (at != i) _channels.Move(at, i);
        }

        UpdateChannelPermissions();

        // Восстанавливаем GroupKey для каналов/групп после перезапуска клиента,
        // чтобы расшифровка истории и входящих сообщений работала сразу.
        foreach (var c in list.Channels)
        {
            if (!_channelCrypto.HasGroupKey(c.Id))
                await _network.JoinChannelAsync(new JoinChannelPayload { ChannelId = c.Id });
        }
    }

    /// <summary>Данные серверного DTO в элементе списка (создание и обновление на месте — одна логика подписи).</summary>
    private void ApplyChannelDto(ChannelItem item, ChannelDto c)
    {
        string ownerText = string.IsNullOrWhiteSpace(c.OwnerUsername)
            ? c.OwnerDisplayName
            : $"{c.OwnerDisplayName} (@{c.OwnerUsername})";
        string roleSuffix = c.MyRole switch
        {
            "Owner" => " · вы: владелец",
            "Admin" => " · вы: админ",
            _ => ""
        };
        item.Id = c.Id;
        item.Name = c.Name;
        item.OwnerId = c.OwnerId;
        item.IsOwner = c.OwnerId == _clientId;
        item.Type = c.Type;
        item.MyRole = c.MyRole;
        item.Subtitle = $"{ChannelKindLabel(c.Type)} · {c.MembersCount} участн. · владелец: {ownerText}{roleSuffix}";
    }

    /// <summary>Подпись вида чата для списка: «Канал» (трансляция) или «Группа».</summary>
    private static string ChannelKindLabel(string type) => type == "Channel"
        ? LocalizationSource.Get("ChannelKindChannel")
        : LocalizationSource.Get("ChannelKindGroup");

    // ---------- Права на выбранный чат ----------

    /// <summary>
    /// Выбранный канал: берём актуальный экземпляр из _channels по Id — список обновляется
    /// на месте, но SelectedChat может остаться на удалённом из списка элементе.
    /// </summary>
    private ChannelItem? GetSelectedChannel() =>
        SelectedChat is ChannelItem selected
            ? _channels.FirstOrDefault(c => c.Id == selected.Id) ?? selected
            : null;

    /// <summary>Пересчёт прав на выбранный чат: публикация, управление участниками, назначение админов.</summary>
    private void UpdateChannelPermissions()
    {
        var channel = GetSelectedChannel();
        if (channel == null)
        {
            // Direct-чат: писать может всегда, канальное управление не применимо
            IsChannelSelected = false;
            CanPostToSelected = true;
            IsChannelReadOnly = false;
            CanManageSelectedChannel = false;
            CanAppointAdmins = false;
            return;
        }

        bool serverAdmin = _role == "Admin";
        IsChannelSelected = true;
        CanPostToSelected = channel.CanPost;
        IsChannelReadOnly = !channel.CanPost;
        CanManageSelectedChannel = channel.IsChannelManager || serverAdmin;
        CanAppointAdmins = channel.IsOwner || serverAdmin;
    }

    [RelayCommand]
    private async Task RefreshChannelsListAsync()
    {
        if (!_network.IsConnected)
        {
            _dialogs.ShowWarning("Нет подключения к серверу. Выполните переподключение (Ctrl+Shift+R).", "Сервер");
            return;
        }
        await RefreshChannelsAsync();
    }

    [RelayCommand]
    private void ManageChannelMembers()
    {
        var channel = GetSelectedChannel();
        if (channel == null)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("MenuChannels"));
            return;
        }

        var dlg = _windows.CreateChannelMembers(
            channel,
            _clientId,
            _role == "Admin",
            _contacts,
            () => RunOnUi(() =>
            {
                InvalidateChannelMembersCache(channel.Id);
                _ = RefreshChannelsAsync();
            }));
        dlg.ShowDialog();
    }

    [RelayCommand]
    private async Task CreateChannelAsync()
    {
        var dialog = _windows.CreateChannelCreation(_contacts);
        if (dialog.ShowDialog() != true) return;

        string name = dialog.ChannelName;
        var selectedMembers = dialog.SelectedMemberUsernames;

        var resp = await _network.CreateChannelAsync(new CreateChannelPayload { Name = name, Type = dialog.ChannelType });
        if (resp?.Status == "Ok")
        {
            // Добавляем выбранных участников по Username
            foreach (string memberUsername in selectedMembers)
            {
                var addResp = await _network.AddChannelMemberAsync(new AddChannelMemberPayload
                {
                    ChannelId = resp.ChannelId,
                    Username = memberUsername
                });
                if (addResp?.Status != "Ok")
                {
                    Log.Warning("Failed to add member @{Username} to new channel {ChannelId}: {Status}",
                        memberUsername, resp.ChannelId, addResp?.Status);
                }
            }

            // Генерируем GroupKey, доставляем участникам и сохраняем копию владельца на сервере
            // (даже при 0 приглашённых участников — иначе ключ теряется после перезапуска).
            long? rotatedVersion = await _channelKeys.RotateAsync(resp.ChannelId);
            if (rotatedVersion == null && !_channelCrypto.HasGroupKey(resp.ChannelId))
                _channelCrypto.SetGroupKey(resp.ChannelId, _crypto.GenerateSessionKey());

            await RefreshChannelsAsync();
            var created = _channels.FirstOrDefault(c => c.Id == resp.ChannelId);
            if (created != null) SelectedChat = created;
        }
        else
        {
            _dialogs.ShowError($"Не удалось создать канал: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
        }
    }

    [RelayCommand]
    private async Task AddChannelMemberAsync()
    {
        if (SelectedChat is not ChannelItem channel)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("MenuChannels"));
            return;
        }

        string? input = _dialogs.Prompt("Username пользователя (например, @ivan_petrov)", "");
        if (string.IsNullOrWhiteSpace(input)) return;

        string normUsername = Validators.NormalizeUsername(input);
        if (!Validators.ValidateUsername(normUsername))
        {
            _dialogs.ShowWarning("Некорректный Username: 3–32 символа (латиница a-z, цифры 0-9, _).", "Ошибка");
            return;
        }

        var resp = await _network.AddChannelMemberAsync(new AddChannelMemberPayload
        { ChannelId = channel.Id, Username = normUsername });
        if (resp?.Status != "Ok")
        {
            _dialogs.ShowError($"Не удалось добавить участника: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
            return;
        }

        // backward secrecy: новый ключ доставляется всем, включая нового участника
        InvalidateChannelMembersCache(channel.Id);
        await _channelKeys.RotateAsync(channel.Id);
        await RefreshChannelsAsync();
    }

    private async Task OnChannelMemberRemovedAsync(ChannelMemberRemovedPayload p)
    {
        var channel = _channels.FirstOrDefault(c => c.Id == p.ChannelId);
        InvalidateChannelMembersCache(p.ChannelId);
        await RefreshChannelsAsync();

        // forward secrecy при бане/удалении: менеджер канала (владелец/админ) ротирует ключ.
        // При ручном удалении ротацию уже выполнил действующий менеджер — пропускаем.
        if (channel != null && channel.OwnerId == _clientId &&
            _rotationDoneForRemovedEvent != p.ChannelId)
        {
            await _channelKeys.RotateAsync(p.ChannelId);
        }
        if (_rotationDoneForRemovedEvent == p.ChannelId)
            _rotationDoneForRemovedEvent = null;
    }

    [RelayCommand]
    private async Task RemoveChannelMemberAsync()
    {
        var channel = GetSelectedChannel();
        if (channel == null)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("MenuChannels"));
            return;
        }

        string? input = _dialogs.Prompt("Username (@user) или ID участника для удаления", "");
        if (string.IsNullOrWhiteSpace(input)) return;

        int? userId = await ResolveChannelMemberIdAsync(channel.Id, input);
        if (userId == null)
        {
            _dialogs.ShowWarning("Участник не найден в этом чате.", "Ошибка");
            return;
        }

        var resp = await _network.RemoveChannelMemberAsync(new RemoveChannelMemberPayload
        { ChannelId = channel.Id, UserId = userId.Value });
        if (resp?.Status != "Ok")
        {
            _dialogs.ShowError($"Не удалось удалить участника: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
            return;
        }

        // forward secrecy: новый ключ — только оставшимся участникам;
        // пришедшее следом событие ChannelMemberRemoved пропускаем, чтобы не ротировать дважды
        InvalidateChannelMembersCache(channel.Id);
        _rotationDoneForRemovedEvent = channel.Id;
        await _channelKeys.RotateAsync(channel.Id);
        await RefreshChannelsAsync();
    }

    [RelayCommand]
    private async Task AppointChannelAdminAsync()
    {
        await SetChannelMemberRoleAsync("Admin", "Username (@user) или ID участника для назначения админом");
    }

    [RelayCommand]
    private async Task RevokeChannelAdminAsync()
    {
        await SetChannelMemberRoleAsync("Member", "Username (@user) или ID участника для снятия админа");
    }

    /// <summary>Назначение/снятие админа канала. Состав участников не меняется — ротация ключа не требуется.</summary>
    private async Task SetChannelMemberRoleAsync(string role, string prompt)
    {
        var channel = GetSelectedChannel();
        if (channel == null)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("MenuChannels"));
            return;
        }

        string? input = _dialogs.Prompt(prompt, "");
        if (string.IsNullOrWhiteSpace(input)) return;

        int? userId = await ResolveChannelMemberIdAsync(channel.Id, input);
        if (userId == null)
        {
            _dialogs.ShowWarning("Участник не найден в этом чате.", "Ошибка");
            return;
        }

        var resp = await _network.SetChannelMemberRoleAsync(new SetChannelMemberRolePayload
        { ChannelId = channel.Id, UserId = userId.Value, Role = role });
        if (resp?.Status != "Ok")
        {
            _dialogs.ShowError($"Не удалось изменить роль участника: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
            return;
        }

        InvalidateChannelMembersCache(channel.Id);
        await RefreshChannelsAsync();
        _dialogs.ShowInfo(
            role == "Admin" ? "Участник назначен администратором." : "Права администратора сняты.",
            "Каналы");
    }

    /// <summary>Разрешает участника канала по числовому ID или @username.</summary>
    private async Task<int?> ResolveChannelMemberIdAsync(string channelId, string input)
    {
        string trimmed = input.Trim();
        if (int.TryParse(trimmed, out int numericId) && numericId > 0)
            return numericId;

        string norm = Validators.NormalizeUsername(trimmed);
        if (string.IsNullOrEmpty(norm)) return null;

        var members = await _network.GetChannelMembersAsync(new JoinChannelPayload { ChannelId = channelId });
        return members?.Members
            .FirstOrDefault(m => string.Equals(m.Username, norm, StringComparison.OrdinalIgnoreCase))
            ?.UserId;
    }

    private void OnChannelMemberRoleChanged(ChannelMemberRoleChangedPayload p)
    {
        // если роль сменили у нас — обновляем элемент списка, подпись и права на выбранный чат;
        // сервер шлёт только "Admin"|"Member" — роль владельца защищена CannotChangeOwnerRole
        InvalidateChannelMembersCache(p.ChannelId);
        var channel = _channels.FirstOrDefault(c => c.Id == p.ChannelId);
        if (channel != null && p.UserId == _clientId)
        {
            channel.MyRole = p.Role;
            _ = RefreshChannelsAsync();
        }
        UpdateChannelPermissions();
    }

    /// <summary>Сброс кэша имён участников канала (после изменения состава или ролей).</summary>
    private void InvalidateChannelMembersCache(string channelId)
    {
        _channelMemberNames.Remove(channelId);
    }

    /// <summary>Ротация GroupKey — оркестрация в IChannelKeyService (раздача + анонс).</summary>
    private async Task RotateChannelKeyAsync(string channelId)
    {
        await _channelKeys.RotateAsync(channelId);
    }

    /// <summary>Приём GroupKey: расшифровка своим приватным ключом, сброс ratchet-цепочек.</summary>
    private void OnGroupKeyDelivery(GroupKeyDeliveryPayload payload)
    {
        RunOnUi(() =>
        {
            if (!_channelKeys.AcceptGroupKey(payload)) return;

            if (_loadedChannelIds.Contains(payload.ChannelId) &&
                (!_allChannelMessages.TryGetValue(payload.ChannelId, out var msgs) || msgs.Count == 0))
            {
                _loadedChannelIds.Remove(payload.ChannelId);
                if (SelectedChat is ChannelItem ch && ch.Id == payload.ChannelId)
                    _ = EnsureChannelHistoryAsync(payload.ChannelId);
            }
        });
    }

}
