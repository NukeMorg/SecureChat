using SecureChat.Client.Models;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты моделей списка чатов (<see cref="ChannelItem"/> и <see cref="ContactItem"/>).</summary>
public class ModelsTests
{
    [Theory]
    [InlineData(0, "")]
    [InlineData(7, "● 7")]
    [InlineData(99, "● 99")]
    [InlineData(150, "● 99+")]
    public void ChannelItem_UnreadBadge_CapsAt99Plus(int count, string expectedBadge)
    {
        var item = new ChannelItem { Id = "ch-1", UnreadCount = count };
        Assert.Equal(expectedBadge, item.UnreadBadge);
        Assert.Equal(count > 99 ? "99+" : count.ToString(), item.UnreadCountDisplay);
    }

    [Theory]
    [InlineData("Channel", "Member", false, false)]
    [InlineData("Channel", "Admin", true, true)]
    [InlineData("Group", "Member", true, false)]
    public void ChannelItem_Permissions_FollowTypeAndRole_AndNotifyOnChange(
        string type, string role, bool canPost, bool isManager)
    {
        var item = new ChannelItem { Id = "ch-1", Type = type, MyRole = role };
        Assert.Equal(canPost, item.CanPost);
        Assert.Equal(isManager, item.IsChannelManager);

        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");
        item.MyRole = "Owner";
        Assert.True(item.CanPost);
        Assert.True(item.IsChannelManager);
        Assert.Contains(nameof(ChannelItem.CanPost), changed);
    }

    [Fact]
    public void ContactItem_NameFallbackAndProfileNotifications()
    {
        Assert.Equal("User 12", new ContactItem { Id = 12 }.Name);
        Assert.Equal("User 7", new ContactItem { Id = 7, RawName = "   " }.Name);

        var item = new ContactItem { Id = 9, Username = "ivan_petrov" };
        Assert.Equal("@ivan_petrov", item.Name);

        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");
        item.RawName = "Иван Петров";
        Assert.Equal("Иван Петров", item.Name);
        Assert.Equal("@ivan_petrov", item.UsernameTag);
        Assert.Contains(nameof(ContactItem.Name), changed);
    }

    [Fact]
    public void ContactItem_UnreadBadge_CapsAndNotifies()
    {
        var item = new ContactItem { Id = 1, UnreadCount = 0 };
        Assert.Equal("", item.UnreadBadge);

        item.UnreadCount = 120;
        Assert.Equal("99+", item.UnreadCountDisplay);
        Assert.Equal("● 99+", item.UnreadBadge);
    }
}
