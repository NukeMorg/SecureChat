using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Client.ViewModels;
using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Окно участников и ролей: права окна пересчитываются сразу при смене роли канала
/// (SignalR-событие ChannelMemberRoleChanged) — без переоткрытия окна. Тем же событием
/// обновляются бейджи ролей участников и допустимость «Удалить» для выбранного.
/// </summary>
public class ChannelMembersViewModelTests
{
    private const string ChannelId = "ch-1";
    private const int SelfId = 7;
    private const int OwnerId = 3;
    private const int PlainId = 9;

    private sealed class StubKeyService : IChannelKeyService
    {
        public Task<long?> RotateAsync(string channelId) => Task.FromResult<long?>(1);
        public bool AcceptGroupKey(GroupKeyDeliveryPayload payload) => true;
        public string? DecryptLiveText(string channelId, int senderId, long chainIteration,
            string nonceB64, string ciphertextB64, string tagB64) => null;
        public string? DecryptHistoryText(string channelId, int senderId, long chainIteration,
            string nonceB64, string ciphertextB64, string tagB64) => null;
    }

    private static ChannelMemberDto Member(int id, string role) => new()
    {
        UserId = id,
        Username = $"user_{id}",
        DisplayName = $"U{id}",
        Role = role
    };

    private static ChannelMemberRoleChangedPayload RoleChanged(int userId, string role,
        string channelId = ChannelId) => new() { ChannelId = channelId, UserId = userId, Role = role };

    private sealed class Context
    {
        public FakeNetworkService Network { get; } = new();
        public ChannelItem Channel { get; }
        public ChannelMembersViewModel Vm { get; }

        public Context(string role = "Member")
        {
            Channel = new ChannelItem { Id = ChannelId, Name = "Новости", Type = "Channel", MyRole = role };
            Vm = new ChannelMembersViewModel(Channel, SelfId, isServerAdmin: false, contacts: [],
                Network, new StubKeyService(), new StubDialogService());
        }

        public List<string> TrackChanges()
        {
            var changed = new List<string>();
            Vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");
            return changed;
        }
    }

    [Fact]
    public void AppointedAdmin_GetsWindowRights_WithoutReopen()
    {
        var ctx = new Context(role: "Member");
        Assert.False(ctx.Vm.CanManageMembers);
        var changed = ctx.TrackChanges();

        // владелец назначает нас админом канала, пока окно открыто
        ctx.Network.SimulateChannelMemberRoleChanged(RoleChanged(SelfId, "Admin"));

        Assert.True(ctx.Vm.CanManageMembers);
        Assert.False(ctx.Vm.CanAppointAdmins); // назначать/снимать админов — только владельцу
        Assert.Contains(nameof(ChannelMembersViewModel.CanManageMembers), changed);
        Assert.Contains(nameof(ChannelMembersViewModel.CanRemoveSelected), changed);
    }

    [Fact]
    public void RevokedAdmin_LosesWindowRights_Immediately()
    {
        var ctx = new Context(role: "Admin");
        Assert.True(ctx.Vm.CanManageMembers);

        ctx.Network.SimulateChannelMemberRoleChanged(RoleChanged(SelfId, "Member"));

        Assert.False(ctx.Vm.CanManageMembers);
        Assert.False(ctx.Vm.CanRemoveSelected);
    }

    [Fact]
    public void RoleChangedOnChannelItem_NotifiesWindowRights()
    {
        // путь MainViewModel: роль меняется на самом элементе списка, окно лишь слушает его
        var ctx = new Context(role: "Member");
        var changed = ctx.TrackChanges();

        ctx.Channel.MyRole = "Admin";

        Assert.True(ctx.Vm.CanManageMembers);
        Assert.Contains(nameof(ChannelMembersViewModel.CanManageMembers), changed);
    }

    [Fact]
    public async Task MemberPromotedElsewhere_UpdatesBadge_AndBlocksRemovalForChannelAdmin()
    {
        var ctx = new Context(role: "Admin");
        ctx.Network.ChannelMembersResponse = new ChannelMembersPayload
        {
            ChannelId = ChannelId,
            Members = [Member(OwnerId, "Owner"), Member(SelfId, "Admin"), Member(PlainId, "Member")]
        };
        await ctx.Vm.LoadAsync();
        ctx.Vm.SelectedMember = ctx.Vm.Members.Single(m => m.UserId == PlainId);
        Assert.True(ctx.Vm.CanRemoveSelected); // обычного участника админ канала может удалить

        // владелец назначает выбранного участника админом из своего окна
        ctx.Network.SimulateChannelMemberRoleChanged(RoleChanged(PlainId, "Admin"));

        var promoted = ctx.Vm.Members.Single(m => m.UserId == PlainId);
        Assert.Equal("Админ", promoted.RoleLabel);
        Assert.False(ctx.Vm.CanRemoveSelected); // админа может удалить только владелец
    }

    [Fact]
    public void RoleChanged_InAnotherChannel_IsIgnored()
    {
        var ctx = new Context(role: "Member");
        var changed = ctx.TrackChanges();

        ctx.Network.SimulateChannelMemberRoleChanged(RoleChanged(SelfId, "Admin", channelId: "ch-2"));

        Assert.False(ctx.Vm.CanManageMembers);
        Assert.Empty(changed);
    }

    [Fact]
    public void Detach_StopsReactingToRoleChanges()
    {
        var ctx = new Context(role: "Member");
        ctx.Vm.Detach();
        var changed = ctx.TrackChanges();

        ctx.Network.SimulateChannelMemberRoleChanged(RoleChanged(SelfId, "Admin"));

        Assert.Equal("Member", ctx.Channel.MyRole);
        Assert.False(ctx.Vm.CanManageMembers);
        Assert.Empty(changed);
    }
}
