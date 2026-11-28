using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecureChat.Core;
using SecureChat.Server;
using SecureChat.Server.Auth;
using Xunit;

namespace SecureChat.Tests;

[Collection(nameof(ServerDatabaseCollection))]
public class ChatHubIntegrationTests : IAsyncLifetime
{
    private TempDbDirectory _tempDir = null!;
    private SqliteConnectionFactory _factory = null!;
    private IUserRepository _users = null!;
    private IChannelRepository _channels = null!;
    private ConnectionRegistry _registry = null!;
    private IEmailService _email = null!;
    private IJwtTokenService _tokens = null!;
    private ISessionRepository _sessions = null!;
    private IVerificationCodeStore _codes = null!;
    private WebApplication _app = null!;
    private string _serverUrl = null!;
    private string _hubUrl = null!;

    public async Task InitializeAsync()
    {
        _tempDir = new TempDbDirectory();
        _factory = new SqliteConnectionFactory(_tempDir.ConnectionString);
        _factory.Initialize();
        _users = new UserRepository(_factory);
        _channels = new ChannelRepository(_factory);

        _registry = new ConnectionRegistry();
        _codes = new VerificationCodeStore(new RateLimiter());
        _email = new EmailService(Microsoft.Extensions.Options.Options.Create(new SecureChat.Server.Auth.SmtpOptions
        {
            UseRealSmtp = false,
            SenderEmail = "",
            SenderPassword = ""
        }));
        _tokens = new JwtTokenService(Microsoft.Extensions.Options.Options.Create(new SecureChat.Server.Auth.JwtOptions
        {
            Secret = "integration-test-secret-0123456789abcdef-0123456789abcdef"
        }));
        _sessions = new SessionRepository(_factory, _tokens);
        _sessions.Initialize();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.AddSingleton(_users);
        builder.Services.AddSingleton(_channels);
        builder.Services.AddSingleton<IThrottleRepository>(new ThrottleRepository(_factory));
        builder.Services.AddSingleton<IMessageRepository>(new MessageRepository(_factory));
        builder.Services.AddSingleton<IAuditRepository>(new AuditRepository(_factory));
        builder.Services.AddSingleton<IDbConnectionFactory>(_factory);
        builder.Services.AddSingleton(_registry);
        builder.Services.AddSingleton(_email);
        builder.Services.AddSingleton(_tokens);
        builder.Services.AddSingleton(_sessions);
        builder.Services.AddSingleton(_codes);
        builder.Services.AddSingleton<RateLimiter>();
        builder.Services.AddSignalR(options =>
        {
            options.MaximumReceiveMessageSize = 20 * 1024 * 1024;
        });
        builder.Logging.ClearProviders();

        _app = builder.Build();
        _app.MapHub<ChatHub>("/hub");
        _app.MapGet("/health", () => "Healthy");
        _app.MapGet("/", () => "SecureChat Server is Running");

        await _app.StartAsync();

        var addressFeature = _app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>();
        _serverUrl = addressFeature!.Addresses.First();
        _hubUrl = $"{_serverUrl}/hub";
    }

    public async Task DisposeAsync()
    {
        if (_app != null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        _tempDir.Dispose();
    }

    private HubConnection CreateConnection() =>
        new HubConnectionBuilder()
            .WithUrl(_hubUrl)
            .Build();

    /// <summary>Регистрация + выпуск JWT-сессии (как это делает ChatHub при входе).</summary>
    private (int id, string token) RegisterAndIssue(string email, string password, string name, string publicKey)
    {
        int id = _users.RegisterUser(email, password, name, publicKey)
            ?? throw new InvalidOperationException($"RegisterUser failed for {email}");
        var issued = _tokens.Issue(id, name, "Employee");
        _sessions.Create(id, issued);
        return (id, issued.Token);
    }

    private string? GetLatestVerificationCode(string email) =>
        _codes.PeekCode(email);

    private static async Task<T> AwaitEventAsync<T>(HubConnection connection, string eventName, Func<Task> trigger, int timeoutMs = 5000)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = connection.On<T>(eventName, payload => tcs.TrySetResult(payload));
        await trigger();
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (completed != tcs.Task)
            throw new TimeoutException($"Таймаут ожидания события '{eventName}'");
        return await tcs.Task;
    }

    // 2. Регистрация: SendEmailCode -> код из БД -> RegisterAccount -> Ok + токен + роль Employee
    [Fact]
    public async Task Registration_SendEmailCode_And_RegisterAccount_Succeeds()
    {
        await using var client = CreateConnection();
        await client.StartAsync();

        string email = "newuser@test.local";
        var sendCodeResp = await client.InvokeAsync<SendEmailCodeResponsePayload>("SendEmailCode", new SendEmailCodePayload { Email = email });

        Assert.Equal("Ok", sendCodeResp.Status);

        string? code = GetLatestVerificationCode(email);
        Assert.NotNull(code);
        Assert.Matches(@"^\d{6}$", code);

        var regResp = await client.InvokeAsync<RegisterAccountResponsePayload>("RegisterAccount", new RegisterAccountPayload
            {
                Email = email,
                Password = "StrongPassword1!",
                UserName = "NewUser",
                PublicKey = "-----BEGIN PUBLIC KEY-----TEST-----END PUBLIC KEY-----",
                Code = code
            });

        Assert.Equal("Ok", regResp.Status);
        Assert.True(regResp.AssignedId > 0);
        Assert.False(string.IsNullOrEmpty(regResp.Token));
        Assert.Equal(2, regResp.Token.Count(c => '.' == c)); // JWT: header.payload.signature
        Assert.Equal("Employee", regResp.Role);
    }

    // 3. Login неверный пароль -> InvalidCredentials; верный -> Ok; Hello с токеном -> Ok; Hello невалидный токен -> отклонён
    [Fact]
    public async Task Login_And_Hello_Scenarios()
    {
        var (userId, token) = RegisterAndIssue("auth@test.local", "CorrectPass1!", "AuthUser", "PK");

        await using var client = CreateConnection();
        await client.StartAsync();

        // 3a. Неверный пароль
        var wrongPassResp = await client.InvokeAsync<LoginResponsePayload>("Login", new LoginPayload { Email = "auth@test.local", Password = "WrongPassword!" });
        Assert.Equal("InvalidCredentials", wrongPassResp.Status);

        // 3b. Верный пароль
        var correctPassResp = await client.InvokeAsync<LoginResponsePayload>("Login", new LoginPayload { Email = "auth@test.local", Password = "CorrectPass1!" });
        Assert.Equal("Ok", correctPassResp.Status);
        Assert.Equal(userId, correctPassResp.UserId);
        Assert.False(string.IsNullOrEmpty(correctPassResp.Token));
        Assert.Equal(2, correctPassResp.Token.Count(c => '.' == c)); // JWT: header.payload.signature

        // 3c. Hello с валидным токеном на новом подключении
        await using var client2 = CreateConnection();
        await client2.StartAsync();

        var helloResp = await client2.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = token });
        Assert.Equal("Ok", helloResp.Status);
        Assert.Equal(userId, helloResp.UserId);

        // 3d. Hello с невалидным токеном
        await using var client3 = CreateConnection();
        await client3.StartAsync();

        var helloBad = await client3.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = "invalid_token_12345" });
        Assert.Equal("UnknownClient", helloBad.Status);
    }

    // 4. Создание канала: Employee (любой пользователь) -> Ok, типы Group/Channel; дубль имени -> NameExists;
    //    пустое имя -> InvalidName, неизвестный тип -> InvalidType; не-участник не видит канал,
    //    после AddChannelMember -> видит
    [Fact]
    public async Task Channels_Lifecycle_Roles_And_Membership()
    {
        var (employeeId, empToken) = RegisterAndIssue("emp@test.local", "Pass1234!", "Emp", "PK1");
        var (otherId, otherToken) = RegisterAndIssue("other@test.local", "Pass1234!", "Other", "PK2");

        await using var empClient = CreateConnection();
        await empClient.StartAsync();
        await empClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = empToken });

        // 4a. Employee создаёт группу -> Ok (создание доступно всем)
        var createGroupResp = await empClient.InvokeAsync<CreateChannelResponsePayload>(
            "CreateChannel",
            new CreateChannelPayload { Name = "Общая группа" });
        Assert.Equal("Ok", createGroupResp.Status);
        string groupId = createGroupResp.ChannelId!;
        Assert.False(string.IsNullOrEmpty(groupId));

        // 4b. Employee создаёт канал-трансляцию -> Ok
        var createChannelResp = await empClient.InvokeAsync<CreateChannelResponsePayload>(
            "CreateChannel",
            new CreateChannelPayload { Name = "Канал анонсов", Type = "Channel" });
        Assert.Equal("Ok", createChannelResp.Status);
        string channelId = createChannelResp.ChannelId!;
        Assert.False(string.IsNullOrEmpty(channelId));

        // 4c. Пустое имя -> InvalidName
        var invalidNameResp = await empClient.InvokeAsync<CreateChannelResponsePayload>(
            "CreateChannel",
            new CreateChannelPayload { Name = "   " });
        Assert.Equal("InvalidName", invalidNameResp.Status);

        // 4d. Неизвестный тип -> InvalidType
        var invalidTypeResp = await empClient.InvokeAsync<CreateChannelResponsePayload>(
            "CreateChannel",
            new CreateChannelPayload { Name = "Странный чат", Type = "Secret" });
        Assert.Equal("InvalidType", invalidTypeResp.Status);

        // 4e. Дубль имени -> NameExists
        var dupResp = await empClient.InvokeAsync<CreateChannelResponsePayload>(
            "CreateChannel",
            new CreateChannelPayload { Name = "Канал анонсов" });
        Assert.Equal("NameExists", dupResp.Status);

        // 4f. Создатель видит оба чата в GetChannels с типами и своей ролью Owner
        var channelsList = await empClient.InvokeAsync<ChannelListPayload>("GetChannels");
        Assert.Contains(channelsList.Channels, c => c.Id == channelId && c.Type == "Channel" && c.MyRole == "Owner");
        Assert.Contains(channelsList.Channels, c => c.Id == groupId && c.Type == "Group");

        // 4g. Другой пользователь подключается и не видит чаты
        await using var otherClient = CreateConnection();
        await otherClient.StartAsync();
        await otherClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = otherToken });

        var otherListBefore = await otherClient.InvokeAsync<ChannelListPayload>("GetChannels");
        Assert.DoesNotContain(otherListBefore.Channels, c => c.Id == channelId);

        // 4h. Добавляем пользователя в канал (создатель — Owner)
        var addMemberResp = await empClient.InvokeAsync<SimpleStatusPayload>(
            "AddChannelMember",
            new AddChannelMemberPayload { ChannelId = channelId, UserId = otherId });
        Assert.Equal("Ok", addMemberResp.Status);

        // 4i. Теперь другой пользователь видит канал как Member
        var otherListAfter = await otherClient.InvokeAsync<ChannelListPayload>("GetChannels");
        var otherChannel = otherListAfter.Channels.Single(c => c.Id == channelId);
        Assert.Equal("Channel", otherChannel.Type);
        Assert.Equal("Member", otherChannel.MyRole);
    }

    // 5. Прямые сообщения: IncomingMessage у получателя, Ack -> DeliveryStatus у отправителя
    [Fact]
    public async Task DirectMessages_Sending_IncomingMessage_And_AckDeliveryStatus()
    {
        var (aliceId, aliceToken) = RegisterAndIssue("alice@test.local", "Pass1234!", "Alice", "PKA");
        var (bobId, bobToken) = RegisterAndIssue("bob@test.local", "Pass1234!", "Bob", "PKB");

        await using var aliceClient = CreateConnection();
        await aliceClient.StartAsync();
        await aliceClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = aliceToken });

        await using var bobClient = CreateConnection();
        await bobClient.StartAsync();
        await bobClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = bobToken });

        string msgId = "direct-msg-test-1";
        var incomingTcs = new TaskCompletionSource<IncomingMessagePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        bobClient.On<IncomingMessagePayload>("IncomingMessage", payload => incomingTcs.TrySetResult(payload));

        var sendPayload = new SendMessagePayload
        {
            ReceiverId = bobId,
            MessageId = msgId,
            EncryptedKey = "enc-key",
            EncryptedKeySelf = "enc-key-self",
            EncryptedData = new EncryptedData
            {
                Nonce = "nonce123",
                Ciphertext = "ciphertext123",
                Tag = "tag123"
            },
            ContentType = "Text"
        };

        await aliceClient.SendAsync("SendMessage", sendPayload);

        var incoming = await incomingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(msgId, incoming.MessageId);
        Assert.Equal(aliceId, incoming.SenderId);
        Assert.Equal("ciphertext123", incoming.EncryptedData?.Ciphertext);

        // Теперь Bob отправляет Ack "Delivered" -> Alice должна получить DeliveryStatus "Delivered"
        var deliveryTcs = new TaskCompletionSource<DeliveryStatusPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        aliceClient.On<DeliveryStatusPayload>("DeliveryStatus", payload =>
        {
            if (payload.MessageId == msgId && payload.Status == "Delivered")
                deliveryTcs.TrySetResult(payload);
        });

        await bobClient.SendAsync("Ack", new AckPayload { MessageId = msgId, Status = "Delivered" });
        var delivery = await deliveryTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(msgId, delivery.MessageId);
        Assert.Equal("Delivered", delivery.Status);
    }

    // 6. Сообщения канала (группа): участникам приходит IncomingChannelMessage
    [Fact]
    public async Task ChannelMessages_BroadcastToMembers()
    {
        var (ownerId, ownerToken) = RegisterAndIssue("ch-owner@test.local", "Pass1234!", "Owner", "PKO");
        var (memberId, memberToken) = RegisterAndIssue("ch-member@test.local", "Pass1234!", "Member", "PKM");

        string channelId = _channels.CreateChannel("Канал рассылки", ownerId, "Group")!;
        _channels.AddChannelMemberToChannel(channelId, memberId);

        await using var ownerClient = CreateConnection();
        await ownerClient.StartAsync();
        await ownerClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = ownerToken });

        await using var memberClient = CreateConnection();
        await memberClient.StartAsync();
        await memberClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = memberToken });

        var channelMsgTcs = new TaskCompletionSource<IncomingChannelMessagePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        memberClient.On<IncomingChannelMessagePayload>("IncomingChannelMessage", payload => channelMsgTcs.TrySetResult(payload));

        string msgId = "ch-broadcast-1";
        await ownerClient.SendAsync("SendChannelMessage", new SendChannelMessagePayload
        {
            ChannelId = channelId,
            MessageId = msgId,
            ChainIteration = 0,
            EncryptedData = new EncryptedData
            {
                Nonce = "ch-nonce",
                Ciphertext = "ch-ciphertext",
                Tag = "ch-tag"
            },
            ContentType = "Text"
        });

        var received = await channelMsgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(msgId, received.MessageId);
        Assert.Equal(channelId, received.ChannelId);
        Assert.Equal(ownerId, received.SenderId);
        Assert.Equal("ch-ciphertext", received.EncryptedData?.Ciphertext);
    }

    // 6b. Канал-трансляция: обычный участник не может публиковать (сообщение отбрасывается);
    //     назначение админа владельцем разблокирует публикацию; роль владельца изменить нельзя
    [Fact]
    public async Task BroadcastChannel_MemberCannotPost_AdminAppointmentUnlocks()
    {
        var (ownerId, ownerToken) = RegisterAndIssue("bc-owner@test.local", "Pass1234!", "Owner", "PKO");
        var (memberId, memberToken) = RegisterAndIssue("bc-member@test.local", "Pass1234!", "Member", "PKM");

        string channelId = _channels.CreateChannel("Канал трансляции", ownerId, "Channel")!;
        _channels.AddChannelMemberToChannel(channelId, memberId);

        await using var ownerClient = CreateConnection();
        await ownerClient.StartAsync();
        await ownerClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = ownerToken });

        await using var memberClient = CreateConnection();
        await memberClient.StartAsync();
        await memberClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = memberToken });

        SendChannelMessagePayload Message(string id) => new()
        {
            ChannelId = channelId,
            MessageId = id,
            ChainIteration = 0,
            EncryptedData = new EncryptedData { Nonce = "n", Ciphertext = "c", Tag = "t" },
            ContentType = "Text"
        };

        // 1. Member (не Owner/Admin) публикует -> сервер молча отбрасывает
        await memberClient.SendAsync("SendChannelMessage", Message("bc-member-dropped"));

        // 2. Владелец публикует -> Member получает именно его сообщение (не своё)
        var incomingTcs = new TaskCompletionSource<IncomingChannelMessagePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        memberClient.On<IncomingChannelMessagePayload>("IncomingChannelMessage", payload => incomingTcs.TrySetResult(payload));

        await ownerClient.SendAsync("SendChannelMessage", Message("bc-owner-post"));
        var received = await incomingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("bc-owner-post", received.MessageId);
        Assert.Equal(ownerId, received.SenderId);

        // 3. Не-владелец не может назначать админов -> Forbidden
        var forbResp = await memberClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole",
            new SetChannelMemberRolePayload { ChannelId = channelId, UserId = memberId, Role = "Admin" });
        Assert.Equal("Forbidden", forbResp.Status);

        // 4. Владелец назначает Member админом -> Ok, событие ChannelMemberRoleChanged у участника
        var roleChangedTcs = new TaskCompletionSource<ChannelMemberRoleChangedPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        memberClient.On<ChannelMemberRoleChangedPayload>("ChannelMemberRoleChanged", payload => roleChangedTcs.TrySetResult(payload));

        var appointResp = await ownerClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole",
            new SetChannelMemberRolePayload { ChannelId = channelId, UserId = memberId, Role = "Admin" });
        Assert.Equal("Ok", appointResp.Status);

        var roleChanged = await roleChangedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(memberId, roleChanged.UserId);
        Assert.Equal("Admin", roleChanged.Role);

        // 5. Теперь админ может публиковать -> владелец получает его сообщение
        var ownerIncomingTcs = new TaskCompletionSource<IncomingChannelMessagePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        ownerClient.On<IncomingChannelMessagePayload>("IncomingChannelMessage", payload => ownerIncomingTcs.TrySetResult(payload));

        await memberClient.SendAsync("SendChannelMessage", Message("bc-admin-post"));
        var receivedFromAdmin = await ownerIncomingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("bc-admin-post", receivedFromAdmin.MessageId);
        Assert.Equal(memberId, receivedFromAdmin.SenderId);

        // 6. Роль владельца изменить нельзя
        var ownerRoleResp = await ownerClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole",
            new SetChannelMemberRolePayload { ChannelId = channelId, UserId = ownerId, Role = "Member" });
        Assert.Equal("CannotChangeOwnerRole", ownerRoleResp.Status);
    }

    // 7. Logout -> токен отозван; забаненный юзер -> Login Banned
    [Fact]
    public async Task Logout_RevokesSession_And_BannedUserCannotLogin()
    {
        var (userId, token) = RegisterAndIssue("ban@test.local", "Pass1234!", "BanUser", "PK");

        await using var client = CreateConnection();
        await client.StartAsync();

        // 7a. Вход
        var loginResp = await client.InvokeAsync<LoginResponsePayload>("Login", new LoginPayload { Email = "ban@test.local", Password = "Pass1234!" });
        Assert.Equal("Ok", loginResp.Status);
        string sessionToken = loginResp.Token;

        // Сессия валидна
        Assert.NotNull(_sessions.Validate(sessionToken));

        // 7b. Logout
        var logoutResp = await client.InvokeAsync<SimpleStatusPayload>("Logout");
        Assert.Equal("Ok", logoutResp.Status);

        // Сессия отозвана
        Assert.Null(_sessions.Validate(sessionToken));

        // 7c. Баним пользователя в БД
        _users.SetUserActive(userId, false);

        await using var client2 = CreateConnection();
        await client2.StartAsync();

        var bannedLoginResp = await client2.InvokeAsync<LoginResponsePayload>("Login", new LoginPayload { Email = "ban@test.local", Password = "Pass1234!" });
        Assert.Equal("Banned", bannedLoginResp.Status);
    }

    // 8. Негативные авторизационные сценарии канальной модели: эскалация, иерархия, кросс-канал
    [Fact]
    public async Task ChannelAuthorization_NegativeScenarios()
    {
        var (ownerId, ownerToken) = RegisterAndIssue("neg-owner@test.local", "Pass1234!", "Owner", "PK1");
        var (adminId, adminToken) = RegisterAndIssue("neg-admin@test.local", "Pass1234!", "Admin2", "PK2");
        var (admin2Id, _) = RegisterAndIssue("neg-admin2@test.local", "Pass1234!", "Admin3", "PK3");
        var (plainId, plainToken) = RegisterAndIssue("neg-plain@test.local", "Pass1234!", "Plain", "PK4");
        var (outsiderId, outsiderToken) = RegisterAndIssue("neg-outsider@test.local", "Pass1234!", "Outsider", "PK5");

        string channelId = _channels.CreateChannel("Негативный канал", ownerId, "Group")!;
        _channels.AddChannelMemberToChannel(channelId, adminId);
        _channels.AddChannelMemberToChannel(channelId, admin2Id);
        _channels.AddChannelMemberToChannel(channelId, plainId);
        _channels.SetChannelMemberRole(channelId, adminId, "Admin");
        _channels.SetChannelMemberRole(channelId, admin2Id, "Admin");

        // отдельный канал, где admin не менеджер (кросс-канальная эскалация)
        string foreignChannelId = _channels.CreateChannel("Чужой канал", outsiderId, "Group")!;

        await using var ownerClient = CreateConnection();
        await ownerClient.StartAsync();
        await ownerClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = ownerToken });

        await using var adminClient = CreateConnection();
        await adminClient.StartAsync();
        await adminClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = adminToken });

        await using var plainClient = CreateConnection();
        await plainClient.StartAsync();
        await plainClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = plainToken });

        await using var outsiderClient = CreateConnection();
        await outsiderClient.StartAsync();
        await outsiderClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = outsiderToken });

        // 8a. Не-участник не может добавить участника в канал
        var outsiderAdd = await outsiderClient.InvokeAsync<SimpleStatusPayload>(
            "AddChannelMember", new AddChannelMemberPayload { ChannelId = channelId, UserId = plainId });
        Assert.Equal("NotFound", outsiderAdd.Status);

        // 8b. Админ канала не может назначить ещё одного админа (эскалация полномочий)
        var adminAppointsAdmin = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole", new SetChannelMemberRolePayload { ChannelId = channelId, UserId = plainId, Role = "Admin" });
        Assert.Equal("Forbidden", adminAppointsAdmin.Status);

        // 8c. Админ канала не может снять другого админа (иерархия: только владелец)
        var adminRemovesAdmin = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "RemoveChannelMember", new RemoveChannelMemberPayload { ChannelId = channelId, UserId = admin2Id });
        Assert.Equal("Forbidden", adminRemovesAdmin.Status);

        // 8d. Владельца канала нельзя удалить — даже админом канала
        var removeOwner = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "RemoveChannelMember", new RemoveChannelMemberPayload { ChannelId = channelId, UserId = ownerId });
        Assert.Equal("CannotRemoveOwner", removeOwner.Status);

        // 8e. Даже владелец не может назначить роль "Owner" (белый список Admin|Member;
        // проверка роли доходит до владельца — админ до неё не доходит и получает Forbidden)
        var roleOwner = await ownerClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole", new SetChannelMemberRolePayload { ChannelId = channelId, UserId = adminId, Role = "Owner" });
        Assert.Equal("InvalidRole", roleOwner.Status);

        // 8f. Обычный участник не может удалять участников
        var plainRemoves = await plainClient.InvokeAsync<SimpleStatusPayload>(
            "RemoveChannelMember", new RemoveChannelMemberPayload { ChannelId = channelId, UserId = adminId });
        Assert.Equal("Forbidden", plainRemoves.Status);

        // 8g. Кросс-канальная эскалация: админ канала A не управляет каналом B.
        // Цель — владелец чужого канала (он участник, иначе NotFound перехватит раньше),
        // Forbidden вернётся по проверке IsChannelOwnerLike
        var crossChannel = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole", new SetChannelMemberRolePayload { ChannelId = foreignChannelId, UserId = outsiderId, Role = "Admin" });
        Assert.Equal("Forbidden", crossChannel.Status);

        // 8h. Смена роли не-участника -> NotFound
        var targetNotMember = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "SetChannelMemberRole", new SetChannelMemberRolePayload { ChannelId = channelId, UserId = outsiderId, Role = "Member" });
        Assert.Equal("NotFound", targetNotMember.Status);
    }

    // 9. Серверный Admin управляет составом канала без членства (симметрия полномочий)
    [Fact]
    public async Task ServerAdmin_ManagesChannelMembership_WithoutMembership()
    {
        var (adminId, adminToken) = RegisterAndIssue("srv-admin@test.local", "Pass1234!", "SrvAdmin", "PKA");
        _users.SetUserRole(adminId, "Admin"); // IsAdmin() перечитывает роль из БД, а не из JWT
        var (ownerId, _) = RegisterAndIssue("srv-owner@test.local", "Pass1234!", "Owner", "PKO");
        var (memberId, _) = RegisterAndIssue("srv-member@test.local", "Pass1234!", "Member", "PKM");

        string channelId = _channels.CreateChannel("Канал для починки", ownerId, "Group")!;

        await using var adminClient = CreateConnection();
        await adminClient.StartAsync();
        await adminClient.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = adminToken });

        // Admin не член канала, но видит состав
        var members = await adminClient.InvokeAsync<ChannelMembersPayload?>(
            "GetChannelMembers", new JoinChannelPayload { ChannelId = channelId });
        Assert.NotNull(members);
        Assert.Contains(members.Members, m => m.UserId == ownerId && m.Role == "Owner");

        // добавляет участника без членства
        var addResp = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "AddChannelMember", new AddChannelMemberPayload { ChannelId = channelId, UserId = memberId });
        Assert.Equal("Ok", addResp.Status);

        // ...и удаляет его же
        var removeResp = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "RemoveChannelMember", new RemoveChannelMemberPayload { ChannelId = channelId, UserId = memberId });
        Assert.Equal("Ok", removeResp.Status);

        // но владельца удалить нельзя даже серверному Admin
        var removeOwnerResp = await adminClient.InvokeAsync<SimpleStatusPayload>(
            "RemoveChannelMember", new RemoveChannelMemberPayload { ChannelId = channelId, UserId = ownerId });
        Assert.Equal("CannotRemoveOwner", removeOwnerResp.Status);
    }

    // 10. Лимит создания каналов (анти-сквоттинг уникальных имён)
    [Fact]
    public async Task CreateChannel_RateLimited()
    {
        var (userId, token) = RegisterAndIssue("rate-create@test.local", "Pass1234!", "Creator", "PK");

        await using var client = CreateConnection();
        await client.StartAsync();
        await client.InvokeAsync<HelloResponsePayload>("Hello", new HelloPayload { Token = token });

        // ProtocolLimits.MaxChannelCreatesPerWindow успешных созданий, далее RateLimit
        for (int i = 0; i < ProtocolLimits.MaxChannelCreatesPerWindow; i++)
        {
            var resp = await client.InvokeAsync<CreateChannelResponsePayload>(
                "CreateChannel", new CreateChannelPayload { Name = $"Канал лимита {i}" });
            Assert.Equal("Ok", resp.Status);
        }

        var limited = await client.InvokeAsync<CreateChannelResponsePayload>(
            "CreateChannel", new CreateChannelPayload { Name = "Канал сверх лимита" });
        Assert.Equal("RateLimit", limited.Status);
    }
}
