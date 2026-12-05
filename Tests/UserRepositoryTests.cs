using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="UserRepository"/>: регистрация (включая race), аутентификация,
/// роли/бан/статус/аватар/пароль, публичные ключи, симметричные контакты.
/// </summary>
public class UserRepositoryTests : DatabaseTestBase
{
    // ---------- Регистрация и аутентификация ----------

    [Fact]
    public void RegisterUser_AssignsSequentialIds()
    {
        int user1 = RegisterTestUser("reg1@test.local", name: "Alice");
        int user2 = RegisterTestUser("reg2@test.local", name: "Bob");

        Assert.NotEqual(user1, user2);
        Assert.Equal(user1 + 1, user2); // последовательные идентификаторы
    }

    [Fact]
    public void RegisterUser_DuplicateEmail_ReturnsNull()
    {
        Assert.NotNull(Users.RegisterUser("dup@test.local", "Passw0rd!x", "alice_u", "Alice", "PK"));
        Assert.Null(Users.RegisterUser("dup@test.local", "Passw0rd!y", "bob_u", "Bob", "PK2"));
    }

    [Fact]
    public void RegisterUser_DuplicateUsernameCaseInsensitive_ReturnsNull()
    {
        Assert.NotNull(Users.RegisterUser("u1@test.local", "Passw0rd!x", "Ivan_Dev", "Ivan", "PK"));
        Assert.Null(Users.RegisterUser("u2@test.local", "Passw0rd!y", "ivan_dev", "Ivan 2", "PK2"));
    }

    [Fact]
    public async Task RegisterUser_EmptyDisplayName_DefaultsToUsername()
    {
        int? id = Users.RegisterUser("nodisp@test.local", "Passw0rd!x", "Nikita_99", "", "PK");
        Assert.NotNull(id);

        var user = await Users.GetByUsernameAsync("nikita_99");
        Assert.NotNull(user);
        Assert.Equal("nikita_99", user!.Username);
        Assert.Equal("nikita_99", user.DisplayName);
    }

    [Fact]
    public void Authenticate_CorrectCredentials_ReturnsUserAndNames()
    {
        int registered = RegisterTestUser("auth@test.local", name: "Alice Display", username: "alice_auth");

        var auth = Users.Authenticate("auth@test.local", "Passw0rd!x");

        Assert.NotNull(auth);
        Assert.Equal(registered, auth!.Value.id);
        Assert.Equal("alice_auth", auth.Value.username);
        Assert.Equal("Alice Display", auth.Value.displayName);
    }

    [Fact]
    public void Authenticate_WrongPassword_ReturnsNull()
    {
        RegisterTestUser("wrongpw@test.local");
        Assert.Null(Users.Authenticate("wrongpw@test.local", "WrongPassword9"));
    }

    [Fact]
    public void Authenticate_UnknownEmail_ReturnsNull() =>
        Assert.Null(Users.Authenticate("ghost@test.local", "Passw0rd!x"));

    [Fact]
    public void Authenticate_EmailCaseAndWhitespaceInsensitive()
    {
        RegisterTestUser("Case@Test.LOCAL");
        Assert.NotNull(Users.Authenticate("  case@test.local  ", "Passw0rd!x"));
    }

    [Fact]
    public void RegisterUser_DefaultRoleIsEmployee() =>
        Assert.Equal("Employee", Users.GetUserRole(RegisterTestUser("role@test.local")));

    // ---------- Профиль: роли, бан, статус, аватар, пароль ----------

    [Fact]
    public void SetUserRole_GetUserRole_RoundTrip()
    {
        int userId = RegisterTestUser("setrole@test.local");
        Users.SetUserRole(userId, "Admin");
        Assert.Equal("Admin", Users.GetUserRole(userId));
        Users.SetUserRole(userId, "Employee");
        Assert.Equal("Employee", Users.GetUserRole(userId));
    }

    [Fact]
    public void SetUserActive_BanAndUnban()
    {
        int userId = RegisterTestUser("ban@test.local");

        Users.SetUserActive(userId, false);
        Assert.False(Users.IsUserActive(userId));

        Users.SetUserActive(userId, true);
        Assert.True(Users.IsUserActive(userId));
    }

    [Fact]
    public void SetUserStatus_GetUserStatus_RoundTrip()
    {
        int userId = RegisterTestUser("status@test.local");
        Users.SetUserStatus(userId, "В отпуске");
        Assert.Equal("В отпуске", Users.GetUserStatus(userId));
    }

    [Fact]
    public void SetAvatarPath_GetAvatarPath_RoundTrip()
    {
        int userId = RegisterTestUser("avatar@test.local");
        Assert.Null(Users.GetAvatarPath(userId));

        Users.SetAvatarPath(userId, "avatars/42.png");
        Assert.Equal("avatars/42.png", Users.GetAvatarPath(userId));

        Users.SetAvatarPath(userId, null);
        Assert.Null(Users.GetAvatarPath(userId));
    }

    [Fact]
    public void VerifyPasswordForUser_CorrectPassword_ReturnsTrueWithoutUpgrade()
    {
        var registered = Users.RegisterUser("verify@test.local", "Passw0rd!x", "verify_u", "Alice", "PK");
        Assert.NotNull(registered);

        bool ok = Users.VerifyPasswordForUser(registered!.Value, "Passw0rd!x", out string? upgradeHash);

        Assert.True(ok);
        Assert.Null(upgradeHash); // BCrypt-хэш не требует апгрейда
    }

    [Fact]
    public void VerifyPasswordForUser_WrongPassword_ReturnsFalse() =>
        Assert.False(Users.VerifyPasswordForUser(RegisterTestUser("verify2@test.local"), "bad", out _));

    [Fact]
    public void UpdatePassword_NewPasswordAuthenticates()
    {
        int userId = RegisterTestUser("updpass@test.local");
        Users.UpdatePassword(userId, "NewPassw0rd!9");

        Assert.Null(Users.Authenticate("updpass@test.local", "Passw0rd!x"));
        Assert.NotNull(Users.Authenticate("updpass@test.local", "NewPassw0rd!9"));
    }

    [Fact]
    public void UpdateDisplayName_GetDisplayName_RoundTrip()
    {
        int userId = RegisterTestUser("username@test.local", name: "Original", username: "orig_user");
        Users.UpdateDisplayName(userId, "Renamed");
        Assert.Equal("Renamed", Users.GetDisplayName(userId));
        Assert.Equal("orig_user", Users.GetUsername(userId));
    }

    [Fact]
    public async Task UsernameLookupAndSearch_WorkCaseInsensitively()
    {
        int u1 = RegisterTestUser("s1@test.local", name: "Иван", username: "ivan_dev");
        RegisterTestUser("s2@test.local", name: "Ирина", username: "irina_qa");
        RegisterTestUser("s3@test.local", name: "Борис", username: "boris_pm");

        Assert.True(await Users.IsUsernameTakenAsync("@IVAN_DEV"));
        Assert.False(await Users.IsUsernameTakenAsync("missing_user"));

        var found = await Users.GetByUsernameAsync("  @Ivan_Dev ");
        Assert.NotNull(found);
        Assert.Equal(u1, found!.Id);
        Assert.Equal("ivan_dev", found.Username);
        Assert.Equal("Иван", found.DisplayName);

        var matches = await Users.SearchByUsernameAsync("@i", 10);
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, m => m.Username == "ivan_dev");
        Assert.Contains(matches, m => m.Username == "irina_qa");
    }

    // ---------- Публичные ключи ----------

    [Fact]
    public void UserExists_And_PublicKey()
    {
        var user = RegisterTestUser("exists@test.local");
        Assert.True(Users.UserExists(user));
        Assert.False(Users.UserExists(999999));
        Assert.NotNull(Users.GetPublicKey(user));
        Assert.Null(Users.GetPublicKey(999999));
    }

    [Fact]
    public void UpdatePublicKey_GetPublicKey_RoundTrip()
    {
        int userId = RegisterTestUser("pubkey@test.local");

        Users.UpdatePublicKey(userId, "-----BEGIN PUBLIC KEY-----NEW-----END PUBLIC KEY-----");

        Assert.Equal("-----BEGIN PUBLIC KEY-----NEW-----END PUBLIC KEY-----", Users.GetPublicKey(userId));
    }

    // ---------- Контакты ----------

    [Fact]
    public void AddContact_CreatesBidirectionalLinkWithoutDuplicates()
    {
        int alice = RegisterTestUser("alice@test.local");
        int bob = RegisterTestUser("bob@test.local");

        Users.AddContact(alice, bob);
        Users.AddContact(alice, bob); // повторная попытка не должна дублировать

        Assert.Equal([bob], Users.GetContactIds(alice));
        Assert.Equal([alice], Users.GetContactIds(bob));
    }

    [Fact]
    public void RemoveContact_RemovesOnlyForCaller()
    {
        int alice = RegisterTestUser("alice2@test.local");
        int bob = RegisterTestUser("bob2@test.local");
        Users.AddContact(alice, bob);

        Users.RemoveContact(alice, bob);

        Assert.Empty(Users.GetContactIds(alice));
        Assert.Equal([alice], Users.GetContactIds(bob));
    }
}
