using System.Security.Cryptography;
using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты валидаторов протокола и согласованности лимитов.</summary>
public class ValidatorsTests
{
    [Theory]
    [InlineData("user@gmail.com", true)]
    [InlineData("a_b%c+d@sub.domain.org", true)]
    [InlineData("no-at-sign", false)]
    [InlineData("two@@at.com", false)]
    [InlineData("user@nodot", false)]
    [InlineData("кириллица@маил.рф", false)]
    public void IsValidEmail_ValidatesFormat(string email, bool expected) =>
        Assert.Equal(expected, Validators.IsValidEmail(email));

    [Theory]
    [InlineData("Passw0rd", true)]
    [InlineData("A1", false)]
    [InlineData("abcdefgh", false)]
    [InlineData("12345678", false)]
    public void IsValidPassword_EnforcesPolicy(string password, bool expected) =>
        Assert.Equal(expected, Validators.IsValidPassword(password));

    [Fact]
    public void DisplayName_And_MessageText_CheckLengthAndControls()
    {
        Assert.True(Validators.IsValidDisplayName("Иван Петров"));
        Assert.False(Validators.IsValidDisplayName("   "));
        Assert.False(Validators.IsValidDisplayName(new string('a', 101)));

        Assert.False(Validators.HasControlCharacters("текст\nс переносом\tи табом"));
        Assert.True(Validators.HasControlCharacters("bad\x01char"));

        Assert.True(Validators.IsValidMessageText("Привет!"));
        Assert.False(Validators.IsValidMessageText(""));
        Assert.False(Validators.IsValidMessageText(new string('x', 4001)));
        Assert.False(Validators.IsValidMessageText("bad\x02"));
    }

    [Theory]
    [InlineData("  @Ivan_Petrov  ", "ivan_petrov")]
    [InlineData("@ALICE", "alice")]
    [InlineData("   ", "")]
    public void NormalizeUsername_TrimsAtSignAndLowercases(string input, string expected) =>
        Assert.Equal(expected, Validators.NormalizeUsername(input));

    [Theory]
    [InlineData("ivan_petrov", true)]
    [InlineData("a12", true)]
    [InlineData("ab", false)]
    [InlineData("123456", false)]
    [InlineData("ivan-petrov", false)]
    [InlineData("иван", false)]
    public void ValidateUsername_ChecksPattern(string username, bool expected) =>
        Assert.Equal(expected, Validators.ValidateUsername(username));

    [Fact]
    public void IsValidRsaPublicKey_AcceptsSpki2048_RejectsPrivateSpoofedShortAndGarbage()
    {
        using var rsa2048 = RSA.Create(2048);
        Assert.True(Validators.IsValidRsaPublicKey(rsa2048.ExportSubjectPublicKeyInfoPem()));
        Assert.False(Validators.IsValidRsaPublicKey(rsa2048.ExportPkcs8PrivateKeyPem()));
        Assert.False(Validators.IsValidRsaPublicKey(rsa2048.ExportRSAPrivateKeyPem()));
        Assert.False(Validators.IsValidRsaPublicKey(
            rsa2048.ExportPkcs8PrivateKeyPem().Replace("PRIVATE KEY", "PUBLIC KEY")));

        using var rsa1024 = RSA.Create(1024);
        Assert.False(Validators.IsValidRsaPublicKey(rsa1024.ExportSubjectPublicKeyInfoPem()));
        Assert.False(Validators.IsValidRsaPublicKey("garbage"));
        Assert.False(Validators.IsValidRsaPublicKey(null));
    }

    [Fact]
    public void MaxCipherBase64File_CoversMaxFileBytes()
    {
        long base64Length = 4 * ((ProtocolLimits.MaxFileBytes + 2) / 3);
        Assert.True(ProtocolLimits.MaxCipherBase64File >= base64Length);
    }
}
