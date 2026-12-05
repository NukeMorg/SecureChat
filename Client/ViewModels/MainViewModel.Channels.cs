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
        _channels.Clear();
        foreach (var c in list.Channels)
        {
            string ownerText = string.IsNullOrWhiteSpace(c.OwnerUsername)
                ? c.OwnerDisplayName
                : $"{c.OwnerDisplayName} (@{c.OwnerUsername})";
            _channels.Add(new ChannelItem
            {
                Id = c.Id,
                Name = c.Name,
                OwnerId = c.OwnerId,
                IsOwner = c.OwnerId == _clientId,
                Type = c.Type,
                MyRole = c.MyRole,
                Subtitle = $"{ChannelKindLabel(c.Type)} · {c.MembersCount} участн. · владелец: {ownerText}"
            });
        }
        UpdateChannelPermissions();
    }

    /// <summary>Подпись вида чата для списка: «Канал» (трансляция) или «Группа».</summary>
    private static string ChannelKindLabel(string type) => type == "Channel"
        ? LocalizationSource.Get("ChannelKindChannel")
        : LocalizationSource.Get("ChannelKindGroup");

    // ---------- Права на выбранный чат ----------

    /// <summary>
    /// Выбранный канал: после RefreshChannelsAsync список пересоздаётся, поэтому
    /// берём актуальный экземпляр из _channels по Id (SelectedChat может ссылаться на старый).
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
            CanPostToSelected = true;
            IsChannelReadOnly = false;
            CanManageSelectedChannel = false;
            CanAppointAdmins = false;
            return;
        }

        bool serverAdmin = _role == "Admin";
        CanPostToSelected = channel.CanPost;
        IsChannelReadOnly = !channel.CanPost;
        CanManageSelectedChannel = channel.IsChannelManager || serverAdmin;
        CanAppointAdmins = channel.IsOwner || serverAdmin;
    }

    [RelayCommand]
    private async Task RefreshChannelsListAsync() => await RefreshChannelsAsync();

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
            // Owner генерирует GroupKey локально
            _channelCrypto.SetGroupKey(resp.ChannelId, _crypto.GenerateSessionKey());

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

            if (selectedMembers.Count > 0)
            {
                await _channelKeys.RotateAsync(resp.ChannelId);
            }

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
        if (SelectedChat is not ChannelItem channel)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("MenuChannels"));
            return;
        }
        if (!int.TryParse(_dialogs.Prompt("ID пользователя для удаления", ""), out int userId) || userId <= 0)
            return;

        var resp = await _network.RemoveChannelMemberAsync(new RemoveChannelMemberPayload
        { ChannelId = channel.Id, UserId = userId });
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
        await SetChannelMemberRoleAsync("Admin", "ID пользователя для назначения админом");
    }

    [RelayCommand]
    private async Task RevokeChannelAdminAsync()
    {
        await SetChannelMemberRoleAsync("Member", "ID пользователя для снятия админа");
    }

    /// <summary>Назначение/снятие админа канала. Состав участников не меняется — ротация ключа не требуется.</summary>
    private async Task SetChannelMemberRoleAsync(string role, string prompt)
    {
        if (SelectedChat is not ChannelItem channel)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("MenuChannels"));
            return;
        }
        if (!int.TryParse(_dialogs.Prompt(prompt, ""), out int userId) || userId <= 0)
            return;

        var resp = await _network.SetChannelMemberRoleAsync(new SetChannelMemberRolePayload
        { ChannelId = channel.Id, UserId = userId, Role = role });
        if (resp?.Status != "Ok")
        {
            _dialogs.ShowError($"Не удалось изменить роль участника: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
            return;
        }

        // своё событие ChannelMemberRoleChanged придёт всем, включая нас (Clients.Group) — кэш обновится там
        InvalidateChannelMembersCache(channel.Id);
    }

    private void OnChannelMemberRoleChanged(ChannelMemberRoleChangedPayload p)
    {
        // если роль сменили у нас — обновляем элемент списка и права на выбранный чат;
        // сервер шлёт только "Admin"|"Member" — роль владельца защищена CannotChangeOwnerRole
        var channel = _channels.FirstOrDefault(c => c.Id == p.ChannelId);
        if (channel != null && p.UserId == _clientId)
        {
            channel.MyRole = p.Role;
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
        RunOnUi(() => _channelKeys.AcceptGroupKey(payload));
    }

}
