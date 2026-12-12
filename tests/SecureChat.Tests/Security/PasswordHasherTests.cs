using System.Security.Cryptography;
using SecureChat.Security;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты хэширования паролей (BCrypt cost 12 + легаси PBKDF2 и устойчивость к битым данным).</summary>
public class PasswordHasherTests
{
    [Fact]
    public void HashAndVerify_UsesBcryptCost12WithUniqueSalts()
    {
        string h1 = PasswordHasher.Hash("Passw0rd");
        string h2 = PasswordHasher.Hash("Passw0rd");

        Assert.StartsWith("$2", h1);
        Assert.Contains("$12$", h1);
        Assert.NotEqual(h1, h2);
        Assert.True(PasswordHasher.Verify("Passw0rd", h1));
        Assert.False(PasswordHasher.Verify("passw0rd", h1));
    }

    [Fact]
    public void VerifyAny_UpgradesLegacyPbkdf2_AndSkipsUpgradeForBcrypt()
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        string saltB64 = Convert.ToBase64String(salt);
        using var pbkdf2 = new Rfc2898DeriveBytes("Legacy1a", salt, 10000, HashAlgorithmName.SHA256);
        string legacyHash = Convert.ToBase64String(pbkdf2.GetBytes(32));

        Assert.True(PasswordHasher.VerifyLegacy("Legacy1a", legacyHash, saltB64));
        Assert.False(PasswordHasher.VerifyLegacy("WrongPass", legacyHash, saltB64));

        Assert.True(PasswordHasher.VerifyAny("Legacy1a", legacyHash, saltB64, out string? upgraded));
        Assert.NotNull(upgraded);
        Assert.True(PasswordHasher.Verify("Legacy1a", upgraded));

        Assert.True(PasswordHasher.VerifyAny("Legacy1a", upgraded!, "", out string? noUpgrade));
        Assert.Null(noUpgrade);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("password", "corrupted-hash", "invalid-base64-salt")]
    public void Verify_WithCorruptedData_ReturnsFalseWithoutException(string password, string hash, string salt)
    {
        Assert.False(PasswordHasher.VerifyLegacy(password, hash, salt));
        Assert.False(PasswordHasher.VerifyAny(password, hash, salt, out string? newHash));
        Assert.Null(newHash);
    }
}
