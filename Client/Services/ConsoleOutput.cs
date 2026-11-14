using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace SecureChat.Client.Services;

/// <summary>
/// «Красивый вывод в консоль» для WPF-процесса: выделяется собственное консольное окно
/// (AllocConsole), отчёт печатается в UTF-8; окно закрывается по Enter. Выполняется в
/// фоновом потоке и не блокирует UI. Если консоль уже есть (запуск из терминала) —
/// печать идёт в неё.
/// </summary>
internal static class ConsoleOutput
{
    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(ConsoleOutput));
    private static readonly object Gate = new();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    public static void Show(string report)
    {
        _ = Task.Run(() =>
        {
            lock (Gate)
            {
                bool allocated = AllocConsole();
                TextWriter original = Console.Out;
                try
                {
                    if (allocated)
                    {
                        try { Console.OutputEncoding = Encoding.UTF8; }
                        catch (Exception ex) { Log.Warning(ex, "Failed to set console encoding"); }
                        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true });
                    }

                    Console.WriteLine(report);

                    if (allocated)
                    {
                        Console.WriteLine();
                        Console.WriteLine("Нажмите Enter, чтобы закрыть окно консоли...");
                        Console.ReadLine();
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Console report output failed");
                }
                finally
                {
                    Console.SetOut(original);
                    if (allocated) FreeConsole();
                }
            }
        });
    }
}
