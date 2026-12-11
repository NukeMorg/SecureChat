using System.Collections;
using System.Globalization;
using System.Resources;
using SecureChat.Client;
using Xunit;

namespace SecureChat.Tests;

/// <summary>Тесты локализации: паритет ключей RU/EN, непустые значения и нормализация локали.</summary>
public class LocalizationTests
{
    private static readonly ResourceManager Rm =
        new("SecureChat.Client.Resources.Strings", typeof(LocalizationSource).Assembly);

    [Theory]
    [InlineData("ru", "ru-RU")]
    [InlineData("en-US", "en-US")]
    [InlineData("fr", "ru-RU")]
    [InlineData("", "ru-RU")]
    public void NormalizeLocale_MapsToSupportedLocales(string input, string expected) =>
        Assert.Equal(expected, App.NormalizeLocale(input));

    [Fact]
    public void Resources_HaveKeyParityAndNonEmptyValues()
    {
        var ruSet = Rm.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true)!;
        var enSet = Rm.GetResourceSet(new CultureInfo("en"), createIfNotExists: true, tryParents: true)!;

        var ruKeys = ruSet.Cast<DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
        var enKeys = enSet.Cast<DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();

        Assert.Empty(ruKeys.Except(enKeys));
        Assert.Empty(enKeys.Except(ruKeys));
        Assert.All(ruSet.Cast<DictionaryEntry>(), e => Assert.False(string.IsNullOrWhiteSpace((string)e.Value!)));
        Assert.All(enSet.Cast<DictionaryEntry>(), e => Assert.False(string.IsNullOrWhiteSpace((string)e.Value!)));
        Assert.NotEqual(ruSet.GetString("MiCreateChannel"), enSet.GetString("MiCreateChannel"));
    }

    [Fact]
    public void LocalizationSource_ReturnsKeyForUnknownString()
    {
        string unknown = "NonExistentKey_" + Guid.NewGuid().ToString("N");
        Assert.Equal(unknown, LocalizationSource.Get(unknown));
    }
}
