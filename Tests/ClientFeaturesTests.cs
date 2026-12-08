using System;
using SecureChat.Client.Models;
using SecureChat.Client.Print;
using SecureChat.Client.Services;
using SecureChat.Client.ViewModels;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты клиентских доработок: статусы в стиле Telegram, валидация смены пароля
/// на совпадающий, разрешение шаблона и цвета кастомного водяного знака.
/// </summary>
public class ClientFeaturesTests
{
    private sealed class RecordingDialogService : IDialogService
    {
        public string? LastWarning { get; private set; }
        public void ShowInfo(string message, string title = "Информация") { }
        public void ShowWarning(string message, string title = "Предупреждение") => LastWarning = message;
        public void ShowError(string message, string title = "Ошибка") { }
        public bool Confirm(string message, string title = "Подтверждение") => true;
        public bool ConfirmWarning(string message, string title = "Подтверждение") => true;
        public string? Prompt(string label, string defaultValue = "") => null;
        public string? PickFile(string title, string filter) => null;
        public string? PickSaveFile(string title, string filter, string defaultFileName) => null;
    }

    [Theory]
    [InlineData("Sending", "◷")]
    [InlineData("Sent", "✓")]
    [InlineData("UserOffline", "✓")]
    [InlineData("Delivered", "✓✓")]
    [InlineData("Read", "✓✓")]
    public void MapStatusGlyph_ReturnsTelegramStyleGlyphs(string status, string expected)
    {
        Assert.Equal(expected, ChatTexts.MapStatusGlyph(status));
    }

    [Fact]
    public void DialogMessage_ApplyStatus_NeverRegressesFromRead()
    {
        var msg = new DialogMessage { IsOutgoing = true };
        msg.ApplyStatus("Sent", ChatTexts.MapStatusGlyph("Sent"));
        Assert.Equal("✓", msg.Status);
        Assert.False(msg.IsRead);

        msg.ApplyStatus("Read", ChatTexts.MapStatusGlyph("Read"));
        Assert.Equal("✓✓", msg.Status);
        Assert.True(msg.IsRead);

        // Поздний пакет Delivered не должен откатывать статус Read
        msg.ApplyStatus("Delivered", ChatTexts.MapStatusGlyph("Delivered"));
        Assert.Equal("Read", msg.RawStatus);
        Assert.True(msg.IsRead);
    }

    [Fact]
    public void PasswordDialogViewModel_RejectsSamePassword_WithExactWarning()
    {
        var dialogs = new RecordingDialogService();
        var vm = new PasswordDialogViewModel(dialogs)
        {
            CurrentPassword = "OldPassword1",
            NewPassword = "OldPassword1",
            ConfirmPassword = "OldPassword1"
        };

        bool confirmed = false;
        vm.ConfirmRequested += (_, _) => confirmed = true;

        vm.ConfirmCommand.Execute(null);

        Assert.False(confirmed);
        Assert.Equal("Новый пароль должен отличаться от текущего.", dialogs.LastWarning);
        Assert.Equal("Новый пароль должен отличаться от текущего.", ChatTexts.MapAdminError("SamePassword"));
    }

    [Fact]
    public void WatermarkOptions_ResolvesPlaceholdersAndColorAlpha()
    {
        var opts = new WatermarkOptions
        {
            Enabled = true,
            Text = "Секретно · {user} · {chat} · {date}",
            OpacityPercent = 20,
            ColorHex = "#D32F2F",
            FontSize = 36,
            Angle = -45
        };

        var dt = new DateTime(2026, 12, 8, 15, 30, 0);
        string resolved = opts.ResolveText("Иван", "Отдел ИБ", dt);
        Assert.Contains("Иван", resolved);
        Assert.Contains("Отдел ИБ", resolved);

        var color = opts.ResolveColor();
        Assert.Equal(0xD3, color.R);
        Assert.Equal(0x2F, color.G);
        Assert.Equal(0x2F, color.B);
        Assert.InRange(color.A, 48, 54); // ~20% от 255
    }
}
