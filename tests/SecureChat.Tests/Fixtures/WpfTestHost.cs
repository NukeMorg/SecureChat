using System.Windows;
using System.Windows.Threading;

namespace SecureChat.Tests;

/// <summary>
/// Единственный UI-поток с <see cref="Application"/> для тестов клиентских ViewModel и окон:
/// MainViewModel создаёт CollectionView и маршалит события сети через Application.Current.Dispatcher.
/// Код тестов выполняется через <see cref="RunAsync{T}"/> — целиком на диспетчере,
/// внутренние await возвращаются на него же (DispatcherSynchronizationContext).
/// </summary>
public static class WpfTestHost
{
    private static readonly Lazy<Application> App = new(CreateApplication, LazyThreadSafetyMode.ExecutionAndPublication);

    private static Application CreateApplication()
    {
        Application? app = null;
        using var started = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            started.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "WpfTestHost" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        started.Wait();
        return app!;
    }

    /// <summary>Выполняет func на UI-потоке; задача завершается вместе с возвращённой func задачей.</summary>
    public static Task<T> RunAsync<T>(Func<Task<T>> func) =>
        App.Value.Dispatcher.InvokeAsync(func).Task.Unwrap();

    /// <inheritdoc cref="RunAsync{T}"/>
    public static Task RunAsync(Func<Task> func) =>
        RunAsync(async () => { await func(); return 0; });
}
