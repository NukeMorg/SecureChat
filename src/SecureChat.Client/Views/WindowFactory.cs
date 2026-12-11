using System;
using System.Collections.Generic;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Core;

namespace SecureChat.Client.Views;

/// <summary>
/// Реализация <see cref="IWindowFactory"/> в слое представления: знает конкретные окна
/// и проставляет владельца (модальные/диалоговые окна центрируются по главному окну).
/// Окна с сетевыми зависимостями (логин, главное, аудит) разрешаются из DI-контейнера;
/// окна с runtime-параметрами (профиль, создание канала) создаются явно с сервисами из контейнера.
/// </summary>
public class WindowFactory : IWindowFactory
{
    private readonly IServiceProvider _services;

    public WindowFactory(IServiceProvider services) => _services = services;

    /// <summary>Окна-диалоги получают главное окно владельцем.</summary>
    private static T Owned<T>(T window) where T : Window
    {
        window.Owner = Application.Current.MainWindow;
        return window;
    }

    public SettingsWindow CreateSettings() => Owned(new SettingsWindow());

    public AuditLogWindow CreateAuditLog() => Owned(_services.GetRequiredService<AuditLogWindow>());

    public ProfileWindow CreateProfile(UserProfileDto profile) => Owned(new ProfileWindow(profile));

    public ChannelCreationWindow CreateChannelCreation(IEnumerable<ContactItem> contacts) =>
        Owned(new ChannelCreationWindow(contacts, _services.GetRequiredService<IDialogService>()));

    public ChannelMembersWindow CreateChannelMembers(ChannelItem channel, int selfUserId, bool isServerAdmin,
        IEnumerable<ContactItem> contacts, Action? onMembershipChanged = null) =>
        Owned(new ChannelMembersWindow(
            channel, selfUserId, isServerAdmin, contacts,
            _services.GetRequiredService<INetworkService>(),
            _services.GetRequiredService<IChannelKeyService>(),
            _services.GetRequiredService<IDialogService>(),
            onMembershipChanged));

    public PasswordDialog CreatePasswordDialog() =>
        Owned(new PasswordDialog(_services.GetRequiredService<IDialogService>()));

    public HelpWindow CreateHelp() => Owned(new HelpWindow());

    // окно входа и новое главное окно не получают владельца:
    // во время смены аккаунта текущее главное окно скрывается и закрывается
    public LoginWindow CreateLogin() => _services.GetRequiredService<LoginWindow>();

    /// <summary>Главное окно: сессия уже в ISessionContext (положена при входе/автологине).</summary>
    public MainWindow CreateMain() => _services.GetRequiredService<MainWindow>();
}
