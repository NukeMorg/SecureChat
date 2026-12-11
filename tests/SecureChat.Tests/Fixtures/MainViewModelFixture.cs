using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Data;
using SecureChat.Client;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Client.Views;
using SecureChat.Client.ViewModels;
using SecureChat.Core;
using SecureChat.Crypto;

namespace SecureChat.Tests;

/// <summary>Заглушка IConfigService: тесты не читают и не пишут %AppData%\SecureChat\config.json.</summary>
internal sealed class StubConfigService : IConfigService
{
    public string ServerUrl => "http://localhost:9000";
    public SavedCredentials? ReadSavedCredentials() => null;
    public void SaveSession(AutoLoginSession session, bool rememberMe, string? login) { }
    public void ClearAutoLoginState() { }
    public AutoLoginSession? ReadAutoLoginConfig() => null;
    public AutoLoginSession? TryAutoLoginBlocking(AutoLoginSession saved, int timeoutMs) => null;
}

/// <summary>Диалоги без UI: вызовы не блокируют тест, предупреждения запоминаются.</summary>
internal sealed class StubDialogService : IDialogService
{
    public List<string> Warnings { get; } = new();

    public void ShowInfo(string message, string title = "Информация") { }
    public void ShowWarning(string message, string title = "Внимание") => Warnings.Add(message);
    public void ShowError(string message, string title = "Ошибка") { }
    public bool Confirm(string message, string title = "Подтверждение") => true;
    public bool ConfirmWarning(string message, string title = "Подтверждение") => true;
    public string? Prompt(string label, string defaultText = "") => null;
    public string? PickFile(string title, string filter) => null;
    public string? PickSaveFile(string title, string filter, string fileName) => null;
}

/// <summary>Заглушка IWindowFactory: в тестовых сценариях диалоговые окна не создаются.</summary>
internal sealed class StubWindowFactory : IWindowFactory
{
    private static T Never<T>() where T : Window =>
        throw new NotSupportedException($"Окно {typeof(T).Name} в этом сценарии не создаётся");

    public SettingsWindow CreateSettings() => Never<SettingsWindow>();
    public AuditLogWindow CreateAuditLog() => Never<AuditLogWindow>();
    public ProfileWindow CreateProfile(UserProfileDto profile) => Never<ProfileWindow>();
    public ChannelCreationWindow CreateChannelCreation(IEnumerable<ContactItem> contacts) => Never<ChannelCreationWindow>();
    public ChannelMembersWindow CreateChannelMembers(ChannelItem channel, int selfUserId, bool isServerAdmin,
        IEnumerable<ContactItem> contacts, Action? onMembershipChanged = null) => Never<ChannelMembersWindow>();
    public PasswordDialog CreatePasswordDialog() => Never<PasswordDialog>();
    public HelpWindow CreateHelp() => Never<HelpWindow>();
    public LoginWindow CreateLogin() => Never<LoginWindow>();
    public MainWindow CreateMain() => Never<MainWindow>();
}

/// <summary>
/// Сборка <see cref="MainViewModel"/> на фейковом транспорте: реальные сервисы криптографии
/// (Direct и каналы), заглушки конфига/диалогов/окон. Создавать и использовать только на
/// UI-потоке (<see cref="WpfTestHost"/>) — ViewModel строит CollectionView по списку контактов.
/// Список каналов на «сервере» — <see cref="ChannelsResponse"/>; события SignalR поднимаются
/// через Simulate* фейка после правки ответа (как в реальном порядке: сервер сохранил → разослал).
/// </summary>
internal sealed class MainViewModelFixture
{
    public const int SelfId = 7;

    public FakeNetworkService Network { get; } = new();
    public SessionContext Sessions { get; } = new();
    public StubDialogService Dialogs { get; } = new();
    public MainViewModel ViewModel { get; }

    public ChannelListPayload ChannelsResponse
    {
        get => Network.ChannelsResponse!;
        set => Network.ChannelsResponse = value;
    }

    public MainViewModelFixture(IEnumerable<ChannelDto> channels, string role = "Employee")
    {
        Network.ChannelsResponse = new ChannelListPayload { Channels = channels.ToList() };

        var crypto = new CryptoService();
        var (pub, priv) = crypto.GenerateRsaKeyPair();
        var session = new UserSession(SelfId, "self_user", "Self", "token", "http://localhost:9000", pub, priv, role);
        Sessions.Set(session);
        var channelCrypto = new ChannelCrypto();
        var dialogManager = new DialogManager(crypto);
        var publicKeys = new ContactPublicKeyService(Network);

        ViewModel = new MainViewModel(
            session, Network, new StubConfigService(), Sessions, Dialogs, new StubWindowFactory(),
            crypto, dialogManager, new FileTransferManager(crypto, Network), channelCrypto,
            publicKeys,
            new ChannelKeyService(Network, crypto, channelCrypto, publicKeys, Sessions),
            new DirectMessageService(Network, crypto, dialogManager, publicKeys, Sessions));
    }

    /// <summary>Элемент списка каналов по Id (единый список ChatList индексируется «плоско»).</summary>
    public ChannelItem Channel(string id) =>
        Items().OfType<ChannelItem>().SingleOrDefault(c => c.Id == id)
        ?? throw new InvalidOperationException(
            $"Канал {id} не найден; ChatList.Count={ViewModel.ChatList.Count}; items=[{string.Join(", ", Items().Select(i => i switch
            {
                ChannelItem ch => ch.Id,
                ContactItem ct => $"contact:{ct.Id}",
                _ => i?.GetType().Name ?? "null"
            }))}]; channelsResponse={Network.ChannelsResponse?.Channels.Count.ToString() ?? "null"}");

    /// <summary>Каналы в том порядке, в каком они идут в едином списке чатов.</summary>
    public IReadOnlyList<string> ChannelIds() =>
        Items().OfType<ChannelItem>().Select(c => c.Id).ToList();

    /// <summary>
    /// Элементы единого списка чатов «плоско»: CompositeCollection индексируется контейнерами
    /// (CollectionContainer), поэтому вложенные коллекции разворачиваются явно.
    /// </summary>
    private List<object> Items()
    {
        var items = new List<object>();
        foreach (var entry in ViewModel.ChatList)
        {
            switch (entry)
            {
                case CollectionContainer { Collection: System.Collections.IEnumerable enumerable }:
                    items.AddRange(enumerable.Cast<object>());
                    break;
                case CollectionContainer:
                    break;
                default:
                    items.Add(entry);
                    break;
            }
        }
        return items;
    }
}
