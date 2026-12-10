using Insgram_Manager.Extensions;
using Insgram_Manager.Infrastructure;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace InsgramApp;

public static partial class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // The same settings file as the website.
        using (var settings = typeof(MauiProgram).Assembly.GetManifestResourceStream("appsettings.json")!)
            builder.Configuration.AddJsonStream(settings);
        AddPlatformSettings(builder.Configuration);
        AppDataFolder.Use(builder.Configuration, AppContext.BaseDirectory);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.File(Path.Combine(AppDataFolder.Root, "logs", "app-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();
        builder.Logging.AddSerilog(Log.Logger);

        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddInsgram(builder.Configuration);
        AddPlatformServices(builder.Services, builder.Configuration);
        builder.Services.AddSingleton<AppWork>();
        builder.Services.AddTransient<MainPage>();

        return builder.Build();
    }

    static partial void AddPlatformSettings(ConfigurationManager configuration);

    static partial void AddPlatformServices(IServiceCollection services, IConfiguration configuration);
}
