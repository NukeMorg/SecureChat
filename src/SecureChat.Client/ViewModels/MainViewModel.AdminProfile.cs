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
using SecureChat.Export;
using Serilog;

namespace SecureChat.Client.ViewModels;

/// <summary>Домен «Администрирование, профиль и экспорт» ViewModel (партиал).</summary>
public partial class MainViewModel
{
    // ---------- Блокировка (событие Banned от сервера) и смена аккаунта ----------

    private async Task OnBannedAsync(string reason)
    {
        _dialogs.ShowWarning(
            string.IsNullOrEmpty(reason)
                ? "Ваш аккаунт заблокирован администратором."
                : $"Ваш аккаунт заблокирован администратором.\nПричина: {reason}",
            "Блокировка");
        await PerformAccountSwitchAsync();
    }

    [RelayCommand]
    private async Task SwitchAccountAsync() => await PerformAccountSwitchAsync();

    private async Task PerformAccountSwitchAsync()
    {
        _isSwitchedOut = true;
        await _network.DisconnectAsync(logout: true);
        _config.ClearAutoLoginState();
        Detach(); // этот ViewModel больше не получает события сети
        _sessionContext.Clear();

        // singleton-сервисы переживают смену аккаунта — их криптокэши прежней сессии
        // затираются явна: диалог нового аккаунта не должен шифроваться ключом,
        // которым владел прежний аккаунт (иначе нарушается попарная изоляция ключей)
        _dialogManager.ClearSessionKeys();
        _channelCrypto.Reset();
        _publicKeys.Clear();

        var app = (App)Application.Current;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var oldMain = app.MainWindow;
        oldMain?.Hide();

        try
        {
            var loginWindow = _windows.CreateLogin();
            bool? res = loginWindow.ShowDialog();
            if (res == true && _sessionContext.Current != null)
            {
                // новая сессия уже в контексте (её положил LoginViewModel)
                var nextMain = _windows.CreateMain();
                Application.Current.MainWindow = nextMain;
                nextMain.Show();
                oldMain?.Close(); // закрыть именно старое (скрытое) окно — MainWindow уже переприсвоен
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
            else
            {
                app.Shutdown();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Account switch failed");
            app.Shutdown();
            throw;
        }
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        try
        {
            await _network.ConnectAsync(_serverAddress);
            await _network.HelloAsync(new HelloPayload { ClientId = _clientId, Token = _token });
            var contacts = await _network.GetContactsAsync();
            if (contacts != null) ApplyContactList(contacts);
            await RefreshChannelsAsync();
            UpdateTitleAndStatus();
            _dialogs.ShowInfo("Переподключение выполнено успешно.", "Сервер");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reconnect failed");
            _dialogs.ShowError($"Reconnect failed: {ex.Message}", "Ошибка");
        }
    }

    [RelayCommand]
    private void ExitApplication() => Application.Current.Shutdown();

    // ---------- Администрирование (видно только Admin) ----------

    [RelayCommand]
    private async Task BanSelectedUserAsync()
    {
        if (SelectedChat is not ContactItem contact)
        {
            _dialogs.ShowInfo("Выберите пользователя в списке контактов.", "Администрирование");
            return;
        }

        string? reason = _dialogs.Prompt("Причина блокировки", "");
        if (reason == null) return;

        var resp = await _network.BanUserAsync(new BanUserPayload { TargetId = contact.Id, Reason = reason });
        if (resp?.Status == "Ok")
            _dialogs.ShowInfo($"Пользователь {contact.Name} (ID: {contact.Id}) заблокирован.", "Администрирование");
        else
            _dialogs.ShowError($"Не удалось заблокировать: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
    }

    [RelayCommand]
    private async Task UnbanSelectedUserAsync()
    {
        if (SelectedChat is not ContactItem contact)
        {
            _dialogs.ShowInfo("Выберите пользователя в списке контактов.", "Администрирование");
            return;
        }

        var resp = await _network.UnbanUserAsync(new UnbanUserPayload { TargetId = contact.Id });
        if (resp?.Status == "Ok")
            _dialogs.ShowInfo($"Пользователь {contact.Name} (ID: {contact.Id}) разблокирован.", "Администрирование");
        else
            _dialogs.ShowError($"Не удалось разблокировать: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
    }

    [RelayCommand]
    private async Task ChangeRoleSelectedUserAsync()
    {
        if (SelectedChat is not ContactItem contact)
        {
            _dialogs.ShowInfo("Выберите пользователя в списке контактов.", "Администрирование");
            return;
        }

        string? role = _dialogs.Prompt("Роль: Admin / Employee", "Employee");
        if (string.IsNullOrWhiteSpace(role)) return;
        string normalized = role.Trim();
        if (normalized is not ("Admin" or "Employee"))
        {
            _dialogs.ShowError("Недопустимая роль. Доступны: Admin, Employee.", "Ошибка");
            return;
        }

        var resp = await _network.ChangeRoleAsync(new ChangeRolePayload { TargetId = contact.Id, Role = normalized });
        if (resp?.Status == "Ok")
            _dialogs.ShowInfo($"Роль {contact.Name} (ID: {contact.Id}) изменена на {normalized}.", "Администрирование");
        else
            _dialogs.ShowError($"Не удалось сменить роль: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
    }

    [RelayCommand]
    private void OpenSettings()
    {
        _windows.CreateSettings().ShowDialog();
    }

    [RelayCommand]
    private void OpenAuditLog()
    {
        _windows.CreateAuditLog().Show();
    }

    // ---------- Смена пароля ----------

    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        var dlg = _windows.CreatePasswordDialog();
        if (dlg.ShowDialog() != true) return;

        var resp = await _network.ChangePasswordAsync(new ChangePasswordPayload
        {
            CurrentPassword = dlg.CurrentPassword,
            NewPassword = dlg.NewPassword
        });

        if (resp?.Status == "Ok")
        {
            _dialogs.ShowInfo("Пароль изменён. Все сессии отозваны — выполните вход заново.", "Смена пароля");
            await PerformAccountSwitchAsync();
        }
        else
        {
            _dialogs.ShowError($"Не удалось сменить пароль: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
        }
    }

    // ---------- Профиль: статус, аватар, просмотр ----------

    [RelayCommand]
    private async Task ChangeStatusAsync()
    {
        string? status = _dialogs.Prompt("Статус (до 100 символов)", "");
        if (status == null) return;

        var resp = await _network.UpdateStatusAsync(new UpdateStatusPayload { Status = status });
        if (resp?.Status != "Ok")
            _dialogs.ShowError("Статус отклонён: максимум 100 символов, без управляющих символов.", "Ошибка");
    }

    [RelayCommand]
    private async Task UploadAvatarAsync()
    {
        string? path = _dialogs.PickFile("Выберите изображение аватара",
            "Изображения (PNG, JPEG)|*.png;*.jpg;*.jpeg|Все файлы|*.*");
        if (path == null) return;

        try
        {
            byte[] png = AvatarEncoder.EncodeToPng(path);
            var resp = await _network.UploadAvatarAsync(new UploadAvatarPayload
            {
                DataBase64 = Convert.ToBase64String(png)
            });
            if (resp?.Status == "Ok")
                _dialogs.ShowInfo("Аватар обновлён.", "Профиль");
            else
                _dialogs.ShowError($"Аватар отклонён: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowError(ex.Message, "Ошибка");
        }
    }

    [RelayCommand]
    private async Task ShowMyProfileAsync() => await ShowProfileAsync(_clientId);

    [RelayCommand]
    private async Task ShowSelectedProfileAsync()
    {
        if (SelectedChat is not ContactItem contact)
        {
            _dialogs.ShowInfo("Выберите пользователя в списке контактов.", "Профиль");
            return;
        }
        await ShowProfileAsync(contact.Id);
    }

    private async Task ShowProfileAsync(int targetId)
    {
        var profile = await _network.GetUserProfileAsync(new GetUserProfilePayload { TargetId = targetId });
        if (profile == null)
        {
            _dialogs.ShowInfo("Профиль недоступен: пользователь не найден среди ваших контактов.", "Профиль");
            return;
        }
        _windows.CreateProfile(profile).Show();
    }

    // ---------- Экспорт текущего чата (только клиент) ----------

    /// <summary>Строки текущего чата для экспорта: расшифрованные текстовые сообщения.</summary>
    public List<ChatExportRow>? CollectCurrentChatRows()
    {
        if (SelectedChat is ChannelItem channel)
        {
            if (!_allChannelMessages.TryGetValue(channel.Id, out var channelCol)) return null;
            return channelCol
                .Where(m => m.ContentType == "Text" && m.Text != "Сообщение удалено")
                .Select(m => new ChatExportRow
                {
                    Id = m.Id,
                    Sender = m.IsOutgoing ? _userName : GetChannelMemberName(channel.Id, m.SenderId),
                    Text = m.Text,
                    TimestampUtc = m.Timestamp.ToUniversalTime()
                })
                .ToList();
        }

        if (_currentContactId <= 0 ||
            !_allDialogs.TryGetValue(_currentContactId, out var dialog)) return null;

        var contact = _contacts.FirstOrDefault(c => c.Id == _currentContactId);
        string contactName = contact?.RawName ?? $"User {_currentContactId}";
        return dialog
            .Where(m => m.ContentType == "Text" && m.Text != "Сообщение удалено")
            .Select(m => new ChatExportRow
            {
                Id = m.Id,
                Sender = m.IsOutgoing ? _userName : contactName,
                Text = m.Text,
                TimestampUtc = m.Timestamp.ToUniversalTime()
            })
            .ToList();
    }

    /// <summary>Строки-вложения текущего чата (имя файла, без содержимого).</summary>
    public List<ChatExportRow>? CollectCurrentChatFileRows()
    {
        if (SelectedChat is ChannelItem channel)
        {
            if (!_allChannelMessages.TryGetValue(channel.Id, out var channelCol)) return null;
            return channelCol
                .Where(m => m.ContentType == "File")
                .Select(m => new ChatExportRow
                {
                    Id = m.Id,
                    Sender = m.IsOutgoing ? _userName : GetChannelMemberName(channel.Id, m.SenderId),
                    Text = "📎 " + Path.GetFileName(m.FilePath ?? "файл"),
                    TimestampUtc = m.Timestamp.ToUniversalTime()
                })
                .ToList();
        }

        if (_currentContactId <= 0 || !_allDialogs.TryGetValue(_currentContactId, out var dialog)) return null;
        var contact = _contacts.FirstOrDefault(c => c.Id == _currentContactId);
        string contactName = contact?.RawName ?? $"User {_currentContactId}";
        return dialog
            .Where(m => m.ContentType == "File")
            .Select(m => new ChatExportRow
            {
                Id = m.Id,
                Sender = m.IsOutgoing ? _userName : contactName,
                Text = "📎 " + Path.GetFileName(m.FilePath ?? "файл"),
                TimestampUtc = m.Timestamp.ToUniversalTime()
            })
            .ToList();
    }

    /// <summary>Заголовок текущего чата (для печати в представлении).</summary>
    public string GetChatTitle()
    {
        if (SelectedChat is ChannelItem channel)
            return "# " + channel.Name;
        var contact = _contacts.FirstOrDefault(c => c.Id == _currentContactId);
        return contact?.RawName ?? $"User {_currentContactId}";
    }

    [RelayCommand]
    private void ExportExcel()
    {
        var rows = CollectCurrentChatRows();
        if (rows == null)
        {
            _dialogs.ShowInfo("Выберите чат для экспорта.", "Экспорт");
            return;
        }

        string? fileName = _dialogs.PickSaveFile("Экспорт в Excel", "Книга Excel (*.xlsx)|*.xlsx",
            PathSanitizer.SanitizeFileName($"chat-{DateTime.Now:yyyyMMdd-HHmm}", "chat") + ".xlsx");
        if (fileName == null) return;

        try
        {
            var stats = ChatAggregator.Aggregate(rows);
            new ExcelStatsRenderer().Render(stats, fileName);
            Log.Information("Chat exported to Excel {File} rows={Count}", fileName, stats.TotalMessages);
            _dialogs.ShowInfo($"Экспорт выполнен: {stats.TotalMessages:N0} сообщений.\n{fileName}", "Экспорт");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Excel export failed");
            _dialogs.ShowError($"Ошибка экспорта: {ex.Message}", "Ошибка");
        }
    }

    [RelayCommand]
    private void ExportWord()
    {
        var rows = CollectCurrentChatRows();
        if (rows == null)
        {
            _dialogs.ShowInfo("Выберите чат для экспорта.", "Экспорт");
            return;
        }

        string? fileName = _dialogs.PickSaveFile("Экспорт в Word", "Документ Word (*.docx)|*.docx",
            PathSanitizer.SanitizeFileName($"chat-{DateTime.Now:yyyyMMdd-HHmm}", "chat") + ".docx");
        if (fileName == null) return;

        try
        {
            var stats = ChatAggregator.Aggregate(rows);
            new WordStatsRenderer().Render(stats, fileName);
            Log.Information("Chat exported to Word {File} rows={Count}", fileName, stats.TotalMessages);
            _dialogs.ShowInfo($"Экспорт выполнен: {stats.TotalMessages:N0} сообщений.\n{fileName}", "Экспорт");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Word export failed");
            _dialogs.ShowError($"Ошибка экспорта: {ex.Message}", "Ошибка");
        }
    }

    // ---------- Справка и прочее ----------

    [RelayCommand]
    private void ShowMyPublicKey()
    {
        Clipboard.SetText(_publicKeyPem);
        _dialogs.ShowInfo("Публичный ключ скопирован в буфер обмена.", "Ключ");
    }

    [RelayCommand]
    private void ShowAbout()
    {
        _dialogs.ShowInfo("SecureChat Enterprise v2.0\n\nКорпоративный мессенджер на WebSocket со сквозным шифрованием (RSA-2048 + AES-256-GCM).",
            "О программе");
    }

    [RelayCommand]
    private void ShowHelpGuide()
    {
        _windows.CreateHelp().Show();
    }

}
