using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.BackgroundJobs;
using Insgram_Manager.Data;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Services;
using Insgram_Manager.Services.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Insgram_Manager.Extensions;

/// <summary>Everything the website, the desktop app and the phone app have in common.</summary>
public static class InsgramExtensions
{
    private const string Name = "InsgramManager";

    /// <summary>
    /// The caller adds what is different: IAppPlatform, IInstagramDriver and IInstagramLoginService.
    /// </summary>
    public static IServiceCollection AddInsgram(this IServiceCollection services, IConfiguration configuration)
    {
        // The website and the desktop app run from different folders, but read the same protected settings.
        // The name is given twice, because without the first one the desktop and phone apps cannot start.
        services.AddSingleton<IApplicationDiscriminator>(new AppName());
        services.AddDataProtection().SetApplicationName(Name);

        services.AddAntDesign();
        services.AddDbContextFactory<ApplicationDbContext>(options =>
            options.UseSqlite(configuration.GetConnectionString("DefaultConnection")));

        services.AddSingleton<LiveUpdates>();
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddImport();
        services.AddCommunication();

        services.AddSingleton<InstagramJobExecutor>();
        services.AddSingleton<IAccountLock, AccountLock>();
        services.AddScoped<IApplicationSessionService, ApplicationSessionService>();
        services.AddScoped<IPendingActionService, PendingActionService>();

        services.AddHostedService<BackgroundJobWorker>();
        return services;
    }

    private sealed class AppName : IApplicationDiscriminator
    {
        public string Discriminator => Name;
    }
}
