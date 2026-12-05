using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты валидаторов: email, пароль, имя, управляющие символы.</summary>
public class ValidatorsTests
{
    [Theory]
    [InlineData("user@gmail.com")]
    [InlineData("first.last@company.com")]
    [InlineData("a_b%c+d@sub.domain.org")]
    public void IsValidEmail_AcceptsValidEmails(string email) =>
        Assert.True(Validators.IsValidEmail(email));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-at-sign")]
    [InlineData("two@@at.com")]
    [InlineData("@nodomain.com")]
    [InlineData("user@nodot")]
    [InlineData("user@.com")]
    [InlineData("кириллица@маил.рф")]
    public void IsValidEmail_RejectsInvalidEmails(string email) =>
        Assert.False(Validators.IsValidEmail(email));

    [Theory]
    [InlineData("Passw0rd")]
    [InlineData("abcdefg1")]
    [InlineData("12345678a")]
    public void IsValidPassword_AcceptsStrongEnough(string password) =>
        Assert.True(Validators.IsValidPassword(password));

    [Theory]
    [InlineData("")]
    [InlineData("A1")]           // короче 8
    [InlineData("abcdefgh")]     // без цифры
    [InlineData("12345678")]     // без буквы
    public void IsValidPassword_RejectsWeak(string password) =>
        Assert.False(Validators.IsValidPassword(password));

    [Fact]
    public void IsValidDisplayName_AcceptsNormalName() =>
        Assert.True(Validators.IsValidDisplayName("Иван Петров"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsValidDisplayName_RejectsEmpty(string? name) =>
        Assert.False(Validators.IsValidDisplayName(name));

    [Fact]
    public void IsValidDisplayName_RejectsTooLong()
    {
        var longName = new string('a', 101);
        Assert.False(Validators.IsValidDisplayName(longName));
        Assert.True(Validators.IsValidDisplayName(new string('a', 100)));
    }

    [Theory]
    [InlineData("ivan", "ivan")]
    [InlineData("  @Ivan_Petrov  ", "ivan_petrov")]
    [InlineData("@ALICE", "alice")]
    [InlineData("  @  bob_1 ", "bob_1")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void NormalizeUsername_TrimsAtSignWhitespaceAndLowercases(string? input, string expected) =>
        Assert.Equal(expected, Validators.NormalizeUsername(input));

    [Theory]
    [InlineData("ivan")]
    [InlineData("ivan_petrov")]
    [InlineData("user_01")]
    [InlineData("Ivan_99")]
    [InlineData("a12")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")] // 32 символа
    public void ValidateUsername_AcceptsValid(string username) =>
        Assert.True(Validators.ValidateUsername(username));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]                              // короче 3
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")] // 33 символа
    [InlineData("123456")]                          // только цифры
    [InlineData("___")]                             // нет букв
    [InlineData("ivan petrov")]                     // пробел
    [InlineData("@ivan")]                           // символ @ до нормализации
    [InlineData("ivan-petrov")]                     // дефис запрещён
    [InlineData("иван")]                            // кириллица запрещена
    public void ValidateUsername_RejectsInvalid(string? username) =>
        Assert.False(Validators.ValidateUsername(username));

    [Fact]
    public void HasControlCharacters_DetectsControlButAllowsNewlineAndTab()
    {
        Assert.False(Validators.HasControlCharacters("обычный текст\nс переносом\tи табом"));
        Assert.True(Validators.HasControlCharacters("bad\x01char"));
        Assert.True(Validators.HasControlCharacters("null\0char"));
    }

    [Fact]
    public void IsValidMessageText_ChecksLengthAndControls()
    {
        Assert.True(Validators.IsValidMessageText("Привет!"));
        Assert.False(Validators.IsValidMessageText(""));
        Assert.False(Validators.IsValidMessageText(new string('x', 4001)));
        Assert.True(Validators.IsValidMessageText(new string('x', 4000)));
        Assert.False(Validators.IsValidMessageText("bad\x02"));
    }

    // ---------- IsValidRsaPublicKey: в слот публичного ключа не должен попасть приватный ----------

    private static System.Security.Cryptography.RSA NewRsa(int bits) => System.Security.Cryptography.RSA.Create(bits);

    [Fact]
    public void IsValidRsaPublicKey_AcceptsSpkiPublicKey()
    {
        using var rsa = NewRsa(2048);
        Assert.True(Validators.IsValidRsaPublicKey(rsa.ExportSubjectPublicKeyInfoPem()));
    }

    [Fact]
    public void IsValidRsaPublicKey_RejectsPkcs8PrivateKey()
    {
        using var rsa = NewRsa(2048);
        Assert.False(Validators.IsValidRsaPublicKey(rsa.ExportPkcs8PrivateKeyPem()));
    }

    [Fact]
    public void IsValidRsaPublicKey_RejectsPkcs1PrivateKey()
    {
        using var rsa = NewRsa(2048);
        Assert.False(Validators.IsValidRsaPublicKey(rsa.ExportRSAPrivateKeyPem()));
    }

    [Fact]
    public void IsValidRsaPublicKey_PrivateBodyUnderSpoofedPublicHeader_Rejected()
    {
        // подмена заголовка «PRIVATE KEY» → «PUBLIC KEY» не помогает:
        // тело парсится строго как SubjectPublicKeyInfo, приватная DER-структура отвергается
        using var rsa = NewRsa(2048);
        string spoofed = rsa.ExportPkcs8PrivateKeyPem().Replace("PRIVATE KEY", "PUBLIC KEY");
        Assert.False(Validators.IsValidRsaPublicKey(spoofed));
    }

    [Fact]
    public void IsValidRsaPublicKey_RejectsShortKey()
    {
        using var rsa = NewRsa(1024);
        Assert.False(Validators.IsValidRsaPublicKey(rsa.ExportSubjectPublicKeyInfoPem()));
    }

    [Theory]
    [InlineData("garbage without pem headers")]
    [InlineData("-----BEGIN PUBLIC KEY-----\nnot-base64!!!\n-----END PUBLIC KEY-----")]
    public void IsValidRsaPublicKey_RejectsGarbage(string pem) =>
        Assert.False(Validators.IsValidRsaPublicKey(pem));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsValidRsaPublicKey_RejectsEmpty(string? pem) =>
        Assert.False(Validators.IsValidRsaPublicKey(pem));
}

/// <summary>Тесты маскирования PII.</summary>
public class PiiMaskerTests
{
    [Fact]
    public void Email_MasksLocalPartKeepsDomain()
    {
        Assert.Equal("u***@company.com", SecureChat.Security.PiiMasker.Email("user@company.com"));
        Assert.Equal("a***@mail.ru", SecureChat.Security.PiiMasker.Email("admin@mail.ru"));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("@nodomain")]
    public void Email_HandlesBrokenInput(string email) =>
        Assert.Equal("***", SecureChat.Security.PiiMasker.Email(email));

    [Fact]
    public void Email_EmptyInput_YieldsEmpty() =>
        Assert.Equal("", SecureChat.Security.PiiMasker.Email(""));

    [Fact]
    public void Phone_KeepsOnlyLastTwoDigits()
    {
        string masked = SecureChat.Security.PiiMasker.Phone("+7 912 345-67-89");
        Assert.Equal("*********89", masked);
        Assert.DoesNotContain("345", masked);
    }

    [Fact]
    public void Token_ShowsOnlyEdges()
    {
        string token = "abcdefghijklmnop";
        string masked = SecureChat.Security.PiiMasker.Token(token);
        Assert.Equal("abcd***mnop", masked);
    }

    [Fact]
    public void Token_MasksShortFully() =>
        Assert.Equal("***", SecureChat.Security.PiiMasker.Token("short"));

    [Fact]
    public void Token_EmptyInput_YieldsEmpty() =>
        Assert.Equal("", SecureChat.Security.PiiMasker.Token(""));
}

/// <summary>Тесты агрегатора: один расчёт для Excel и Word.</summary>
public class ChatAggregatorTests
{
    private static ChatExportRow Row(string sender, string text, int hour) =>
        new() { Id = Guid.NewGuid().ToString(), Sender = sender, Text = text, TimestampUtc = new DateTime(2026, 1, 1, hour, 0, 0, DateTimeKind.Utc) };

    [Fact]
    public void Aggregate_ComputesTotalsTopUserAndByHour()
    {
        var stats = ChatAggregator.Aggregate(new[]
        {
            Row("Аня", "привет", 9),
            Row("Борис", "привет!", 9),
            Row("Аня", "как дела", 10),
            Row("Аня", "ок", 22)
        });

        Assert.Equal(4, stats.TotalMessages);
        Assert.Equal(2, stats.ActiveUsers);
        Assert.Equal("Аня", stats.TopUser);
        Assert.Equal(2, stats.ByHour.First(h => h.Key == "09:00").Value);
        Assert.Equal(1, stats.ByHour.First(h => h.Key == "22:00").Value);
    }

    [Fact]
    public void Aggregate_EmptyInput_YieldsZeroes()
    {
        var stats = ChatAggregator.Aggregate(Array.Empty<ChatExportRow>());
        Assert.Equal(0, stats.TotalMessages);
        Assert.Equal(0, stats.ActiveUsers);
        Assert.Equal("", stats.TopUser);
        Assert.Empty(stats.ByHour);
    }

    [Fact]
    public void Aggregate_CapsAtMaxRows()
    {
        var many = Enumerable.Range(0, ChatAggregator.MaxRows + 500)
            .Select(i => Row($"u{i % 3}", $"msg {i}", 12));
        var stats = ChatAggregator.Aggregate(many);
        Assert.Equal(ChatAggregator.MaxRows, stats.TotalMessages);
    }
}

/// <summary>Formula injection и имена файлов.</summary>
public class SanitizerTests
{
    [Theory]
    [InlineData("=cmd()", "'=cmd()")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2", "'-2")]
    [InlineData("@sum", "'@sum")]
    [InlineData("\ttab", "'\ttab")]
    [InlineData("\rcr", "'\rcr")]
    public void CellText_NeutralizesDangerousPrefixes(string input, string expected) =>
        Assert.Equal(expected, CellText.Sanitize(input));

    [Fact]
    public void CellText_KeepsSafeTextUnchanged() =>
        Assert.Equal("обычный текст", CellText.Sanitize("обычный текст"));

    [Theory]
    [InlineData("file:name?.xlsx", "filename.xlsx")]
    [InlineData("report 2026", "report 2026")]
    public void PathSanitizer_StripsInvalidCharacters(string input, string expected) =>
        Assert.Equal(expected, PathSanitizer.SanitizeFileName(input));

    [Fact]
    public void PathSanitizer_FallsBackOnEmpty() =>
        Assert.Equal("export", PathSanitizer.SanitizeFileName("???"));
}

/// <summary>
/// Path traversal-защита: имя файла приходит от отправителя — до записи на диск
/// обязано сводиться к безопасному имени в целевой папке.
/// </summary>
public class SafeFileNameTests
{
    [Theory]
    [InlineData(@"..\..\evil.exe", "evil.exe")]
    [InlineData(@"..\..\..\Windows\system32\x.dll", "x.dll")]
    [InlineData(@"C:\Users\victim\Desktop\report.docx", "report.docx")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData("обоснованно_длинное_имя.txt", "обоснованно_длинное_имя.txt")]
    public void GetSafeFileName_StripsPathTraversal(string input, string expected) =>
        Assert.Equal(expected, PathSanitizer.GetSafeFileName(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\")]
    [InlineData("..")]
    public void GetSafeFileName_FallsBackOnUselessNames(string? input) =>
        Assert.Equal("received_file", PathSanitizer.GetSafeFileName(input));

    [Fact]
    public void GetSafeFileName_StripsInvalidCharacters()
    {
        string safe = PathSanitizer.GetSafeFileName("report:<2026>?.pdf");
        Assert.DoesNotContain(':', safe);
        Assert.DoesNotContain('<', safe);
        Assert.EndsWith(".pdf", safe);
    }

    // Зарезервированные имена устройств Windows: запись «nul»/«con»/«com1» уходит
    // в устройство вместо файла на диске — заменяются fallback'ом (регистр не важен,
    // «nul.txt» тоже зарезервировано: Windows смотрит на stem до первой точки)
    [Theory]
    [InlineData("nul")]
    [InlineData("NUL")]
    [InlineData("con")]
    [InlineData("aux")]
    [InlineData("prn")]
    [InlineData("com1")]
    [InlineData("lpt9")]
    [InlineData("nul.txt")]
    [InlineData("com7.dat")]
    public void GetSafeFileName_ReservedDeviceNames_FallBack(string input) =>
        Assert.Equal("received_file", PathSanitizer.GetSafeFileName(input));

    [Fact]
    public void GetSafeFileName_RegularNamesPassThrough()
    {
        Assert.Equal("report.pdf", PathSanitizer.GetSafeFileName("report.pdf"));
        Assert.Equal("contribution.docx", PathSanitizer.GetSafeFileName("contribution.docx"));
    }
}
