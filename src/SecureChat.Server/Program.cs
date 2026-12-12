using SecureChat.Server;
using SecureChat.Server.Auth;
using SecureChat.Server.Configuration;
using Serilog;

namespace SecureChat.Server;

public class Program
{
    public static async Task Main(string[] args)
    {
        // ContentRoot фиксирован на каталоге приложения: в Docker CWD = /data (том с БД/логами/аватарами),
        // а appsettings.json и user-secrets читаются из /app. Локально поведение не меняется.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });

        builder.Configuration.AddUserSecrets<Program>(optional: true);
        builder.Configuration.AddEnvironmentVariables();

        builder.Host.UseSerilog((context, cfg) =>
            cfg.ReadFrom.Configuration(context.Configuration)
               .Enrich.FromLogContext());

        builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

        builder.Services.AddSingleton<ConnectionRegistry>();
        builder.Services.AddSingleton<RateLimiter>();
        builder.Services.AddSingleton<IVerificationCodeStore, VerificationCodeStore>();

        // данные: фабрика соединений (владелец схемы/миграций) + узкие репозитории
        builder.Services.AddSingleton<SqliteConnectionFactory>();
        builder.Services.AddSingleton<IDbConnectionFactory>(sp => sp.GetRequiredService<SqliteConnectionFactory>());
        builder.Services.AddSingleton<IUserRepository, UserRepository>();
        builder.Services.AddSingleton<IThrottleRepository, ThrottleRepository>();
        builder.Services.AddSingleton<IMessageRepository, MessageRepository>();
        builder.Services.AddSingleton<IChannelRepository, ChannelRepository>();
        builder.Services.AddSingleton<IAuditRepository, AuditRepository>();

        builder.Services.AddSingleton<IEmailService, EmailService>();
        builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
        builder.Services.AddSingleton<ISessionRepository>(sp =>
            new SessionRepository(
                sp.GetRequiredService<IDbConnectionFactory>(),
                sp.GetRequiredService<IJwtTokenService>()));

        builder.Services.AddSignalR(options =>
        {
            // inline E2E-вложения до 25 МБ + base64/JSON-накладные и увеличенный таймаут при медленной сети
            options.MaximumReceiveMessageSize = 64 * 1024 * 1024;
            options.ClientTimeoutInterval = TimeSpan.FromMinutes(2);
            options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            options.HandshakeTimeout = TimeSpan.FromSeconds(30);
        });

        string baseUrl = builder.Configuration["Server:BaseUrl"] ?? "http://*:9000";
        builder.WebHost.UseUrls(baseUrl);

        var app = builder.Build();

        app.MapHub<ChatHub>("/hub");
        app.MapGet("/health", () => Results.Text("Healthy", "text/plain"));
        app.MapGet("/", () => "SecureChat Server is Running");

        Log.Information("=== SecureChat Server started on {Machine} ===", Environment.MachineName);
        app.Services.GetRequiredService<SqliteConnectionFactory>().Initialize();
        app.Services.GetRequiredService<ISessionRepository>().Initialize();

        try
        {
            await app.RunAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fatal error while running the server");
            throw;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }
}
