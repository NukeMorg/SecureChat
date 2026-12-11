using SecureChat.Client.Models;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты модели канала/группы: бейдж непрочитанных (сокращение до «99+») и права,
/// вычисляемые из роли — CanPost/IsChannelManager должны учитывать Admin наравне с Owner
/// и пересчитываться сразу при смене MyRole (SignalR-событие ChannelMemberRoleChanged),
/// без перезахода в клиент.
/// </summary>
public class ChannelItemTests
{
    // ---------- Бейдж непрочитанных ----------

    [Theory]
    [InlineData(0, "0")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(250, "99+")]
    public void UnreadCountDisplay_CapsAt99Plus(int count, string expected)
    {
        var item = new ChannelItem { Id = "ch-1", UnreadCount = count };
        Assert.Equal(expected, item.UnreadCountDisplay);
    }

    [Fact]
    public void UnreadBadge_HidesZero_AndUsesCappedCount()
    {
        var item = new ChannelItem { Id = "ch-1" };
        Assert.Equal("", item.UnreadBadge);

        item.UnreadCount = 7;
        Assert.Equal("● 7", item.UnreadBadge);

        item.UnreadCount = 150;
        Assert.Equal("● 99+", item.UnreadBadge);
    }

    // ---------- Права из роли ----------

    [Theory]
    [InlineData("Channel", "Member", false)]
    [InlineData("Channel", "Admin", true)]
    [InlineData("Channel", "Owner", true)]
    [InlineData("Group", "Member", true)]
    [InlineData("Group", "Admin", true)]
    public void CanPost_FollowsRoleForBroadcastChannels(string type, string role, bool expected)
    {
        var item = new ChannelItem { Id = "ch-1", Type = type, MyRole = role };
        Assert.Equal(expected, item.CanPost);
    }

    [Theory]
    [InlineData("Member", false)]
    [InlineData("Admin", true)]
    [InlineData("Owner", true)]
    public void IsChannelManager_FollowsRole(string role, bool expected)
    {
        var item = new ChannelItem { Id = "ch-1", Type = "Group", MyRole = role };
        Assert.Equal(expected, item.IsChannelManager);
    }

    [Fact]
    public void MyRole_Change_RaisesRightsNotifications_Immediately()
    {
        // канал-трансляция: обычный участник писать не может
        var item = new ChannelItem { Id = "ch-1", Type = "Channel", MyRole = "Member" };
        Assert.False(item.CanPost);
        Assert.False(item.IsChannelManager);

        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");

        // назначение админа приходит по событию — права должны обновиться без перезахода
        item.MyRole = "Admin";

        Assert.True(item.CanPost);
        Assert.True(item.IsChannelManager);
        Assert.Contains(nameof(ChannelItem.CanPost), changed);
        Assert.Contains(nameof(ChannelItem.IsChannelManager), changed);
    }
}
