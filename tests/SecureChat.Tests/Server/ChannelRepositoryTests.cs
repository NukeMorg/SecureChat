using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="ChannelRepository"/>: создание, состав, роли, ключи и удаление участника.</summary>
public class ChannelRepositoryTests : DatabaseTestBase
{
    [Fact]
    public void CreateChannel_AssignsOwner_EnforcesUniqueName_AndPersistsType()
    {
        int ownerId = RegisterTestUser("ch1@test.local");

        string? group = Channels.CreateChannel("Проект Феникс", ownerId, "Group");
        string? broadcast = Channels.CreateChannel("Канал анонсов", ownerId, "Channel");

        Assert.NotNull(group);
        Assert.Null(Channels.CreateChannel("Проект Феникс", ownerId, "Group"));
        Assert.True(Channels.ChannelExists(group!));
        Assert.Equal("Проект Феникс", Channels.GetChannelName(group));
        Assert.Equal(ownerId, Channels.GetChannelOwnerId(group));
        Assert.True(Channels.IsChannelMember(group!, ownerId));
        Assert.Equal("Group", Channels.GetChannelType(group!));
        Assert.Equal("Channel", Channels.GetChannelType(broadcast!));
    }

    [Fact]
    public void ChannelMembers_AddRemoveAndRoles_WorkCorrectly()
    {
        int owner = RegisterTestUser("ch2@test.local");
        int member = RegisterTestUser("ch3@test.local");
        string channelId = Channels.CreateChannel("Канал участников", owner, "Channel")!;

        Channels.AddChannelMemberToChannel(channelId, member);
        Assert.True(Channels.IsChannelMember(channelId, member));
        Assert.Null(Channels.GetChannelMemberRole(channelId, 9999));
        Assert.Equal("Member", Channels.GetChannelMemberRole(channelId, member));
        Assert.Equal("Owner", Channels.GetChannelMemberRole(channelId, owner));

        Channels.SetChannelMemberRole(channelId, member, "Admin");
        Assert.Equal("Admin", Channels.GetChannelMemberRole(channelId, member));

        Channels.RemoveChannelMemberFromChannel(channelId, member);
        Assert.False(Channels.IsChannelMember(channelId, member));
    }

    [Fact]
    public void GetUserChannels_FiltersMembershipAndIncludesMetadata()
    {
        int owner = RegisterTestUser("guc1@test.local");
        int member = RegisterTestUser("guc2@test.local");
        int outsider = RegisterTestUser("guc3@test.local");
        string channelId = Channels.CreateChannel("Канал списка", owner, "Channel")!;
        Channels.AddChannelMemberToChannel(channelId, member);

        var ownerView = Channels.GetUserChannels(owner).Single(c => c.Id == channelId);
        var memberView = Channels.GetUserChannels(member).Single(c => c.Id == channelId);

        Assert.Equal("Channel", ownerView.Type);
        Assert.Equal("Owner", ownerView.MyRole);
        Assert.Equal(2, ownerView.MembersCount);
        Assert.Equal("Member", memberView.MyRole);
        Assert.Equal([channelId], Channels.GetUserChannelIds(member));
        Assert.Empty(Channels.GetUserChannels(outsider));
    }

    [Fact]
    public void ChannelKeys_SaveGetAndUpdate()
    {
        int ownerId = RegisterTestUser("ckey@test.local");
        string channelId = Channels.CreateChannel("Канал ключей", ownerId, "Group")!;

        Assert.Null(Channels.GetChannelKey(channelId, ownerId));
        Channels.SaveChannelKey(channelId, ownerId, 1, "rsaV1");
        Assert.Equal((1L, "rsaV1"), Channels.GetChannelKey(channelId, ownerId));

        Channels.SaveChannelKey(channelId, ownerId, 2, "rsaV2");
        Assert.Equal((2L, "rsaV2"), Channels.GetChannelKey(channelId, ownerId));
    }

    [Fact]
    public void DeleteUserFromAllChannels_RemovesMembershipAndListsAffected()
    {
        int owner = RegisterTestUser("dall1@test.local");
        int member = RegisterTestUser("dall2@test.local");
        string ch1 = Channels.CreateChannel("Канал А", owner, "Group")!;
        string ch2 = Channels.CreateChannel("Канал Б", owner, "Group")!;
        Channels.AddChannelMemberToChannel(ch1, member);
        Channels.AddChannelMemberToChannel(ch2, member);

        var affected = Channels.DeleteUserFromAllChannels(member);

        Assert.Equal(new[] { ch1, ch2 }.OrderBy(x => x).ToArray(), affected.OrderBy(x => x).ToArray());
        Assert.False(Channels.IsChannelMember(ch1, member));
        Assert.True(Channels.IsChannelMember(ch1, owner));
    }
}
