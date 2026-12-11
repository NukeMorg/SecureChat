using SecureChat.Client.Services;
using SecureChat.Core;

namespace SecureChat.Tests;

/// <summary>
/// Фейк транспорта для тестов клиентских сервисов: push-события поднимаются вручную
/// (Simulate*), исходящие payload'и собираются в списки, запрос-ответ — typed invokes,
/// ответы задаются словарями/делегатами. Неиспользуемые хаб-методы — нейтральные заглушки.
///
/// Осознанные расхождения с реальным NetworkService (тестам их надо учитывать):
/// 1) события поднимаются синхронно в тестовом потоке, а не из потоков SignalR —
///    маршалинг в UI-поток (RunOnUi) фейком не проверяется;
/// 2) ошибки «нет подключения» / транспорта не имитируются автоматически —
///    включаются тестом через <see cref="SimulatedConnected"/> = false;
/// 3) SendEmailCodeAsync всегда «Ok», RegisterAccountAsync/LoginAsync — null.
/// </summary>
public sealed class FakeNetworkService : INetworkService
{
    // ---------- Тестовые крючки ----------

    /// <summary>Публичные ключи, которыми фейк отвечает на GetPublicKeyAsync (отсутствует → NotFound).</summary>
    public Dictionary<int, string> PublicKeys { get; } = new();

    public List<GetPublicKeyPayload> PublicKeyRequests { get; } = new();

    /// <summary>Ответ на GetChannelMembersAsync (null — участник недоступен).</summary>
    public ChannelMembersPayload? ChannelMembersResponse { get; set; }

    /// <summary>Ответ на GetChannelsAsync (null — сервер не ответил).</summary>
    public ChannelListPayload? ChannelsResponse { get; set; }

    public List<GroupKeyDeliveryPayload> SentGroupKeyDeliveries { get; } = new();
    public List<ChannelKeyRotatedPayload> SentKeyRotations { get; } = new();
    public List<SendMessagePayload> SentMessages { get; } = new();

    // ---------- Push-события сервера ----------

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

    /// <summary>Имитация push-сообщения от сервера (для будущих тестов потоков приёма).</summary>
    public void SimulateIncomingMessage(IncomingMessagePayload payload) => OnIncomingMessage?.Invoke(payload);

    /// <summary>Имитация состояния подключения: false воспроизводит ветки «нет подключения».</summary>
    public bool SimulatedConnected { get; set; } = true;

    // ---------- Крючки имитации push-событий сервера ----------
    // Каждое событие интерфейса можно поднять из теста — ветки входящих push'ей
    // (доставка, редактирование, роли участников, бан) становятся тестируемыми.

    public void SimulateIncomingChannelMessage(IncomingChannelMessagePayload payload) => OnIncomingChannelMessage?.Invoke(payload);
    public void SimulateDeliveryStatus(DeliveryStatusPayload payload) => OnDeliveryStatus?.Invoke(payload);
    public void SimulateUserProfileUpdated(UserProfileUpdatedPayload payload) => OnUserProfileUpdated?.Invoke(payload);
    public void SimulateUserOnline(int userId) => OnUserOnline?.Invoke(userId);
    public void SimulateUserOffline(int userId) => OnUserOffline?.Invoke(userId);
    public void SimulateError(string error) => OnError?.Invoke(error);
    public void SimulateConnected() => OnConnected?.Invoke();
    public void SimulateDisconnected() => OnDisconnected?.Invoke();
    public void SimulateBanned(string reason) => OnBanned?.Invoke(reason);
    public void SimulateGroupKeyDelivery(GroupKeyDeliveryPayload payload) => OnGroupKeyDelivery?.Invoke(payload);
    public void SimulateChannelKeyRotated(ChannelKeyRotatedPayload payload) => OnChannelKeyRotated?.Invoke(payload);
    public void SimulateChannelMemberAdded(ChannelMemberAddedPayload payload) => OnChannelMemberAdded?.Invoke(payload);
    public void SimulateChannelMemberRemoved(ChannelMemberRemovedPayload payload) => OnChannelMemberRemoved?.Invoke(payload);
    public void SimulateChannelMemberRoleChanged(ChannelMemberRoleChangedPayload payload) => OnChannelMemberRoleChanged?.Invoke(payload);
    public void SimulateChannelDeleted(ChannelDeletedPayload payload) => OnChannelDeleted?.Invoke(payload);
    public void SimulateMessageEdited(MessageEditedPayload payload) => OnMessageEdited?.Invoke(payload);
    public void SimulateMessageDeleted(MessageDeletedPayload payload) => OnMessageDeleted?.Invoke(payload);

    // ---------- Подключение ----------

    public bool IsConnected => SimulatedConnected;

    public string ActiveServerUrl { get; private set; } = "";

    public Task ConnectAsync(string serverUrl, string? fallbackUrl = null)
    {
        ActiveServerUrl = serverUrl;
        return Task.CompletedTask;
    }
    public void Disconnect() { }
    public Task DisconnectAsync(bool logout = false) => Task.CompletedTask;

    // ---------- Аутентификация (typed invoke) ----------

    public Task<LoginResponsePayload?> LoginAsync(LoginPayload payload) => Task.FromResult<LoginResponsePayload?>(null);
    public Task<SendEmailCodeResponsePayload?> SendEmailCodeAsync(SendEmailCodePayload payload) =>
        Task.FromResult<SendEmailCodeResponsePayload?>(new SendEmailCodeResponsePayload { Status = "Ok" });
    public Task<RegisterAccountResponsePayload?> RegisterAccountAsync(RegisterAccountPayload payload) =>
        Task.FromResult<RegisterAccountResponsePayload?>(null);
    public Task<HelloResponsePayload?> HelloAsync(HelloPayload payload) => Task.FromResult<HelloResponsePayload?>(null);
    public Task<SimpleStatusPayload?> LogoutAsync() => Task.FromResult<SimpleStatusPayload?>(null);

    // ---------- Чаты и контакты ----------

    public Task SendMessageAsync(SendMessagePayload payload)
    {
        SentMessages.Add(payload);
        return Task.CompletedTask;
    }

    public Task AckAsync(AckPayload payload) => Task.CompletedTask;
    public Task<HistoryResponsePayload?> GetHistoryAsync(GetHistoryRequestPayload payload) =>
        Task.FromResult<HistoryResponsePayload?>(null);
    public Task<ContactListPayload?> GetContactsAsync() => Task.FromResult<ContactListPayload?>(null);

    public Task<PublicKeyResponsePayload?> GetPublicKeyAsync(GetPublicKeyPayload payload)
    {
        PublicKeyRequests.Add(payload);
        if (!PublicKeys.TryGetValue(payload.TargetId, out var key))
            return Task.FromResult<PublicKeyResponsePayload?>(
                new PublicKeyResponsePayload { Status = "NotFound", TargetId = payload.TargetId, PublicKey = "" });

        return Task.FromResult<PublicKeyResponsePayload?>(new PublicKeyResponsePayload
        { Status = "Ok", TargetId = payload.TargetId, PublicKey = key });
    }

    public Task<UserInfoResponsePayload?> GetUserInfoAsync(GetUserInfoPayload payload) =>
        Task.FromResult<UserInfoResponsePayload?>(null);
    public Task<AddContactResponsePayload?> AddContactAsync(AddContactPayload payload) =>
        Task.FromResult<AddContactResponsePayload?>(null);
    public Task<SimpleStatusPayload?> RemoveContactAsync(RemoveContactPayload payload) =>
        Task.FromResult<SimpleStatusPayload?>(new SimpleStatusPayload { Status = "Ok" });
    public Task<SimpleStatusPayload?> ClearDirectHistoryAsync(ClearDirectHistoryPayload payload) =>
        Task.FromResult<SimpleStatusPayload?>(new SimpleStatusPayload { Status = "Ok" });
    public Task UpdateProfileAsync(UpdateProfilePayload payload) => Task.CompletedTask;

    // ---------- Администрирование и профиль ----------

    public Task<SimpleStatusPayload?> BanUserAsync(BanUserPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> UnbanUserAsync(UnbanUserPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> ChangeRoleAsync(ChangeRolePayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> ChangePasswordAsync(ChangePasswordPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> UpdateStatusAsync(UpdateStatusPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> UploadAvatarAsync(UploadAvatarPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<UserProfileDto?> GetUserProfileAsync(GetUserProfilePayload payload) => Task.FromResult<UserProfileDto?>(null);
    public Task<AuditLogResponsePayload?> GetAuditLogAsync(GetAuditLogPayload payload) => Task.FromResult<AuditLogResponsePayload?>(null);
    public Task<SimpleStatusPayload?> UpdatePublicKeyAsync(UpdatePublicKeyPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);

    // ---------- Каналы ----------

    public Task<CreateChannelResponsePayload?> CreateChannelAsync(CreateChannelPayload payload) =>
        Task.FromResult<CreateChannelResponsePayload?>(null);
    public Task<ChannelListPayload?> GetChannelsAsync() => Task.FromResult(ChannelsResponse);

    public Task<ChannelMembersPayload?> GetChannelMembersAsync(JoinChannelPayload payload) =>
        Task.FromResult(ChannelMembersResponse);

    public Task<SimpleStatusPayload?> JoinChannelAsync(JoinChannelPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> LeaveChannelAsync(JoinChannelPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> ExitChannelAsync(JoinChannelPayload payload) =>
        Task.FromResult<SimpleStatusPayload?>(new SimpleStatusPayload { Status = "Ok" });
    public Task<SimpleStatusPayload?> DeleteChannelAsync(JoinChannelPayload payload) =>
        Task.FromResult<SimpleStatusPayload?>(new SimpleStatusPayload { Status = "Ok" });
    public Task<SimpleStatusPayload?> AddChannelMemberAsync(AddChannelMemberPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> RemoveChannelMemberAsync(RemoveChannelMemberPayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> SetChannelMemberRoleAsync(SetChannelMemberRolePayload payload) => Task.FromResult<SimpleStatusPayload?>(null);

    public Task SendGroupKeyDeliveryAsync(GroupKeyDeliveryPayload payload)
    {
        SentGroupKeyDeliveries.Add(payload);
        return Task.CompletedTask;
    }

    public Task SendChannelKeyRotatedAsync(ChannelKeyRotatedPayload payload)
    {
        SentKeyRotations.Add(payload);
        return Task.CompletedTask;
    }

    public Task SendChannelMessageAsync(SendChannelMessagePayload payload) => Task.CompletedTask;
    public Task<ChannelHistoryResponsePayload?> GetChannelHistoryAsync(GetChannelHistoryPayload payload) =>
        Task.FromResult<ChannelHistoryResponsePayload?>(null);

    // ---------- Редактирование и удаление ----------

    public Task<SimpleStatusPayload?> EditMessageAsync(EditMessagePayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
    public Task<SimpleStatusPayload?> DeleteMessageAsync(DeleteMessagePayload payload) => Task.FromResult<SimpleStatusPayload?>(null);
}
