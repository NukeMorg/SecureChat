using System;
using System.Linq;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="ChannelRepository"/>: создание (атомарное), уникальность имён,
/// состав участников и роли, типы Group/Channel, ключи канала, удаление из всех каналов.
/// </summary>
public class ChannelRepositoryTests : DatabaseTestBase
{
    [Fact]
    public void CreateChannel_AssignsIdAndOwnerMembership()
    {
        int ownerId = RegisterTestUser("chowner@test.local");

        string? channelId = Channels.CreateChannel("Проект Феникс", ownerId, "Group");

        Assert.NotNull(channelId);
        Assert.True(Channels.ChannelExists(channelId!));
        Assert.Equal("Проект Феникс", Channels.GetChannelName(channelId));
        Assert.Equal(ownerId, Channels.GetChannelOwnerId(channelId));
        Assert.True(Channels.IsChannelMember(channelId!, ownerId));
    }

    [Fact]
    public void CreateChannel_DuplicateName_ReturnsNull()
    {
        int ownerId = RegisterTestUser("chdup@test.local");

        string? first = Channels.CreateChannel("Уникальный канал", ownerId, "Group");
        string? second = Channels.CreateChannel("Уникальный канал", ownerId, "Group");

        Assert.NotNull(first);
        Assert.Null(second); // UNIQUE(Name)
    }

    [Fact]
    public void ChannelMembers_AddRemoveAndRoles()
    {
        int owner = RegisterTestUser("chm-owner@test.local");
        int member = RegisterTestUser("chm-member@test.local");
        string channelId = Channels.CreateChannel("Канал участников", owner, "Group")!;

        Channels.AddChannelMemberToChannel(channelId, member);
        Assert.True(Channels.IsChannelMember(channelId, member));

        var members = Channels.GetChannelMembers(channelId);
        Assert.Equal(2, members.Count);
        Assert.Contains(members, m => m.UserId == owner && m.Role == "Owner" && m.DisplayName == "User" && !string.IsNullOrEmpty(m.Username));
        Assert.Contains(members, m => m.UserId == member && m.Role == "Member");

        Channels.RemoveChannelMemberFromChannel(channelId, member);
        Assert.False(Channels.IsChannelMember(channelId, member));
    }

    [Fact]
    public void CreateChannel_BroadcastType_PersistsType()
    {
        int ownerId = RegisterTestUser("chtype@test.local");

        string group = Channels.CreateChannel("Группа проекта", ownerId, "Group")!;
        string channel = Channels.CreateChannel("Канал анонсов", ownerId, "Channel")!;

        Assert.Equal("Group", Channels.GetChannelType(group));
        Assert.Equal("Channel", Channels.GetChannelType(channel));
    }

    [Fact]
    public void ChannelMemberRole_AdminAppointmentAndRevoke()
    {
        int owner = RegisterTestUser("chrole-owner@test.local");
        int member = RegisterTestUser("chrole-member@test.local");
        string channelId = Channels.CreateChannel("Канал админов", owner, "Channel")!;
        Channels.AddChannelMemberToChannel(channelId, member);

        Assert.Null(Channels.GetChannelMemberRole(channelId, 9999)); // не участник
        Assert.Equal("Member", Channels.GetChannelMemberRole(channelId, member));
        Assert.Equal("Owner", Channels.GetChannelMemberRole(channelId, owner));

        Channels.SetChannelMemberRole(channelId, member, "Admin");
        Assert.Equal("Admin", Channels.GetChannelMemberRole(channelId, member));

        Channels.SetChannelMemberRole(channelId, member, "Member");
        Assert.Equal("Member", Channels.GetChannelMemberRole(channelId, member));
    }

    [Fact]
    public void GetUserChannels_ReturnsTypeAndMyRole()
    {
        int owner = RegisterTestUser("gucr-owner@test.local");
        int member = RegisterTestUser("gucr-member@test.local");
        string channelId = Channels.CreateChannel("Канал списка", owner, "Channel")!;
        Channels.AddChannelMemberToChannel(channelId, member);

        var ownerView = Channels.GetUserChannels(owner).Single(c => c.Id == channelId);
        var memberView = Channels.GetUserChannels(member).Single(c => c.Id == channelId);
        Assert.Equal("Channel", ownerView.Type);
        Assert.Equal("Owner", ownerView.MyRole);
        Assert.Equal("Member", memberView.MyRole);
    }

    [Fact]
    public void GetUserChannels_ReturnsOnlyChannelsUserBelongsTo()
    {
        int owner = RegisterTestUser("guc-owner@test.local");
        int outsider = RegisterTestUser("guc-outsider@test.local");
        int member = RegisterTestUser("guc-member@test.local");
        string channelId = Channels.CreateChannel("Список каналов", owner, "Group")!;
        Channels.AddChannelMemberToChannel(channelId, member);

        var ownerChannels = Channels.GetUserChannels(owner);
        Assert.Single(ownerChannels);
        Assert.Equal("Список каналов", ownerChannels[0].Name);
        Assert.Equal(owner, ownerChannels[0].OwnerId);
        Assert.Equal(2, ownerChannels[0].MembersCount); // владелец + добавленный участник

        Assert.Equal([channelId], Channels.GetUserChannelIds(member));
        Assert.Empty(Channels.GetUserChannels(outsider));
        Assert.Empty(Channels.GetUserChannelIds(outsider));
    }

    [Fact]
    public void ChannelKeys_SaveGetAndUpdate()
    {
        int ownerId = RegisterTestUser("ckey@test.local");
        string channelId = Channels.CreateChannel("Канал ключей", ownerId, "Group")!;

        Assert.Null(Channels.GetChannelKey(channelId, ownerId));

        Channels.SaveChannelKey(channelId, ownerId, version: 1, encryptedKey: "rsaWrappedKeyV1");
        var key = Channels.GetChannelKey(channelId, ownerId);
        Assert.Equal((1L, "rsaWrappedKeyV1"), key);

        Channels.SaveChannelKey(channelId, ownerId, version: 2, encryptedKey: "rsaWrappedKeyV2");
        Assert.Equal((2L, "rsaWrappedKeyV2"), Channels.GetChannelKey(channelId, ownerId));
    }

    [Fact]
    public void DeleteUserFromAllChannels_RemovesMembershipAndListsAffected()
    {
        int owner = RegisterTestUser("dall-owner@test.local");
        int member = RegisterTestUser("dall-member@test.local");
        string ch1 = Channels.CreateChannel("Канал А", owner, "Group")!;
        string ch2 = Channels.CreateChannel("Канал Б", owner, "Group")!;
        Channels.AddChannelMemberToChannel(ch1, member);
        Channels.AddChannelMemberToChannel(ch2, member);

        var affected = Channels.DeleteUserFromAllChannels(member);

        Assert.Equal(new[] { ch1, ch2 }.OrderBy(x => x).ToArray(), affected.OrderBy(x => x).ToArray());
        Assert.False(Channels.IsChannelMember(ch1, member));
        Assert.False(Channels.IsChannelMember(ch2, member));
        Assert.True(Channels.IsChannelMember(ch1, owner)); // владелец не тронут
    }
}
