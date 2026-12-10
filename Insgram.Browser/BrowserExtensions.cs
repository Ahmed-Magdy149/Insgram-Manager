using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.BackgroundJobs;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Insgram_Manager.Services;
using Insgram_Manager.Services.Authentication;

namespace Insgram_Manager.Extensions;

/// <summary>Instagram through the Chrome browser of a computer: login, jobs and backups.</summary>
public static class BrowserExtensions
{
    public static IServiceCollection AddInstagramBrowser(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BrowserAuthOptions>(configuration.GetSection(BrowserAuthOptions.SectionName));

        services.AddSingleton<IBrowserProfileService, BrowserProfileService>();
        services.AddSingleton<IInstagramBrowserService, InstagramBrowserService>();
        services.AddSingleton<InstagramProfileActions>();
        services.AddSingleton<InstagramLoginActions>();
        services.AddSingleton<InstagramExportActions>();
        services.AddSingleton<IInstagramDriver, BrowserInstagramDriver>();
        services.AddScoped<IInstagramLoginService, InstagramLoginService>();

        // A new login starts with an empty app.
        services.AddSingleton<IFreshStartService, FreshStartService>();
        services.AddHostedService<BackupWorker>();
        return services;
    }
}
