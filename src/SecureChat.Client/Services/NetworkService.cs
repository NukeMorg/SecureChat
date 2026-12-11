using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using SecureChat.Core;
using Serilog;

namespace SecureChat.Client.Services;

/// <summary>
/// Транспортный слой клиента на SignalR HubConnection.
/// Каждый метод протокола — типизированный вызов хаб-метода; входящие события
/// пробрасываются наружу без изменений, поэтому окна не зависят от транспорта.
/// </summary>
/// <remarks>
/// InvokeAsync потокобезопасен — последовательные вызовы НЕ сериализуются глобальным
/// семафором: передача 10 МБ файла больше не блокирует Ack'и и статусы.
/// </remarks>
public class NetworkService : INetworkService
{
    private HubConnection? _hub;
    private HelloPayload? _lastHello;

    private static readonly ILogger Log = Serilog.Log.ForContext<NetworkService>();

    // события — только push-уведомления сервера; запрос-ответ идёт через typed-методы ниже
    public event Action<IncomingMessagePayload>? OnIncomingMessage;
    public event Action<DeliveryStatusPayload>? OnDeliveryStatus;
    public event Action<UserProfileUpdatedPayload>? OnUserProfileUpdated;
    public event Action<string>? OnError;
    public event Action? OnConnected;
    public event Action? OnDisconnected;
    public event Action<int>? OnUserOnline;
    public event Action<int>? OnUserOffline;
    public event Action<string>? OnBanned;
    public event Action<GroupKeyDeliveryPayload>? OnGroupKeyDelivery;
    public event Action<ChannelKeyRotatedPayload>? OnChannelKeyRotated;
    public event Action<ChannelMemberAddedPayload>? OnChannelMemberAdded;
    public event Action<ChannelMemberRemovedPayload>? OnChannelMemberRemoved;
    public event Action<ChannelMemberRoleChangedPayload>? OnChannelMemberRoleChanged;
    public event Action<ChannelDeletedPayload>? OnChannelDeleted;
    public event Action<IncomingChannelMessagePayload>? OnIncomingChannelMessage;
    public event Action<MessageEditedPayload>? OnMessageEdited;
    public event Action<MessageDeletedPayload>? OnMessageDeleted;

    public bool IsConnected => _hub?.State == HubConnectionState.Connected;

    /// <summary>Адрес сервера, к которому реально выполнено последнее подключение (после fallback).</summary>
    public string ActiveServerUrl { get; private set; } = "";

    // ---------- Подключение ----------

    /// <inheritdoc />
    public async Task ConnectAsync(string serverUrl, string? fallbackUrl = null)
    {
        // fallback не требуется: не задан или приводит к тому же хаб-адресу (Server:Url = localhost в dev)
        bool tryFallback = fallbackUrl != null &&
            !string.Equals(NormalizeHubUrl(serverUrl), NormalizeHubUrl(fallbackUrl!), StringComparison.OrdinalIgnoreCase);

        try
        {
            await ConnectCoreAsync(serverUrl, raiseOnError: !tryFallback);
            return;
        }
        catch (Exception ex)
        {
            if (!tryFallback) throw;
            // провал основного адреса — молча для пользователя, только Warning в лог
            Log.Warning(ex, "Connect to {Url} failed, retrying on fallback {Fallback}", serverUrl, fallbackUrl);
        }

        await ConnectCoreAsync(fallbackUrl!);
    }

    private async Task ConnectCoreAsync(string serverUrl, bool raiseOnError = true)
    {
        if (IsConnected) return;

        Disconnect();
        string hubUrl = NormalizeHubUrl(serverUrl);

        try
        {
            Log.Information("Connecting to {Url}", hubUrl);
            _hub = new HubConnectionBuilder()
                .WithUrl(hubUrl)
                .WithAutomaticReconnect(new[]
                {
                    TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4),
                    TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(30)
                })
                .Build();

            _hub.ServerTimeout = TimeSpan.FromMinutes(2);
            _hub.KeepAliveInterval = TimeSpan.FromSeconds(15);
            _hub.HandshakeTimeout = TimeSpan.FromSeconds(30);

            RegisterHandlers();
            _hub.Reconnected += OnHubReconnected;
            _hub.Closed += OnHubClosed;

            await _hub.StartAsync();
            ActiveServerUrl = serverUrl;
            Log.Information("Connected to {Url}", hubUrl);
            OnConnected?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to connect to {Url}", hubUrl);
            if (raiseOnError)
                OnError?.Invoke($"Ошибка подключения к {hubUrl}: {ex.Message}");
            Disconnect();
            throw;
        }
    }

    public void Disconnect()
    {
        var hub = _hub;
        _hub = null;
        _lastHello = null;
        if (hub == null) return;

        bool wasActive = hub.State != HubConnectionState.Disconnected;
        try
        {
            hub.Closed -= OnHubClosed;
            hub.Reconnected -= OnHubReconnected;
        }
        catch { }

        Log.Information("Disconnecting from server");
        _ = Task.Run(async () => { try { await hub.DisposeAsync(); } catch { } });
        if (wasActive) OnDisconnected?.Invoke();
    }

    // ---------- Хаб-методы: аутентификация (typed invoke) ----------

    public Task<LoginResponsePayload?> LoginAsync(LoginPayload payload) =>
        InvokeWithResultAsync<LoginResponsePayload>("Login", payload);

    public Task<SendEmailCodeResponsePayload?> SendEmailCodeAsync(SendEmailCodePayload payload) =>
        InvokeWithResultAsync<SendEmailCodeResponsePayload>("SendEmailCode", payload);

    public Task<RegisterAccountResponsePayload?> RegisterAccountAsync(RegisterAccountPayload payload) =>
        InvokeWithResultAsync<RegisterAccountResponsePayload>("RegisterAccount", payload);

    public Task<HelloResponsePayload?> HelloAsync(HelloPayload payload)
    {
        _lastHello = payload;
        return InvokeWithResultAsync<HelloResponsePayload>("Hello", payload);
    }

    // ---------- Хаб-методы: чаты и контакты ----------

    public Task SendMessageAsync(SendMessagePayload payload) => InvokeAsync("SendMessage", payload);

    public Task AckAsync(AckPayload payload) => InvokeAsync("Ack", payload);

    public Task<HistoryResponsePayload?> GetHistoryAsync(GetHistoryRequestPayload payload) =>
        InvokeWithResultAsync<HistoryResponsePayload>("GetHistory", payload);

    public Task<ContactListPayload?> GetContactsAsync() =>
        InvokeWithResultAsync<ContactListPayload>("GetContacts", null);

    public Task<PublicKeyResponsePayload?> GetPublicKeyAsync(GetPublicKeyPayload payload) =>
        InvokeWithResultAsync<PublicKeyResponsePayload>("GetPublicKey", payload);

    public Task<UserInfoResponsePayload?> GetUserInfoAsync(GetUserInfoPayload payload) =>
        InvokeWithResultAsync<UserInfoResponsePayload>("GetUserInfo", payload);

    public Task<AddContactResponsePayload?> AddContactAsync(AddContactPayload payload) =>
        InvokeWithResultAsync<AddContactResponsePayload>("AddContact", payload);

    public Task<SimpleStatusPayload?> RemoveContactAsync(RemoveContactPayload payload) =>
        InvokeWithResultAsync("RemoveContact", payload);

    public Task<SimpleStatusPayload?> ClearDirectHistoryAsync(ClearDirectHistoryPayload payload) =>
        InvokeWithResultAsync("ClearDirectHistory", payload);

    public Task UpdateProfileAsync(UpdateProfilePayload payload) => InvokeAsync("UpdateProfile", payload);

    // ---------- Администрирование (request/response через возвращаемое значение) ----------

    public Task<SimpleStatusPayload?> BanUserAsync(BanUserPayload payload) =>
        InvokeWithResultAsync("BanUser", payload);

    public Task<SimpleStatusPayload?> UnbanUserAsync(UnbanUserPayload payload) =>
        InvokeWithResultAsync("UnbanUser", payload);

    public Task<SimpleStatusPayload?> ChangeRoleAsync(ChangeRolePayload payload) =>
        InvokeWithResultAsync("ChangeRole", payload);

    public Task<SimpleStatusPayload?> ChangePasswordAsync(ChangePasswordPayload payload) =>
        InvokeWithResultAsync("ChangePassword", payload);

    // ---------- Профиль: статус и аватар ----------

    public Task<SimpleStatusPayload?> UpdateStatusAsync(UpdateStatusPayload payload) =>
        InvokeWithResultAsync("UpdateStatus", payload);

    public Task<SimpleStatusPayload?> UploadAvatarAsync(UploadAvatarPayload payload) =>
        InvokeWithResultAsync("UploadAvatar", payload);

    public Task<UserProfileDto?> GetUserProfileAsync(GetUserProfilePayload payload) =>
        InvokeWithResultAsync<UserProfileDto>("GetUserProfile", payload);

    public Task<AuditLogResponsePayload?> GetAuditLogAsync(GetAuditLogPayload payload) =>
        InvokeWithResultAsync<AuditLogResponsePayload>("GetAuditLog", payload);

    // ---------- Каналы ----------

    public Task<CreateChannelResponsePayload?> CreateChannelAsync(CreateChannelPayload payload) =>
        InvokeWithResultAsync<CreateChannelResponsePayload>("CreateChannel", payload);

    public Task<ChannelListPayload?> GetChannelsAsync() =>
        InvokeWithResultAsync<ChannelListPayload>("GetChannels", null);

    public Task<ChannelMembersPayload?> GetChannelMembersAsync(JoinChannelPayload payload) =>
        InvokeWithResultAsync<ChannelMembersPayload>("GetChannelMembers", payload);

    public Task<SimpleStatusPayload?> JoinChannelAsync(JoinChannelPayload payload) =>
        InvokeWithResultAsync("JoinChannel", payload);

    public Task<SimpleStatusPayload?> LeaveChannelAsync(JoinChannelPayload payload) =>
        InvokeWithResultAsync("LeaveChannel", payload);

    public Task<SimpleStatusPayload?> ExitChannelAsync(JoinChannelPayload payload) =>
        InvokeWithResultAsync("ExitChannel", payload);

    public Task<SimpleStatusPayload?> DeleteChannelAsync(JoinChannelPayload payload) =>
        InvokeWithResultAsync("DeleteChannel", payload);

    public Task<SimpleStatusPayload?> AddChannelMemberAsync(AddChannelMemberPayload payload) =>
        InvokeWithResultAsync("AddChannelMember", payload);

    public Task<SimpleStatusPayload?> RemoveChannelMemberAsync(RemoveChannelMemberPayload payload) =>
        InvokeWithResultAsync("RemoveChannelMember", payload);

    public Task<SimpleStatusPayload?> SetChannelMemberRoleAsync(SetChannelMemberRolePayload payload) =>
        InvokeWithResultAsync("SetChannelMemberRole", payload);

    public Task SendGroupKeyDeliveryAsync(GroupKeyDeliveryPayload payload) =>
        InvokeAsync("SendGroupKeyDelivery", payload);

    public Task SendChannelKeyRotatedAsync(ChannelKeyRotatedPayload payload) =>
        InvokeAsync("SendChannelKeyRotated", payload);

    public Task SendChannelMessageAsync(SendChannelMessagePayload payload) =>
        InvokeAsync("SendChannelMessage", payload);

    public Task<ChannelHistoryResponsePayload?> GetChannelHistoryAsync(GetChannelHistoryPayload payload) =>
        InvokeWithResultAsync<ChannelHistoryResponsePayload>("GetChannelHistory", payload);

    // ---------- Редактирование и удаление ----------

    public Task<SimpleStatusPayload?> EditMessageAsync(EditMessagePayload payload) =>
        InvokeWithResultAsync("EditMessage", payload);

    public Task<SimpleStatusPayload?> DeleteMessageAsync(DeleteMessagePayload payload) =>
        InvokeWithResultAsync("DeleteMessage", payload);

    // ---------- Публичный ключ ----------

    public Task<SimpleStatusPayload?> UpdatePublicKeyAsync(UpdatePublicKeyPayload payload) =>
        InvokeWithResultAsync("UpdatePublicKey", payload);

    /// <summary>Вызов хаб-метода с ответом-статусом (Admin-операции, смена пароля).</summary>
    private Task<SimpleStatusPayload?> InvokeWithResultAsync(string methodName, object payload) =>
        InvokeWithResultAsync<SimpleStatusPayload>(methodName, payload);

    /// <summary>Вызов хаб-метода с типизированным ответом (payload = null — метод без аргументов).</summary>
    private async Task<TResponse?> InvokeWithResultAsync<TResponse>(string? methodName, object? payload = null)
    {
        var hub = _hub;
        if (hub == null || hub.State != HubConnectionState.Connected || methodName == null)
            return default;

        try
        {
            if (payload == null)
                return await hub.InvokeAsync<TResponse?>(methodName);
            return await hub.InvokeAsync<TResponse?>(methodName, payload);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Send error {Method}", methodName);
            return default;
        }
    }

    /// <summary>Отзыв сессии на сервере (Logout). Сбрасывает сохранённый Hello.</summary>
    public Task<SimpleStatusPayload?> LogoutAsync()
    {
        _lastHello = null;
        return InvokeWithResultAsync<SimpleStatusPayload>("Logout");
    }

    /// <summary>Отключение с опциональным отзывом сессии перед закрытием соединения.</summary>
    public async Task DisconnectAsync(bool logout = false)
    {
        if (logout) await LogoutAsync();
        Disconnect();
    }

    // ---------- Внутреннее ----------

    private async Task InvokeAsync(string methodName, object? payload = null)
    {
        var hub = _hub;
        if (hub == null || hub.State != HubConnectionState.Connected)
        {
            OnError?.Invoke("Нет подключения к серверу");
            return;
        }

        try
        {
            if (payload == null)
                await hub.InvokeAsync(methodName);
            else
                await hub.InvokeAsync(methodName, payload);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Send error {Method}", methodName);
            OnError?.Invoke($"Ошибка отправки: {ex.Message}");
        }
    }

    private void RegisterHandlers()
    {
        var hub = _hub!;
        hub.On<IncomingMessagePayload>("IncomingMessage", p => OnIncomingMessage?.Invoke(p));
        hub.On<DeliveryStatusPayload>("DeliveryStatus", p => OnDeliveryStatus?.Invoke(p));
        hub.On<UserProfileUpdatedPayload>("UserProfileUpdated", p => OnUserProfileUpdated?.Invoke(p));
        hub.On<OnlineStatusPayload>("UserOnline", p => OnUserOnline?.Invoke(p.UserId));
        hub.On<OnlineStatusPayload>("UserOffline", p => OnUserOffline?.Invoke(p.UserId));
        hub.On<SimpleStatusPayload>("Error", p => OnError?.Invoke(p?.Status ?? "UnknownError"));
        hub.On<BannedPayload>("Banned", p => OnBanned?.Invoke(p?.Reason ?? ""));
        hub.On<GroupKeyDeliveryPayload>("GroupKeyDelivery", p => OnGroupKeyDelivery?.Invoke(p));
        hub.On<ChannelKeyRotatedPayload>("ChannelKeyRotated", p => OnChannelKeyRotated?.Invoke(p));
        hub.On<ChannelMemberAddedPayload>("ChannelMemberAdded", p => OnChannelMemberAdded?.Invoke(p));
        hub.On<ChannelMemberRemovedPayload>("ChannelMemberRemoved", p => OnChannelMemberRemoved?.Invoke(p));
        hub.On<ChannelMemberRoleChangedPayload>("ChannelMemberRoleChanged", p => OnChannelMemberRoleChanged?.Invoke(p));
        hub.On<ChannelDeletedPayload>("ChannelDeleted", p => OnChannelDeleted?.Invoke(p));
        hub.On<IncomingChannelMessagePayload>("IncomingChannelMessage", p => OnIncomingChannelMessage?.Invoke(p));
        hub.On<MessageEditedPayload>("MessageEdited", p => OnMessageEdited?.Invoke(p));
        hub.On<MessageDeletedPayload>("MessageDeleted", p => OnMessageDeleted?.Invoke(p));
    }

    private async Task OnHubReconnected(string? connectionId)
    {
        Log.Information("Auto-reconnect completed connectionId={ConnectionId}", connectionId);
        var hub = _hub;
        if (hub != null && _lastHello != null)
        {
            try
            {
                // новое соединение не аутентифицировано — восстанавливаем сессию
                var resp = await hub.InvokeAsync<HelloResponsePayload?>("Hello", _lastHello);
                if (resp?.Status != "Ok")
                {
                    // сессия истекла/отозвана: не автологинимся мёртвым токеном и сообщаем UI
                    // (раньше сервер слал событие Error{UnknownClient}, теперь ответ typed)
                    _lastHello = null;
                    OnError?.Invoke("UnknownClient");
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to restore session after reconnect");
            }
        }
        OnConnected?.Invoke();
    }

    private Task OnHubClosed(Exception? error)
    {
        if (error != null) Log.Warning(error, "Connection closed with error");
        OnDisconnected?.Invoke();
        return Task.CompletedTask;
    }

    internal static string NormalizeHubUrl(string serverUrl)
    {
        string url = serverUrl.Trim();
        if (url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) url = "http://" + url[5..];
        else if (url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[6..];
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;
        return url.TrimEnd('/') + "/hub";
    }
}
