using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using SecureChat.Client.Services;
using SecureChat.Core;
using SecureChat.Server;
using SecureChat.Server.Auth;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты серверного домена каналов в <see cref="ChatHub"/> (без сокетов, через стабы SignalR):
/// сохранение GroupKey для себя без само-эха, восстановление через JoinChannel после рестарта,
/// сохранение сообщений в БД и выдача истории с ReplyToMessageId.
/// </summary>
public class ChatHubChannelsTests : DatabaseTestBase
{
    private sealed class StubCallerContext : HubCallerContext
    {
        public StubCallerContext(string connectionId) => ConnectionId = connectionId;
        public override string ConnectionId { get; }
        public override string? UserIdentifier => null;
        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class RecordingClientProxy : IClientProxy
    {
        public List<(string Method, object?[] Args)> Sent { get; } = new();
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Sent.Add((method, args));
            return Task.CompletedTask;
        }
    }

    private sealed class StubClients : IHubCallerClients
    {
        public RecordingClientProxy CallerProxy { get; } = new();
        public Dictionary<string, RecordingClientProxy> ConnectionProxies { get; } = new();
        public Dictionary<string, RecordingClientProxy> GroupProxies { get; } = new();

        public IClientProxy Caller => CallerProxy;
        public IClientProxy All => new RecordingClientProxy();
        public IClientProxy Others => new RecordingClientProxy();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new RecordingClientProxy();
        public IClientProxy Client(string connectionId) => GetConn(connectionId);
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new MultiProxy(connectionIds.Select(GetConn).ToList());
        public IClientProxy Group(string groupName) => GetGroup(groupName);
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => GetGroup(groupName);
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => new RecordingClientProxy();
        public IClientProxy OthersInGroup(string groupName) => GetGroup(groupName);
        public IClientProxy User(string userId) => new RecordingClientProxy();
        public IClientProxy Users(IReadOnlyList<string> userIds) => new RecordingClientProxy();

        private RecordingClientProxy GetConn(string id) =>
            ConnectionProxies.TryGetValue(id, out var p) ? p : (ConnectionProxies[id] = new RecordingClientProxy());
        private RecordingClientProxy GetGroup(string id) =>
            GroupProxies.TryGetValue(id, out var p) ? p : (GroupProxies[id] = new RecordingClientProxy());

        private sealed class MultiProxy(List<RecordingClientProxy> targets) : IClientProxy
        {
            public async Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                foreach (var t in targets) await t.SendCoreAsync(method, args, cancellationToken);
            }
        }
    }

    private sealed class StubGroups : IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> Added { get; } = new();
        public List<(string ConnectionId, string GroupName)> Removed { get; } = new();
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Removed.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
    }

    private sealed class StubEmailService : IEmailService
    {
        public string GenerateVerificationCode() => "000000";
        public Task<bool> SendVerificationCodeAsync(string email, string code) => Task.FromResult(true);
    }

    private (ChatHub Hub, StubClients Clients, StubGroups Groups, ConnectionRegistry Registry) CreateHub(string connId, int userId)
    {
        var registry = new ConnectionRegistry();
        registry.Register(userId, connId);
        var tokens = new JwtTokenService(Microsoft.Extensions.Options.Options.Create(new JwtOptions { Secret = "test-secret-key-at-least-32-chars-long" }));
        var sessions = new SessionRepository(Factory, tokens);
        var rateLimiter = new RateLimiter();
        var hub = new ChatHub(
            Users, Throttle, Messages, Channels, Audit,
            new StubEmailService(), registry, tokens, sessions,
            new VerificationCodeStore(rateLimiter), rateLimiter);
        var clients = new StubClients();
        var groups = new StubGroups();
        hub.Context = new StubCallerContext(connId);
        hub.Clients = clients;
        hub.Groups = groups;
        return (hub, clients, groups, registry);
    }

    [Fact]
    public async Task GroupKeyAndChannelMessages_SurviveRestart_ViaJoinChannelAndHistory()
    {
        var crypto = new CryptoService();
        var (ownerPub, ownerPriv) = crypto.GenerateRsaKeyPair();
        int ownerId = Users.RegisterUser("hub-owner@test.local", "Passw0rd!x", "hub_owner", "Owner", ownerPub)!.Value;

        // 1. Владелец создаёт группу, сохраняет свой GroupKey на сервере и отправляет сообщение
        var (hub1, clients1, _, _) = CreateHub("conn-1", ownerId);
        var createResp = await hub1.CreateChannel(new CreateChannelPayload { Name = "Группа после рестарта", Type = "Group" });
        Assert.Equal("Ok", createResp.Status);
        string channelId = createResp.ChannelId;

        var ownerCrypto1 = new ChannelCrypto();
        byte[] groupKey = crypto.GenerateSessionKey();
        long version = ownerCrypto1.SetGroupKey(channelId, groupKey);
        string encSelfKey = Convert.ToBase64String(crypto.RsaEncrypt(ownerPub, groupKey));

        await hub1.SendGroupKeyDelivery(new GroupKeyDeliveryPayload
        {
            ChannelId = channelId,
            TargetId = ownerId,
            Version = version,
            EncryptedKey = encSelfKey
        });

        // Само-эхо на conn-1 не должно отправляться
        Assert.DoesNotContain(clients1.ConnectionProxies.GetValueOrDefault("conn-1")?.Sent ?? [],
            s => s.Method == "GroupKeyDelivery");

        var (msgKey0, iter0) = ownerCrypto1.GetNextMessageKey(channelId, ownerId)!.Value;
        var (ct0, n0, t0) = crypto.AesGcmEncrypt(msgKey0, System.Text.Encoding.UTF8.GetBytes("Сообщение до рестарта"));
        await hub1.SendChannelMessage(new SendChannelMessagePayload
        {
            ChannelId = channelId,
            MessageId = "m-before-restart",
            ChainIteration = iter0,
            EncryptedData = new EncryptedData
            {
                Nonce = Convert.ToBase64String(n0),
                Ciphertext = Convert.ToBase64String(ct0),
                Tag = Convert.ToBase64String(t0)
            },
            ContentType = "Text"
        });

        // 2. Имитация перезапуска клиента: новое соединение, чистый ChannelCrypto
        var (hub2, clients2, _, _) = CreateHub("conn-2", ownerId);
        var joinResp = await hub2.JoinChannel(new JoinChannelPayload { ChannelId = channelId });
        Assert.Equal("Ok", joinResp.Status);

        var delivery = Assert.Single(clients2.CallerProxy.Sent, s => s.Method == "GroupKeyDelivery");
        var deliveredPayload = Assert.IsType<GroupKeyDeliveryPayload>(delivery.Args[0]);

        var ownerCrypto2 = new ChannelCrypto();
        byte[] restoredKey = crypto.RsaDecrypt(ownerPriv, Convert.FromBase64String(deliveredPayload.EncryptedKey));
        ownerCrypto2.SetGroupKey(deliveredPayload.ChannelId, restoredKey, deliveredPayload.Version);

        var history = await hub2.GetChannelHistory(new GetChannelHistoryPayload { ChannelId = channelId, Limit = 50 });
        Assert.NotNull(history);
        var dto = Assert.Single(history!.Messages);
        byte[] histKey = ownerCrypto2.DeriveMessageKeyAt(channelId, dto.SenderId, dto.ChainIteration)!;
        string restoredText = System.Text.Encoding.UTF8.GetString(crypto.AesGcmDecrypt(
            histKey,
            Convert.FromBase64String(dto.Nonce!),
            Convert.FromBase64String(dto.Ciphertext!),
            Convert.FromBase64String(dto.Tag!)));
        Assert.Equal("Сообщение до рестарта", restoredText);
    }
}
