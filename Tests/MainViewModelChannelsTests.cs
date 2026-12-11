using SecureChat.Client.Models;
using SecureChat.Client.ViewModels;
using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Права на канал в <see cref="MainViewModel"/>: назначение/снятие админа приходит из SignalR
/// (ChannelMemberRoleChanged) и применяется сразу — без перезахода в клиент и переоткрытия чата.
/// Обновление списка каналов меняет существующие элементы на месте: счётчик непрочитанных
/// и ссылки на элемент (выбранный чат, открытое окно участников) остаются живыми.
/// </summary>
public class MainViewModelChannelsTests
{
    private static ChannelDto Dto(string id, string type = "Channel", string role = "Member") => new()
    {
        Id = id,
        Name = id,
        OwnerId = 3,
        OwnerDisplayName = "Owner",
        Type = type,
        MyRole = role,
        MembersCount = 3
    };

    private static MainViewModelFixture Fixture(params ChannelDto[] channels) => new(channels);

    [Fact]
    public async Task OwnRoleChanged_UpdatesSelectedChannelRights_Immediately()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var fx = Fixture(Dto("ch-1", type: "Channel", role: "Member"));
            await fx.ViewModel.InitializeAsync();
            fx.ViewModel.SelectedChat = fx.Channel("ch-1");

            // участник канала-трансляции: публиковать и управлять составом нельзя
            Assert.False(fx.ViewModel.CanPostToSelected);
            Assert.True(fx.ViewModel.IsChannelReadOnly);
            Assert.False(fx.ViewModel.CanManageSelectedChannel);
            Assert.False(fx.ViewModel.CanAppointAdmins);

            // владелец назначает нас админом: сервер сохранил роль и разослал событие
            fx.ChannelsResponse.Channels[0].MyRole = "Admin";
            fx.Network.SimulateChannelMemberRoleChanged(
                new ChannelMemberRoleChangedPayload { ChannelId = "ch-1", UserId = MainViewModelFixture.SelfId, Role = "Admin" });

            Assert.True(fx.ViewModel.CanPostToSelected);
            Assert.False(fx.ViewModel.IsChannelReadOnly);
            Assert.True(fx.ViewModel.CanManageSelectedChannel);
            Assert.False(fx.ViewModel.CanAppointAdmins); // назначать/снимать админов — только владельцу
            Assert.Contains("вы: админ", fx.Channel("ch-1").Subtitle);

            // снятие админа отбирает права так же сразу
            fx.ChannelsResponse.Channels[0].MyRole = "Member";
            fx.Network.SimulateChannelMemberRoleChanged(
                new ChannelMemberRoleChangedPayload { ChannelId = "ch-1", UserId = MainViewModelFixture.SelfId, Role = "Member" });

            Assert.False(fx.ViewModel.CanPostToSelected);
            Assert.True(fx.ViewModel.IsChannelReadOnly);
            Assert.False(fx.ViewModel.CanManageSelectedChannel);
        });
    }

    [Fact]
    public async Task RoleChanged_ForAnotherMember_KeepsOwnRights()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var fx = Fixture(Dto("ch-1", type: "Channel", role: "Member"));
            await fx.ViewModel.InitializeAsync();
            fx.ViewModel.SelectedChat = fx.Channel("ch-1");

            fx.Network.SimulateChannelMemberRoleChanged(
                new ChannelMemberRoleChangedPayload { ChannelId = "ch-1", UserId = 42, Role = "Admin" });

            Assert.False(fx.ViewModel.CanPostToSelected);
            Assert.False(fx.ViewModel.CanManageSelectedChannel);
            Assert.Equal("Member", fx.Channel("ch-1").MyRole);
        });
    }

    [Fact]
    public async Task RefreshChannels_UpdatesItemsInPlace_AndKeepsUnreadCount()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var fx = Fixture(Dto("ch-1"), Dto("ch-2"));
            await fx.ViewModel.InitializeAsync();
            fx.ViewModel.SelectedChat = fx.Channel("ch-2");

            var unread = fx.Channel("ch-1");
            unread.UnreadCount = 150;

            // любое событие состава/ролей обновляет список каналов с сервера
            fx.Network.SimulateChannelMemberAdded(new ChannelMemberAddedPayload { ChannelId = "ch-2", UserId = 11 });

            Assert.Same(unread, fx.Channel("ch-1"));                        // элемент обновлён, а не пересоздан
            Assert.Same(fx.Channel("ch-2"), fx.ViewModel.SelectedChat);     // выбор не сбрасывается
            Assert.Equal(150, unread.UnreadCount);                          // непрочитанные не потеряны
            Assert.Equal("● 99+", unread.UnreadBadge);
        });
    }

    [Fact]
    public async Task RefreshChannels_AddsNewChannelsInServerOrder_AndRemovesLeftOnes()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var fx = Fixture(Dto("ch-a"), Dto("ch-b"));
            await fx.ViewModel.InitializeAsync();
            var chB = fx.Channel("ch-b");
            Assert.Equal(["ch-a", "ch-b"], fx.ChannelIds());

            // сервер: ch-a больше нет (нас исключили), ch-b переименован, ch-c и ch-d — новые
            fx.ChannelsResponse = new ChannelListPayload
            {
                Channels = [Dto("ch-b", role: "Admin"), Dto("ch-c"), Dto("ch-d")]
            };
            fx.ChannelsResponse.Channels[0].Name = "Переименован";
            await fx.ViewModel.RefreshChannelsListCommand.ExecuteAsync(null);

            Assert.Equal(["ch-b", "ch-c", "ch-d"], fx.ChannelIds());
            Assert.Same(chB, fx.Channel("ch-b"));                    // существующий элемент живой...
            Assert.Equal("Переименован", chB.Name);                  // ...и получил свежие данные
            Assert.Equal("Admin", chB.MyRole);
            Assert.True(chB.IsChannelManager);
        });
    }
}
