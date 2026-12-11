using Serilog;

namespace SecureChat.Client.Services;

/// <summary>
/// Вывод отчёта в консоль (без принудительного открытия консольного окна AllocConsole).
/// Пишет в стандартный вывод (если приложение запущено из консоли) и в Serilog-логи.
/// </summary>
internal static class ConsoleOutput
{
    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(ConsoleOutput));

    public static void Show(string report)
    {
        try
        {
            // Вывод в стандартный поток (если запущен из терминала)
            Console.WriteLine(report);
        }
        catch
        {
            // игнорируем, если стандартный вывод недоступен в GUI-приложении без консоли
        }

        // Дублирование в лог Serilog
        Log.Information("Chat report generated for console output:\n{Report}", report);
    }
}
