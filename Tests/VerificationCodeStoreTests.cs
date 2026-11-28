using SecureChat.Core;
using SecureChat.Server;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты хранилища кодов подтверждения в памяти: single-use, TTL, анти-брутфорс
/// через RateLimiter (5 попыток/10 мин, успех сбрасывает), нормализация email.
/// </summary>
public class VerificationCodeStoreTests
{
    private readonly VerificationCodeStore _store =
        new(new RateLimiter());

    [Fact]
    public void VerifyAndConsume_ValidCode_ConsumedOnce()
    {
        _store.Save("code@test.local", "123456", TimeSpan.FromMinutes(10));

        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume("code@test.local", "123456"));
        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("code@test.local", "123456"));
    }

    [Fact]
    public void VerifyAndConsume_WrongCode_ReturnsInvalid()
    {
        _store.Save("wrong@test.local", "111111", TimeSpan.FromMinutes(10));
        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("wrong@test.local", "222222"));
    }

    [Fact]
    public void VerifyAndConsume_UnknownEmail_ReturnsInvalid() =>
        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("nocode@test.local", "123456"));

    [Fact]
    public void VerifyAndConsume_ExpiredTtl_ReturnsExpired()
    {
        _store.Save("expired@test.local", "333333", TimeSpan.FromMinutes(-1));
        Assert.Equal(CodeVerifyResult.Expired, _store.VerifyAndConsume("expired@test.local", "333333"));
    }

    [Fact]
    public void VerifyAndConsume_EmailNormalization_TrimsAndLowercases()
    {
        _store.Save("  Norm@Test.Local  ", "444444", TimeSpan.FromMinutes(10));
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume("norm@test.local", " 444444 "));
    }

    [Fact]
    public void Save_NewCode_ReplacesPrevious()
    {
        _store.Save("reissue@test.local", "111111", TimeSpan.FromMinutes(10));

        _store.Save("reissue@test.local", "222222", TimeSpan.FromMinutes(10));

        Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume("reissue@test.local", "111111"));
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume("reissue@test.local", "222222"));
    }

    [Fact]
    public void PeekCode_ReturnsActiveCode_AndNullForExpired()
    {
        Assert.Null(_store.PeekCode("peek@test.local"));

        _store.Save("peek@test.local", "555555", TimeSpan.FromMinutes(10));
        Assert.Equal("555555", _store.PeekCode("peek@test.local"));

        _store.Save("peek@test.local", "666666", TimeSpan.FromMinutes(-1));
        Assert.Null(_store.PeekCode("peek@test.local"));
    }

    [Fact]
    public void VerifyAndConsume_BlocksAfterMaxFailedAttempts()
    {
        string email = "brutecode@test.local";
        _store.Save(email, "999999", TimeSpan.FromMinutes(10));

        // 5 неудачных попыток (лимит ProtocolLimits.MaxVerificationCodeAttempts)
        for (int i = 0; i < 5; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume(email, "000000"));

        // шестая — Blocked, даже если код внезапно угадан
        Assert.Equal(CodeVerifyResult.Blocked, _store.VerifyAndConsume(email, "999999"));
    }

    [Fact]
    public void VerifyAndConsume_SuccessfulCheck_ResetsAttemptCounter()
    {
        string email = "codeReset@test.local";
        _store.Save(email, "111222", TimeSpan.FromMinutes(10));

        for (int i = 0; i < 4; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume(email, "000000"));

        // успех сбрасывает счётчик неудач
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume(email, "111222"));

        // после сброса снова доступны полные 5 попыток: пятая неудача — ещё Invalid,
        // без сброса она была бы Blocked (4 неудачи до успеха + 5 = 9 > лимита)
        _store.Save(email, "333444", TimeSpan.FromMinutes(10));
        for (int i = 0; i < 5; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume(email, "000000"));
        Assert.Equal(CodeVerifyResult.Blocked, _store.VerifyAndConsume(email, "333444"));
    }

    [Fact]
    public void VerifyAndConsume_AttemptsArePerEmail()
    {
        string emailA = "codeBruteA@test.local";
        string emailB = "codeBruteB@test.local";
        _store.Save(emailA, "111111", TimeSpan.FromMinutes(10));
        _store.Save(emailB, "222222", TimeSpan.FromMinutes(10));

        for (int i = 0; i < 5; i++)
            Assert.Equal(CodeVerifyResult.Invalid, _store.VerifyAndConsume(emailA, "000000"));

        Assert.Equal(CodeVerifyResult.Blocked, _store.VerifyAndConsume(emailA, "111111"));
        Assert.Equal(CodeVerifyResult.Valid, _store.VerifyAndConsume(emailB, "222222")); // другой email не затронут
    }
}
