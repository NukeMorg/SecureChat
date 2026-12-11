using SecureChat.Client.Models;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты элемента списка чатов: отображается имя, заданное пользователем в профиле,
/// с fallback на "User {Id}", если имя пустое (UI не должен показывать пустую строку).
/// </summary>
public class ContactItemTests
{
    [Fact]
    public void Name_ReturnsProfileName()
    {
        var item = new ContactItem { Id = 5, RawName = "Моргавчук Никита" };
        Assert.Equal("Моргавчук Никита", item.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_EmptyRawName_FallsBackToUserId(string rawName)
    {
        var item = new ContactItem { Id = 7, RawName = rawName };
        Assert.Equal("User 7", item.Name);
    }

    [Fact]
    public void Name_DefaultRawName_FallsBackToUserId()
    {
        // Без профиля (например, сообщение от не-контакта до ответа сервера)
        var item = new ContactItem { Id = 12 };
        Assert.Equal("User 12", item.Name);
    }

    [Fact]
    public void RawName_Update_RaisesNameChanged()
    {
        // Обновление имени из профиля (UserProfileUpdated) должно перерисовать список
        var item = new ContactItem { Id = 3, RawName = "Старое имя" };
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");

        item.RawName = "Новое имя";

        Assert.Equal("Новое имя", item.Name);
        Assert.Contains(nameof(ContactItem.Name), changed);
        Assert.Contains(nameof(ContactItem.RawName), changed);
    }

    [Fact]
    public void Username_And_UsernameTag_UpdateAndFallback()
    {
        var item = new ContactItem { Id = 9, Username = "ivan_petrov" };

        Assert.Equal("@ivan_petrov", item.Name);
        Assert.Equal("@ivan_petrov", item.UsernameTag);

        item.RawName = "Иван Петров";
        Assert.Equal("Иван Петров", item.Name);
        Assert.Equal("@ivan_petrov", item.UsernameTag);
    }

    // ---------- Бейдж непрочитанных: сокращение до «99+» ----------

    [Theory]
    [InlineData(0, "0")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(250, "99+")]
    public void UnreadCountDisplay_CapsAt99Plus(int count, string expected)
    {
        var item = new ContactItem { Id = 1, UnreadCount = count };
        Assert.Equal(expected, item.UnreadCountDisplay);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(5, "● 5")]
    [InlineData(150, "● 99+")]
    public void UnreadBadge_HidesZero_AndUsesCappedCount(int count, string expected)
    {
        var item = new ContactItem { Id = 1, UnreadCount = count };
        Assert.Equal(expected, item.UnreadBadge);
    }

    [Fact]
    public void UnreadCount_Change_RaisesBadgeNotifications()
    {
        var item = new ContactItem { Id = 1, UnreadCount = 3 };
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");

        item.UnreadCount = 120;

        Assert.Equal("99+", item.UnreadCountDisplay);
        Assert.Contains(nameof(ContactItem.UnreadCountDisplay), changed);
        Assert.Contains(nameof(ContactItem.UnreadBadge), changed);
    }
}
