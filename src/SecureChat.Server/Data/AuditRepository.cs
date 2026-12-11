using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using SecureChat.Core;
using Serilog;
using ILogger = Serilog.ILogger;

namespace SecureChat.Server;

/// <summary>Append-only журнал аудита (таблица AuditLog с запрещающими UPDATE/DELETE триггерами).</summary>
public interface IAuditRepository
{
    void WriteAudit(int? actorId, string action, int? targetId, string result, string ip, string userAgent = "");
    long GetAuditLogCount();
    List<AuditLogEntry> GetAuditLog(int limit, int offset);
}

public sealed class AuditRepository : IAuditRepository
{
    private readonly IDbConnectionFactory _factory;
    private static readonly ILogger Log = Serilog.Log.ForContext<AuditRepository>();

    public AuditRepository(IDbConnectionFactory factory) => _factory = factory;

    public void WriteAudit(int? actorId, string action, int? targetId, string result, string ip, string userAgent = "")
    {
        try
        {
            using var conn = _factory.OpenConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO AuditLog (Timestamp, ActorId, Action, TargetId, Result, IpAddress, UserAgent)
                VALUES (@time, @actor, @action, @target, @result, @ip, @ua)";
            cmd.Parameters.AddWithValue("@time", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@actor", (object?)actorId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@action", action);
            cmd.Parameters.AddWithValue("@target", (object?)targetId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@result", result);
            cmd.Parameters.AddWithValue("@ip", ip);
            cmd.Parameters.AddWithValue("@ua", userAgent);
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException ex)
        {
            // аудит не должен ломать основной сценарий; событие остаётся в файловом аудит-логе
            Log.Warning(ex, "Failed to write AuditLog action={Action}", action);
        }
    }

    public long GetAuditLogCount()
    {
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM AuditLog";
        return (long)cmd.ExecuteScalar()!;
    }

    public List<AuditLogEntry> GetAuditLog(int limit, int offset)
    {
        var list = new List<AuditLogEntry>();
        using var conn = _factory.OpenConnection();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, Timestamp, ActorId, Action, TargetId, Result, IpAddress
            FROM AuditLog ORDER BY Id DESC LIMIT @limit OFFSET @offset";
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@offset", offset);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new AuditLogEntry
            {
                Id = reader.GetInt64(0),
                Timestamp = reader.GetString(1),
                ActorId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                Action = reader.GetString(3),
                TargetId = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                Result = reader.GetString(5),
                IpAddress = reader.GetString(6)
            });
        }
        return list;
    }
}
