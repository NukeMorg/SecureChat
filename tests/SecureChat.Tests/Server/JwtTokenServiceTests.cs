using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SecureChat.Server.Auth;
using SecureChat.Server.Configuration;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="JwtTokenService"/>: выпуск/валидация (HS256), claims и отклонение подделок.</summary>
public class JwtTokenServiceTests
{
    private static JwtOptions BuildOptions(string secret = "", string issuer = "SecureChat.Server") => new()
    {
        Secret = secret,
        Issuer = issuer,
        Audience = "SecureChat.Client",
        LifetimeDays = 7
    };

    private static IJwtTokenService CreateService(JwtOptions options) =>
        new JwtTokenService(Options.Create(options));

    [Fact]
    public void Issue_Validate_RoundTrip_PreservesClaimsAndLifetime()
    {
        var service = CreateService(BuildOptions());
        var issued = service.Issue(42, "Alice", "Admin");

        Assert.InRange((issued.ExpiresAtUtc - DateTime.UtcNow).TotalDays, 6.9, 7.01);
        var info = service.Validate(issued.Token);
        Assert.NotNull(info);
        Assert.Equal(42, info!.UserId);
        Assert.Equal(issued.Jti, info.Jti);
        Assert.Equal("Alice", info.UserName);
        Assert.Equal("Admin", info.Role);
    }

    [Fact]
    public void Validate_TamperedOrMalformedToken_ReturnsNull()
    {
        var service = CreateService(BuildOptions());
        var issued = service.Issue(1, "A", "Employee");

        int pos = issued.Token.IndexOf('.') + 2;
        var chars = issued.Token.ToCharArray();
        chars[pos] = chars[pos] == 'A' ? 'B' : 'A';

        Assert.Null(service.Validate(new string(chars)));
        Assert.Null(service.Validate(""));
        Assert.Null(service.Validate("not-a-jwt"));
    }

    [Fact]
    public void Validate_ExpiredToken_ReturnsNull()
    {
        var service = CreateService(BuildOptions());
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtTokenService.DevelopmentSecret));
        var jwt = new JwtSecurityToken(
            issuer: "SecureChat.Server",
            audience: "SecureChat.Client",
            claims: [new Claim("sub", "1"), new Claim("jti", Guid.NewGuid().ToString("N"))],
            notBefore: DateTime.UtcNow.AddDays(-2),
            expires: DateTime.UtcNow.AddDays(-1),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        Assert.Null(service.Validate(new JwtSecurityTokenHandler().WriteToken(jwt)));
    }

    [Fact]
    public void Validate_WrongIssuerOrSecret_ReturnsNull()
    {
        var service = CreateService(BuildOptions(secret: "correct-secret-correct-secret-correct-1234", issuer: "SecureChat.Server"));
        var wrongIssuer = CreateService(BuildOptions(secret: "correct-secret-correct-secret-correct-1234", issuer: "Other.Issuer"));
        var wrongSecret = CreateService(BuildOptions(secret: "rogue-secret-rogue-secret-rogue-secret-123456"));

        Assert.Null(service.Validate(wrongIssuer.Issue(1, "A", "Employee").Token));
        Assert.Null(service.Validate(wrongSecret.Issue(1, "A", "Employee").Token));
    }
}
