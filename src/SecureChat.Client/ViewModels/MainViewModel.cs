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
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Core;
using SecureChat.Crypto;
using SecureChat.Export;
using Serilog;

namespace SecureChat.Client.ViewModels;

/// <summary>
/// ViewModel главного окна: состояние списка чатов и сообщений, пагинация истории,
/// отправка/приём E2E-сообщений (RSA + AES-GCM), групповая криптография каналов
/// (Sender Keys + ротация GroupKey), reply/edit/delete, поиск, администрирование,
/// профиль и экспорт. Представление держит только печать, диалоги файлов и фокус.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MainViewModel>();

    // ----- Состояние чатов -----
    private readonly ObservableCollection<ContactItem> _contacts = new();
    private readonly Dictionary<int, ObservableCollection<DialogMessage>> _allDialogs = new();
    private ICollectionView _contactsView = null!;

    private readonly ObservableCollection<ChannelItem> _channels = new();
    private readonly Dictionary<string, ObservableCollection<DialogMessage>> _allChannelMessages = new();
    private readonly Dictionary<string, Dictionary<int, string>> _channelMemberNames = new();
    private readonly HashSet<string> _loadedChannelIds = new();
    private readonly Dictionary<int, bool> _directHasMore = new();
    private readonly Dictionary<int, string> _oldestDirectTimestamp = new();
    private readonly Dictionary<string, bool> _channelHasMore = new();
    private readonly Dictionary<string, string> _oldestChannelTimestamp = new();

    private readonly INetworkService _network;
    private readonly CryptoService _crypto;
    private readonly DialogManager _dialogManager;
    private readonly FileTransferManager _fileTransfer;
    private readonly ChannelCrypto _channelCrypto;
    private readonly IContactPublicKeyService _publicKeys;
    private readonly IChannelKeyService _channelKeys;
    private readonly IDirectMessageService _direct;
    private readonly IConfigService _config;
    private readonly ISessionContext _sessionContext;
    private readonly IDialogService _dialogs;
    private readonly IWindowFactory _windows;

    // Отписки от сетевых событий (смена аккаунта/закрытие окна)
    private readonly List<Action> _networkUnsubscribers = new();
    private bool _isSwitchedOut;

    // ----- Сессия (заполняется из ISessionContext при входе) -----
    private readonly UserSession _session;
    private readonly int _clientId;
    private readonly string _username;
    private string _userName;
    private readonly string _token;
    private readonly string _serverAddress;
    private readonly string _publicKeyPem;
    private readonly string _privateKeyPem;
    private string _role;

    private int _currentContactId = -1;

    // Reply: цель ответа — применяется к текущему диалогу/каналу
    private string? _replyToMessageId;

    // Edit: редактируемое сообщение (только Direct, окно 15 минут на сервере)
    private string? _editingMessageId;

    /// <summary>Канал, ротация которого уже выполнена вручную (чтобы не сработать дважды на то же событие).</summary>
    private string? _rotationDoneForRemovedEvent;

    // Поиск по выбранному чату
    private List<DialogMessage> _chatSearchMatches = new();
    private int _chatSearchIndex = -1;

    // ----- Привязываемое состояние UI -----
    [ObservableProperty] private string _title = "SecureChat Enterprise";
    [ObservableProperty] private string _headerUserText = "";
    [ObservableProperty] private Brush _connectionBrush = new SolidColorBrush(Colors.Gray);
    [ObservableProperty] private bool _isAdminVisible;

    // ----- Права на выбранный чат (канал-группа / канал-трансляция) -----
    /// <summary>Управление участниками выбранного канала (владелец/админ канала или серверный Admin).</summary>
    [ObservableProperty] private bool _canManageSelectedChannel;
    /// <summary>Назначение/снятие админов выбранного канала (владелец или серверный Admin).</summary>
    [ObservableProperty] private bool _canAppointAdmins;
    /// <summary>Можно ли писать в выбранный чат (в канале-трансляции — только владельцу и админам).</summary>
    [ObservableProperty] private bool _canPostToSelected = true;
    /// <summary>Выбранный чат — канал-трансляция без права публикации (показ подсказки вместо поля ввода).</summary>
    [ObservableProperty] private bool _isChannelReadOnly;
    /// <summary>Выбран канал или группа (для отображения пункта управления участниками).</summary>
    [ObservableProperty] private bool _isChannelSelected;

    /// <summary>Единый список чатов (Telegram-style): контакты + каналы.</summary>
    [ObservableProperty] private CompositeCollection _chatList = new();

    [ObservableProperty] private ObservableCollection<DialogMessage>? _currentMessages;
    [ObservableProperty] private object? _selectedChat;
    [ObservableProperty] private object? _selectedMessage;

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private string _messageText = "";

    [ObservableProperty] private bool _isReplyBarVisible;
    [ObservableProperty] private string _replyBarText = "";
    [ObservableProperty] private bool _isLoadMoreVisible;
    [ObservableProperty] private bool _isChatSearchVisible;
    [ObservableProperty] private string _chatSearchQuery = "";
    [ObservableProperty] private string _chatSearchCount = "";

    /// <summary>Имя текущего пользователя (для печати в представлении).</summary>
    public string UserName => _userName;

    // События для представления: фокус поля ввода и прокрутка к найденному сообщению
    public event EventHandler? FocusMessageRequested;
    public event EventHandler? FocusSearchRequested;
    public event EventHandler<DialogMessage>? ScrollToMessageRequested;

    public MainViewModel(UserSession session, INetworkService network, IConfigService config,
        ISessionContext sessionContext, IDialogService dialogs, IWindowFactory windows, CryptoService crypto,
        DialogManager dialogManager, FileTransferManager fileTransfer, ChannelCrypto channelCrypto,
        IContactPublicKeyService publicKeys, IChannelKeyService channelKeys, IDirectMessageService direct)
    {
        _session = session;
        _clientId = session.UserId;
        _username = session.Username;
        _userName = session.DisplayName;
        _token = session.Token;
        _serverAddress = session.ServerUrl;
        _publicKeyPem = session.PublicKeyPem;
        _privateKeyPem = session.PrivateKeyPem;
        _role = session.Role;
        _network = network;
        _config = config;
        _sessionContext = sessionContext;
        _dialogs = dialogs;
        _windows = windows;
        _crypto = crypto;
        _dialogManager = dialogManager;
        _fileTransfer = fileTransfer;
        _channelCrypto = channelCrypto;
        _publicKeys = publicKeys;
        _channelKeys = channelKeys;
        _direct = direct;

        InitChatList();
        SubscribeNetworkEvents();
        UpdateTitleAndStatus();
        Log.Information("MainWindow opened userId={UserId}", _clientId);
    }

    /// <summary>Первая загрузка после показа окна: контакты и каналы.</summary>
    public async Task InitializeAsync()
    {
        var contacts = await _network.GetContactsAsync();
        if (contacts != null) ApplyContactList(contacts);
        await RefreshChannelsAsync();
    }

    /// <summary>
    /// Отписка от сетевых событий: обязательна при смене аккаунта — иначе «старый»
    /// ViewModel продолжит получать события и мутировать UI скрытого окна.
    /// </summary>
    public void Detach()
    {
        foreach (var unsubscribe in _networkUnsubscribers)
        {
            try { unsubscribe(); } catch { }
        }
        _networkUnsubscribers.Clear();
    }

    public async Task OnWindowClosingAsync()
    {
        Log.Information("Closing MainWindow userId={UserId}", _clientId);
        Detach();
        // При смене аккаунта/пароля старое окно закрывается уже ПОСЛЕ входа в новую сессию:
        // закрытие не должно рвать и разлогинивать новое подключение в синглтоне INetworkService.
        if (_isSwitchedOut || !_network.IsConnected) return;
        // «Запомнить меня»: сессия сохраняется — автологин по сохранённому JWT
        // при следующем запуске (Hello-рукопожатие). Без него — отзыв сессии на сервере.
        bool rememberMe = _config.ReadSavedCredentials()?.RememberMe == true;
        await _network.DisconnectAsync(logout: !rememberMe);
    }

    // ---------- Инициализация списка чатов и подписки на сеть ----------

    private void InitChatList()
    {
        _contactsView = CollectionViewSource.GetDefaultView(_contacts);
        // единый список чатов (Telegram-style): контакты и каналы в одном ListBox
        ChatList = new CompositeCollection
        {
            new CollectionContainer { Collection = _contactsView },
            new CollectionContainer { Collection = _channels }
        };
    }

    /// <summary>Подписка на события сети с сохранением отписок (см. <see cref="Detach"/>).</summary>
    private void SubscribeNetworkEvents()
    {
        void Sub(Action subscribe, Action unsubscribe)
        {
            subscribe();
            _networkUnsubscribers.Add(unsubscribe);
        }

        Sub(() => _network.OnIncomingMessage += OnIncomingMessage,
            () => _network.OnIncomingMessage -= OnIncomingMessage);
        Sub(() => _network.OnDeliveryStatus += OnDeliveryStatus,
            () => _network.OnDeliveryStatus -= OnDeliveryStatus);
        Sub(() => _network.OnGroupKeyDelivery += OnGroupKeyDelivery,
            () => _network.OnGroupKeyDelivery -= OnGroupKeyDelivery);
        Sub(() => _network.OnIncomingChannelMessage += OnIncomingChannelMessage,
            () => _network.OnIncomingChannelMessage -= OnIncomingChannelMessage);
        Sub(() => _network.OnMessageEdited += OnMessageEdited,
            () => _network.OnMessageEdited -= OnMessageEdited);
        Sub(() => _network.OnMessageDeleted += OnMessageDeleted,
            () => _network.OnMessageDeleted -= OnMessageDeleted);
        Sub(() => _network.OnUserProfileUpdated += OnUserProfileUpdated,
            () => _network.OnUserProfileUpdated -= OnUserProfileUpdated);

        Action onConnected = () => RunOnUi(async () =>
        {
            UpdateConnectionStatus(true);
            var contacts = await _network.GetContactsAsync();
            if (contacts != null) ApplyContactList(contacts);
            await RefreshChannelsAsync();
        });
        Sub(() => _network.OnConnected += onConnected, () => _network.OnConnected -= onConnected);

        Action onDisconnected = () => RunOnUi(() => UpdateConnectionStatus(false));
        Sub(() => _network.OnDisconnected += onDisconnected, () => _network.OnDisconnected -= onDisconnected);

        Action<string> onError = err =>
        {
            Log.Error("Network error: {Error}", err);
            RunOnUi(() => _dialogs.ShowError(ChatTexts.MapErrorText(err)));
        };
        Sub(() => _network.OnError += onError, () => _network.OnError -= onError);

        Action<string> onBanned = reason => RunOnUi(() => _ = OnBannedAsync(reason));
        Sub(() => _network.OnBanned += onBanned, () => _network.OnBanned -= onBanned);

        Action<ChannelKeyRotatedPayload> onKeyRotated =
            _ => RunOnUi(() => { /* состояние сбросится при доставке нового ключа */ });
        Sub(() => _network.OnChannelKeyRotated += onKeyRotated,
            () => _network.OnChannelKeyRotated -= onKeyRotated);

        Action<ChannelMemberAddedPayload> onMemberAdded = p => RunOnUi(() =>
        {
            InvalidateChannelMembersCache(p.ChannelId);
            _ = RefreshChannelsAsync();
        });
        Sub(() => _network.OnChannelMemberAdded += onMemberAdded,
            () => _network.OnChannelMemberAdded -= onMemberAdded);

        Action<ChannelMemberRemovedPayload> onMemberRemoved =
            p => RunOnUi(() => _ = OnChannelMemberRemovedAsync(p));
        Sub(() => _network.OnChannelMemberRemoved += onMemberRemoved,
            () => _network.OnChannelMemberRemoved -= onMemberRemoved);

        Action<ChannelMemberRoleChangedPayload> onRoleChanged =
            p => RunOnUi(() => OnChannelMemberRoleChanged(p));
        Sub(() => _network.OnChannelMemberRoleChanged += onRoleChanged,
            () => _network.OnChannelMemberRoleChanged -= onRoleChanged);

        Action<ChannelDeletedPayload> onChannelDeleted =
            p => RunOnUi(() => RemoveChannelLocally(p.ChannelId));
        Sub(() => _network.OnChannelDeleted += onChannelDeleted,
            () => _network.OnChannelDeleted -= onChannelDeleted);

        Action<int> onUserOnline = userId =>
        {
            RunOnUi(() =>
            {
                var contact = _contacts.FirstOrDefault(c => c.Id == userId);
                if (contact != null) contact.IsOnline = true;
            });
        };
        Sub(() => _network.OnUserOnline += onUserOnline, () => _network.OnUserOnline -= onUserOnline);

        Action<int> onUserOffline = userId =>
        {
            RunOnUi(() =>
            {
                var contact = _contacts.FirstOrDefault(c => c.Id == userId);
                if (contact != null) contact.IsOnline = false;
            });
        };
        Sub(() => _network.OnUserOffline += onUserOffline, () => _network.OnUserOffline -= onUserOffline);
    }

    /// <summary>События сети приходят из фоновых потоков — marshalling на поток UI.</summary>
    private static void RunOnUi(Action action) =>
        Application.Current.Dispatcher.Invoke(action);

    // Нейтральные тексты ошибок/глифы/размеры — в ChatTexts (единый источник формулировок).

    // ---------- Заголовок, статус подключения, роли ----------

    private string FormatUserHeader() =>
        string.IsNullOrWhiteSpace(_username) ? _userName : $"{_userName} (@{_username})";

    private void UpdateTitleAndStatus()
    {
        string label = FormatUserHeader();
        Title = $"SecureChat Enterprise - {label}";
        HeaderUserText = label;
        ConnectionBrush = _network.IsConnected ? new SolidColorBrush(Colors.LimeGreen) : new SolidColorBrush(Colors.Gray);
        IsAdminVisible = _role == "Admin";
    }

    private void UpdateConnectionStatus(bool connected)
    {
        string label = FormatUserHeader();
        ConnectionBrush = connected ? new SolidColorBrush(Colors.LimeGreen) : new SolidColorBrush(Colors.Gray);
        HeaderUserText = connected ? label : $"{label} (отключено)";
    }

    // ---------- Тема и имя пользователя ----------

    [RelayCommand]
    private void ToggleTheme()
    {
        string newTheme = App.CurrentTheme == "Dark" ? "Light" : "Dark";
        App.ApplyTheme(newTheme);
        Log.Information("Theme changed to {Theme}", newTheme);
    }

    [RelayCommand]
    private async Task ChangeNameAsync()
    {
        string? newName = _dialogs.Prompt("Отображаемое имя", _userName);
        if (newName == null) return;
        string trimmed = newName.Trim();
        if (!Validators.IsValidDisplayName(trimmed))
        {
            _dialogs.ShowError("Отображаемое имя должно содержать от 1 до 100 символов без управляющих символов.", "Ошибка");
            return;
        }
        if (trimmed != _userName)
        {
            _userName = trimmed;
            _session.DisplayName = _userName; // сессия и ViewModel — согласованно
            UpdateTitleAndStatus();
            await _network.UpdateProfileAsync(new UpdateProfilePayload { DisplayName = _userName });
            Log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} newName={NewName}",
                "ProfileUpdate", _clientId, _userName);
        }
    }

    // ---------- Действия по ПКМ: личный чат и канал/группа ----------

    [RelayCommand]
    private async Task ClearContactHistoryAsync()
    {
        if (SelectedChat is not ContactItem contact) return;
        if (!_dialogs.ConfirmWarning(
            $"Очистить историю переписки с {contact.Name} ({contact.UsernameTag})?\nКонтакт останется в списке, сообщения будут удалены.",
            "Очистить историю"))
            return;

        var resp = await _network.ClearDirectHistoryAsync(new ClearDirectHistoryPayload { ContactId = contact.Id });
        if (resp?.Status != "Ok")
        {
            _dialogs.ShowError($"Не удалось очистить историю: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
            return;
        }

        if (_allDialogs.TryGetValue(contact.Id, out var col))
            col.Clear();
        _directHasMore.Remove(contact.Id);
        _oldestDirectTimestamp.Remove(contact.Id);
        if (_currentContactId == contact.Id)
            IsLoadMoreVisible = false;
    }

    [RelayCommand]
    private async Task RemoveContactOnlyAsync()
    {
        if (SelectedChat is not ContactItem contact) return;
        if (!_dialogs.Confirm($"Удалить {contact.Name} ({contact.UsernameTag}) из списка контактов?", "Удалить из контактов"))
            return;

        var resp = await _network.RemoveContactAsync(new RemoveContactPayload { ContactId = contact.Id, DeleteHistory = false });
        if (resp?.Status != "Ok")
        {
            _dialogs.ShowError($"Не удалось удалить контакт: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
            return;
        }
        RemoveContactLocally(contact.Id, clearMessages: false);
    }

    // ---------- Выход и удаление чата / канала / группы (ПКМ по списку) ----------

    [RelayCommand]
    private async Task ExitChatAsync()
    {
        if (SelectedChat is ContactItem contact)
        {
            if (!_dialogs.Confirm($"Выйти из чата с {contact.Name} ({contact.UsernameTag})?\nКонтакт будет убран из списка.", "Выйти"))
                return;

            var resp = await _network.RemoveContactAsync(new RemoveContactPayload { ContactId = contact.Id, DeleteHistory = false });
            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось выйти из чата: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
                return;
            }
            RemoveContactLocally(contact.Id, clearMessages: false);
            return;
        }

        if (SelectedChat is ChannelItem channel)
        {
            string kind = channel.IsBroadcast ? "канала" : "группы";
            if (!_dialogs.Confirm($"Выйти из {kind} «{channel.Name}»?", "Выйти"))
                return;

            var resp = await _network.ExitChannelAsync(new JoinChannelPayload { ChannelId = channel.Id });
            if (resp?.Status == "CannotRemoveOwner")
            {
                _dialogs.ShowWarning("Владелец не может выйти без удаления. Используйте пункт «Выйти и удалить».", "Выйти");
                return;
            }
            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось выйти: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
                return;
            }
            RemoveChannelLocally(channel.Id);
        }
    }

    [RelayCommand]
    private async Task ExitAndDeleteChatAsync()
    {
        if (SelectedChat is ContactItem contact)
        {
            if (!_dialogs.ConfirmWarning(
                $"Выйти из чата с {contact.Name} ({contact.UsernameTag}) и удалить переписку?\nИстория сообщений будет удалена безвозвратно.",
                "Выйти и удалить"))
                return;

            var resp = await _network.RemoveContactAsync(new RemoveContactPayload { ContactId = contact.Id, DeleteHistory = true });
            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось удалить чат: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
                return;
            }
            RemoveContactLocally(contact.Id, clearMessages: true);
            return;
        }

        if (SelectedChat is ChannelItem channel)
        {
            string kind = channel.IsBroadcast ? "канал" : "группу";
            bool canDeleteForAll = channel.IsOwner || _role == "Admin";
            string prompt = canDeleteForAll
                ? $"Выйти и полностью удалить {kind} «{channel.Name}» для всех участников?"
                : $"Выйти из {(channel.IsBroadcast ? "канала" : "группы")} «{channel.Name}» и удалить локальную историю?";

            if (!_dialogs.ConfirmWarning(prompt, "Выйти и удалить"))
                return;

            var resp = canDeleteForAll
                ? await _network.DeleteChannelAsync(new JoinChannelPayload { ChannelId = channel.Id })
                : await _network.ExitChannelAsync(new JoinChannelPayload { ChannelId = channel.Id });

            if (resp?.Status != "Ok")
            {
                _dialogs.ShowError($"Не удалось выполнить операцию: {ChatTexts.MapChannelError(resp?.Status)}", "Ошибка");
                return;
            }
            RemoveChannelLocally(channel.Id);
        }
    }

    private void RemoveContactLocally(int contactId, bool clearMessages)
    {
        var contact = _contacts.FirstOrDefault(c => c.Id == contactId);
        if (contact != null) _contacts.Remove(contact);
        if (clearMessages)
        {
            _allDialogs.Remove(contactId);
            _directHasMore.Remove(contactId);
            _oldestDirectTimestamp.Remove(contactId);
        }
        if (_currentContactId == contactId)
        {
            _currentContactId = -1;
            CurrentMessages = null;
            SelectedChat = null;
            IsLoadMoreVisible = false;
            UpdateChannelPermissions();
        }
    }

    private void RemoveChannelLocally(string channelId)
    {
        var channel = _channels.FirstOrDefault(c => c.Id == channelId);
        bool wasSelected = SelectedChat is ChannelItem selected && selected.Id == channelId;
        if (channel != null) _channels.Remove(channel);
        _allChannelMessages.Remove(channelId);
        _channelMemberNames.Remove(channelId);
        _loadedChannelIds.Remove(channelId);
        _channelHasMore.Remove(channelId);
        _oldestChannelTimestamp.Remove(channelId);
        if (wasSelected)
        {
            SelectedChat = null;
            CurrentMessages = null;
            IsLoadMoreVisible = false;
            UpdateChannelPermissions();
        }
    }
}
