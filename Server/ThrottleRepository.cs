using Microsoft.Data.Sqlite;
using System;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>
/// Таблицы анти-брутфорса и лимитов: LoginAttempts, EmailRateLimits.
/// Выделено из общего хранилища — узкий интерфейс для единственного потребителя (аутентификация).
/// </summary>
public interface IThrottleRepository
{
    /// <summary>Блокировка брутфорса: не более maxAttempts неудачных входов за window по email ИЛИ по IP.</summary>
    bool IsLoginBlocked(string email, string ipAddress, TimeSpan window, int maxAttempts);
    void RecordFailedLogin(string email, string ipAddress);
    /// <summary>Резерв «слота» отправки письма; false — лимит писем на email исчерпан.</summary>
    bool TryReserveEmailSend(string email, TimeSpan window, int maxAttempts);
}

public sealed class ThrottleRepository : IThrottleRepository
{
    private readonly IDbConnectionFactory _factory;
    private static readonly ILogger Log = Serilog.Log.ForContext<ThrottleRepository>();

    public ThrottleRepository(IDbConnectionFactory factory) => _factory = factory;

    public bool IsLoginBlocked(string email, string ipAddress, TimeSpan window, int maxAttempts)
    {
        string normEmail = email.Trim().ToLowerInvariant();
        using var conn = _factory.OpenConnection();
        CleanupLoginAttempts(conn, window);
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT COUNT(*) FROM LoginAttempts
            WHERE AttemptedAt > @cutoff AND (Email = @email OR IpAddress = @ip)";
        cmd.Parameters.AddWithValue("@cutoff", DateTime.UtcNow.Subtract(window).ToString("o"));
        cmd.Parameters.AddWithValue("@email", normEmail);
        cmd.Parameters.AddWithValue("@ip", ipAddress);
        return (long)cmd.ExecuteScalar()! >= maxAttempts;
    }

    public void RecordFailedLogin(string email, string ipAddress)
    {
        string normEmail = email.Trim().ToLowerInvariant();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO LoginAttempts (Email, IpAddress, AttemptedAt)
            VALUES (@email, @ip, @time)";
        cmd.Parameters.AddWithValue("@email", normEmail);
        cmd.Parameters.AddWithValue("@ip", ipAddress);
        cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    private static void CleanupLoginAttempts(SqliteConnection conn, TimeSpan window)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM LoginAttempts WHERE AttemptedAt <= @cutoff";
        cmd.Parameters.AddWithValue("@cutoff", DateTime.UtcNow.Subtract(window).ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public bool TryReserveEmailSend(string email, TimeSpan window, int maxAttempts)
    {
        string normEmail = email.Trim().ToLowerInvariant();
        using var conn = _factory.OpenConnection();

        using (var cleanCmd = conn.CreateCommand())
        {
            cleanCmd.CommandText = "DELETE FROM EmailRateLimits WHERE LastSentAt < @cutoff";
            cleanCmd.Parameters.AddWithValue("@cutoff", DateTime.UtcNow.Subtract(window).ToString("o"));
            cleanCmd.ExecuteNonQuery();
        }

        using var insertCmd = conn.CreateCommand();
        insertCmd.CommandText = @"
            INSERT INTO EmailRateLimits (Email, LastSentAt)
            SELECT @email, @time
            WHERE (SELECT COUNT(*) FROM EmailRateLimits WHERE Email = @email) < @max";
        insertCmd.Parameters.AddWithValue("@email", normEmail);
        insertCmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
        insertCmd.Parameters.AddWithValue("@max", maxAttempts);
        return insertCmd.ExecuteNonQuery() > 0;
    }
}
