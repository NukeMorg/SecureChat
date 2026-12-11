using SecureChat.Security;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты маскирования PII (email, телефон, токен).</summary>
public class PiiMaskerTests
{
    [Fact]
    public void Email_MasksLocalPart_AndHandlesBrokenInput()
    {
        Assert.Equal("u***@company.com", PiiMasker.Email("user@company.com"));
        Assert.Equal("***", PiiMasker.Email("garbage"));
        Assert.Equal("***", PiiMasker.Email("@nodomain"));
        Assert.Equal("", PiiMasker.Email(""));
    }

    [Fact]
    public void Phone_And_Token_MaskSensitiveParts()
    {
        string phone = PiiMasker.Phone("+7 912 345-67-89");
        Assert.Equal("*********89", phone);
        Assert.DoesNotContain("345", phone);

        Assert.Equal("abcd***mnop", PiiMasker.Token("abcdefghijklmnop"));
        Assert.Equal("***", PiiMasker.Token("short"));
        Assert.Equal("", PiiMasker.Token(""));
    }
}
