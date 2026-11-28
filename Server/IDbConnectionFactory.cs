using Microsoft.Data.Sqlite;

namespace SecureChat.Server;

/// <summary>
/// Единая точка создания SQLite-соединений (Singleton в DI). Репозитории не знают
/// строку подключения — раньше она торчала из <c>IDatabase.ConnectionString</c>
/// наружу (запах слойности); теперь её знает только фабрика.
/// </summary>
public interface IDbConnectionFactory
{
    /// <summary>Строка подключения (для диагностики и интеграционных тестов).</summary>
    string ConnectionString { get; }

    /// <summary>Новое открытое соединение с включёнными внешними ключами.</summary>
    SqliteConnection OpenConnection();
}
