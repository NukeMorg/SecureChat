using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using SecureChat.Security;
using SecureChat.Server.Configuration;
using Serilog;
using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>Отправка кодов подтверждения: реальный SMTP или dev-режим (код печатается в лог).</summary>
public class EmailService : IEmailService
{
    private readonly SmtpOptions _options;

    private static readonly ILogger Log = Serilog.Log.ForContext<EmailService>();

    public EmailService(IOptions<SmtpOptions> options) => _options = options.Value;

    public string GenerateVerificationCode()
    {
        int num = RandomNumberGenerator.GetInt32(100000, 1000000);
        return num.ToString();
    }

    public async Task<bool> SendVerificationCodeAsync(string toEmail, string code)
    {
        // Dev-режим оставляем без изменений
        if (!_options.UseRealSmtp || string.IsNullOrWhiteSpace(_options.SenderEmail) || string.IsNullOrWhiteSpace(_options.SenderPassword))
        {
            Log.Warning("[DEV MODE] Verification code for {MaskedEmail}: {Code}. SMTP disabled.",
                PiiMasker.Email(toEmail), code);
            return true;
        }

        try
        {
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress("SecureChat Enterprise", _options.SenderEmail));
            message.To.Add(new MailboxAddress("", toEmail));
            message.Subject = "Код подтверждения SecureChat";
            message.Body = new TextPart("plain")
            {
                Text = $"Здравствуйте!\n\nВаш проверочный код для SecureChat: {code}\nКод действителен 10 минут."
            };

            using var client = new SmtpClient();
            // Порт 587 + StartTls (не 465 и не SslOnConnect)
            await client.ConnectAsync(_options.Host ?? "smtp.gmail.com", _options.Port, SecureSocketOptions.StartTls);
            await client.AuthenticateAsync(_options.SenderEmail, _options.SenderPassword);

            // ИСПРАВЛЕНО: передаем сам объект message, без несуществующего SendRequest
            await client.SendAsync(message);

            await client.DisconnectAsync(true);

            Log.Information("Verification email sent to {MaskedEmail}", PiiMasker.Email(toEmail));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to send verification email to {MaskedEmail}. Inner: {Inner}",
                PiiMasker.Email(toEmail), ex.InnerException?.Message);
            return false;
        }
    }
}