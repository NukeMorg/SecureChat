using SecureChat.Core;

namespace SecureChat.Client.Services;

/// <summary>
/// Транспортный контракт клиента: типизированные вызовы хаб-методов и события
/// входящих сообщений. ViewModel'и зависят только от интерфейса (DIP) —
/// в тестах подменяется стабом, в приложении регистрируется как singleton в DI.
/// </summary>
public interface INetworkService
{
    // ---------- Состояние ----------
    bool IsConnected { get; }

    // ---------- События сервера (только push; запрос-ответ — методы ниже) ----------
    event Action<IncomingMessagePayload>? OnIncomingMessage;
    event Action<DeliveryStatusPayload>? OnDeliveryStatus;
    event Action<UserProfileUpdatedPayload>? OnUserProfileUpdated;
    event Action<string>? OnError;
    event Action? OnConnected;
    event Action? OnDisconnected;
    event Action<int>? OnUserOnline;
    event Action<int>? OnUserOffline;
    event Action<string>? OnBanned;
    event Action<GroupKeyDeliveryPayload>? OnGroupKeyDelivery;
    event Action<ChannelKeyRotatedPayload>? OnChannelKeyRotated;
    event Action<ChannelMemberAddedPayload>? OnChannelMemberAdded;
    event Action<ChannelMemberRemovedPayload>? OnChannelMemberRemoved;
    event Action<ChannelMemberRoleChangedPayload>? OnChannelMemberRoleChanged;
    event Action<ChannelDeletedPayload>? OnChannelDeleted;
    event Action<IncomingChannelMessagePayload>? OnIncomingChannelMessage;
    event Action<MessageEditedPayload>? OnMessageEdited;
    event Action<MessageDeletedPayload>? OnMessageDeleted;

    // ---------- Подключение ----------
    /// <summary>
    /// Подключение к серверу; при неудаче — автоматический fallback на <paramref name="fallbackUrl"/>
    /// (если задан и отличается от основного адреса). Провал основного адреса при работающем fallback
    /// наружу не сообщается — только Warning в лог.
    /// </summary>
    Task ConnectAsync(string serverUrl, string? fallbackUrl = null);

    /// <summary>Адрес сервера, к которому реально выполнено последнее подключение (после fallback).</summary>
    string ActiveServerUrl { get; }

    void Disconnect();
    Task DisconnectAsync(bool logout = false);

    // ---------- Аутентификация (typed invoke — события-подтверждения не нужны) ----------
    Task<LoginResponsePayload?> LoginAsync(LoginPayload payload);
    Task<SendEmailCodeResponsePayload?> SendEmailCodeAsync(SendEmailCodePayload payload);
    Task<RegisterAccountResponsePayload?> RegisterAccountAsync(RegisterAccountPayload payload);
    Task<HelloResponsePayload?> HelloAsync(HelloPayload payload);
    Task<SimpleStatusPayload?> LogoutAsync();

    // ---------- Чаты и контакты ----------
    Task SendMessageAsync(SendMessagePayload payload);
    Task AckAsync(AckPayload payload);
    Task<HistoryResponsePayload?> GetHistoryAsync(GetHistoryRequestPayload payload);
    Task<ContactListPayload?> GetContactsAsync();
    Task<PublicKeyResponsePayload?> GetPublicKeyAsync(GetPublicKeyPayload payload);
    Task<UserInfoResponsePayload?> GetUserInfoAsync(GetUserInfoPayload payload);
    Task<AddContactResponsePayload?> AddContactAsync(AddContactPayload payload);
    Task<SimpleStatusPayload?> RemoveContactAsync(RemoveContactPayload payload);
    Task<SimpleStatusPayload?> ClearDirectHistoryAsync(ClearDirectHistoryPayload payload);
    Task UpdateProfileAsync(UpdateProfilePayload payload);

    // ---------- Администрирование и профиль ----------
    Task<SimpleStatusPayload?> BanUserAsync(BanUserPayload payload);
    Task<SimpleStatusPayload?> UnbanUserAsync(UnbanUserPayload payload);
    Task<SimpleStatusPayload?> ChangeRoleAsync(ChangeRolePayload payload);
    Task<SimpleStatusPayload?> ChangePasswordAsync(ChangePasswordPayload payload);
    Task<SimpleStatusPayload?> UpdateStatusAsync(UpdateStatusPayload payload);
    Task<SimpleStatusPayload?> UploadAvatarAsync(UploadAvatarPayload payload);
    Task<UserProfileDto?> GetUserProfileAsync(GetUserProfilePayload payload);
    Task<AuditLogResponsePayload?> GetAuditLogAsync(GetAuditLogPayload payload);
    Task<SimpleStatusPayload?> UpdatePublicKeyAsync(UpdatePublicKeyPayload payload);

    // ---------- Каналы ----------
    Task<CreateChannelResponsePayload?> CreateChannelAsync(CreateChannelPayload payload);
    Task<ChannelListPayload?> GetChannelsAsync();
    Task<ChannelMembersPayload?> GetChannelMembersAsync(JoinChannelPayload payload);
    Task<SimpleStatusPayload?> JoinChannelAsync(JoinChannelPayload payload);
    Task<SimpleStatusPayload?> LeaveChannelAsync(JoinChannelPayload payload);
    Task<SimpleStatusPayload?> ExitChannelAsync(JoinChannelPayload payload);
    Task<SimpleStatusPayload?> DeleteChannelAsync(JoinChannelPayload payload);
    Task<SimpleStatusPayload?> AddChannelMemberAsync(AddChannelMemberPayload payload);
    Task<SimpleStatusPayload?> RemoveChannelMemberAsync(RemoveChannelMemberPayload payload);
    Task<SimpleStatusPayload?> SetChannelMemberRoleAsync(SetChannelMemberRolePayload payload);
    Task SendGroupKeyDeliveryAsync(GroupKeyDeliveryPayload payload);
    Task SendChannelKeyRotatedAsync(ChannelKeyRotatedPayload payload);
    Task SendChannelMessageAsync(SendChannelMessagePayload payload);
    Task<ChannelHistoryResponsePayload?> GetChannelHistoryAsync(GetChannelHistoryPayload payload);

    // ---------- Редактирование и удаление ----------
    Task<SimpleStatusPayload?> EditMessageAsync(EditMessagePayload payload);
    Task<SimpleStatusPayload?> DeleteMessageAsync(DeleteMessagePayload payload);
}
