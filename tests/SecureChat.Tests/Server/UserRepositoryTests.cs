using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="UserRepository"/>: регистрация, аутентификация, профиль/роли/бан,
/// смена пароля, поиск по Username, публичные ключи и контакты.
/// </summary>
public class UserRepositoryTests : DatabaseTestBase
{
    [Fact]
    public async Task RegisterUser_AssignsSequentialIds_RejectsDuplicates_AndDefaultsDisplayName()
    {
        int u1 = RegisterTestUser("reg1@test.local", name: "Alice", username: "Alice_Dev");
        int u2 = RegisterTestUser("reg2@test.local", name: "", username: "Nikita_99");

        Assert.Equal(u1 + 1, u2);
        Assert.Equal("Employee", Users.GetUserRole(u1));
        Assert.Null(Users.RegisterUser("reg1@test.local", "Passw0rd!y", "other_u", "Bob", "PK2"));
        Assert.Null(Users.RegisterUser("reg3@test.local", "Passw0rd!y", "alice_dev", "Dup", "PK3"));

        var nikita = await Users.GetByUsernameAsync("nikita_99");
        Assert.NotNull(nikita);
        Assert.Equal("nikita_99", nikita!.DisplayName);
    }

    [Fact]
    public void Authenticate_ValidatesCredentialsCaseInsensitively_AndRejectsInvalid()
    {
        int id = RegisterTestUser("Case@Test.LOCAL", name: "Alice Display", username: "alice_auth");

        var ok = Users.Authenticate("  case@test.local  ", "Passw0rd!x");
        Assert.NotNull(ok);
        Assert.Equal(id, ok!.Value.id);
        Assert.Equal("alice_auth", ok.Value.username);
        Assert.Equal("Alice Display", ok.Value.displayName);

        Assert.Null(Users.Authenticate("case@test.local", "WrongPassword9"));
        Assert.Null(Users.Authenticate("ghost@test.local", "Passw0rd!x"));
    }

    [Fact]
    public void Profile_RoleBanStatusAvatarAndDisplayName_RoundTrip()
    {
        int userId = RegisterTestUser("profile@test.local", name: "Original", username: "orig_user");

        Users.SetUserRole(userId, "Admin");
        Assert.Equal("Admin", Users.GetUserRole(userId));
        Users.SetUserRole(userId, "Employee");
        Assert.Equal("Employee", Users.GetUserRole(userId));

        Users.SetUserActive(userId, false);
        Assert.False(Users.IsUserActive(userId));
        Users.SetUserActive(userId, true);
        Assert.True(Users.IsUserActive(userId));

        Users.SetUserStatus(userId, "В отпуске");
        Assert.Equal("В отпуске", Users.GetUserStatus(userId));

        Assert.Null(Users.GetAvatarPath(userId));
        Users.SetAvatarPath(userId, "avatars/42.png");
        Assert.Equal("avatars/42.png", Users.GetAvatarPath(userId));
        Users.SetAvatarPath(userId, null);
        Assert.Null(Users.GetAvatarPath(userId));

        Users.UpdateDisplayName(userId, "Renamed");
        Assert.Equal("Renamed", Users.GetDisplayName(userId));
        Assert.Equal("orig_user", Users.GetUsername(userId));
    }

    [Fact]
    public void Password_VerifyAndUpdate_RoundTrip()
    {
        int userId = RegisterTestUser("pw@test.local");

        Assert.True(Users.VerifyPasswordForUser(userId, "Passw0rd!x", out string? upgradeHash));
        Assert.Null(upgradeHash);
        Assert.False(Users.VerifyPasswordForUser(userId, "bad", out _));

        Users.UpdatePassword(userId, "NewPassw0rd!9");
        Assert.Null(Users.Authenticate("pw@test.local", "Passw0rd!x"));
        Assert.NotNull(Users.Authenticate("pw@test.local", "NewPassw0rd!9"));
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

        var matches = await Users.SearchByUsernameAsync("@i", 10);
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, m => m.Username == "ivan_dev");
        Assert.Contains(matches, m => m.Username == "irina_qa");
    }

    [Fact]
    public void PublicKey_GetAndUpdate_RoundTrip()
    {
        int userId = RegisterTestUser("pubkey@test.local");
        Assert.True(Users.UserExists(userId));
        Assert.False(Users.UserExists(999999));
        Assert.Null(Users.GetPublicKey(999999));

        const string newPk = "-----BEGIN PUBLIC KEY-----NEW-----END PUBLIC KEY-----";
        Users.UpdatePublicKey(userId, newPk);
        Assert.Equal(newPk, Users.GetPublicKey(userId));
    }

    [Fact]
    public void Contacts_AddIsBidirectional_RemoveIsPerCaller()
    {
        int alice = RegisterTestUser("alice@test.local");
        int bob = RegisterTestUser("bob@test.local");

        Users.AddContact(alice, bob);
        Users.AddContact(alice, bob);
        Assert.Equal([bob], Users.GetContactIds(alice));
        Assert.Equal([alice], Users.GetContactIds(bob));

        Users.RemoveContact(alice, bob);
        Assert.Empty(Users.GetContactIds(alice));
        Assert.Equal([alice], Users.GetContactIds(bob));
    }
}
