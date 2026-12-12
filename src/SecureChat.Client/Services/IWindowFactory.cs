using System.Collections.Generic;
using SecureChat.Client.Models;
using SecureChat.Client.Views;
using SecureChat.Core;

namespace SecureChat.Client.Services;

/// <summary>
/// Фабрика окон (паттерн Factory): развязывает ViewModel от конкретных представлений —
/// окна создаёт реализация в слое View, ViewModel зависит только от интерфейса.
/// </summary>
public interface IWindowFactory
{
    SettingsWindow CreateSettings();
    AuditLogWindow CreateAuditLog();
    ProfileWindow CreateProfile(UserProfileDto profile);
    ChannelCreationWindow CreateChannelCreation(IEnumerable<ContactItem> contacts);
    ChannelMembersWindow CreateChannelMembers(ChannelItem channel, int selfUserId, bool isServerAdmin,
        IEnumerable<ContactItem> contacts, System.Action? onMembershipChanged = null);
    PasswordDialog CreatePasswordDialog();
    HelpWindow CreateHelp();
    LoginWindow CreateLogin();

    /// <summary>Главное окно: сессия должна быть уже установлена в ISessionContext.</summary>
    MainWindow CreateMain();
}
