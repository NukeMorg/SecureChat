using SecureChat.Server;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты <see cref="VerificationCodeStore"/>: single-use, TTL, нормализация и анти-брутфорс.</summary>
public class VerificationCodeStoreTests
{
    private readonly VerificationCodeStore _store = new(new RateLimiter());

    [Fact]
    public void VerifyAndConsume_SingleUse_AndEmailNormalization()
    {
        _store.Save("  Norm@Test.Local  ", "444444", TimeSpan.FromMinutes(10));

        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("norm@test.local", "000000"));
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume("norm@test.local", " 444444 "));
        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("norm@test.local", "444444"));
        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("unknown@test.local", "123456"));
    }

    [Fact]
    public void Save_ReplacesPrevious_AndExpiredReturnsExpired()
    {
        _store.Save("reissue@test.local", "111111", TimeSpan.FromMinutes(10));
        _store.Save("reissue@test.local", "222222", TimeSpan.FromMinutes(10));
        Assert.Equal("222222", _store.PeekCode("reissue@test.local"));
        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("reissue@test.local", "111111"));
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume("reissue@test.local", "222222"));

        _store.Save("expired@test.local", "333333", TimeSpan.FromMinutes(-1));
        Assert.Null(_store.PeekCode("expired@test.local"));
        Assert.Equal(CodeVerifyResult.Expired, _store.VerifyAndConsume("expired@test.local", "333333"));
    }

    [Fact]
    public void VerifyAndConsume_BlocksAfterMaxAttempts_PerEmail()
    {
        _store.Save("a@test.local", "111111", TimeSpan.FromMinutes(10));
        _store.Save("b@test.local", "222222", TimeSpan.FromMinutes(10));

        for (int i = 0; i < 5; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("a@test.local", "000000"));

        Assert.Equal(CodeVerifyResult.Blocked, _store.VerifyAndConsume("a@test.local", "111111"));
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume("b@test.local", "222222"));
    }

    [Fact]
    public void VerifyAndConsume_SuccessResetsAttemptCounter()
    {
        string email = "reset@test.local";
        _store.Save(email, "111222", TimeSpan.FromMinutes(10));
        for (int i = 0; i < 4; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume(email, "000000"));

        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume(email, "111222"));

        _store.Save(email, "333444", TimeSpan.FromMinutes(10));
        for (int i = 0; i < 5; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume(email, "000000"));
        Assert.Equal(CodeVerifyResult.Blocked, _store.VerifyAndConsume(email, "333444"));
    }
}
