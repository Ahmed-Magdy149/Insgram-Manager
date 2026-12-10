using Insgram_Manager.Interfaces;
using Insgram_Manager.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Insgram_Manager.Extensions;

/// <summary>
/// Application-layer service registration.
/// Registers all application services (logging, settings, notifications, loading, dialogs, theme).
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers all application-level services.
    /// These are the services that the UI and application logic depend on.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // --- Logging ---
        services.AddSingleton<ILogService, LogService>();

        // --- Application Services ---
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddScoped<INotificationService, Services.NotificationService>();
        services.AddScoped<ILoadingService, LoadingService>();
        services.AddScoped<IDialogService, DialogService>();
        services.AddScoped<IDashboardService, DashboardService>();

        // --- Automation Services ---
        services.AddSingleton<IAutomationProgressService, AutomationProgressService>();
        services.AddSingleton<IDailyLimitService, DailyLimitService>();

        // --- Phones on the same Wi-Fi ---
        services.AddSingleton<IPhoneAccess, PhoneAccess>();
        services.AddSingleton<Infrastructure.LocalAddress>();
        services.AddSingleton<AutomationService>();
        services.AddSingleton<IAutomationService>(sp => sp.GetRequiredService<AutomationService>());
        services.AddSingleton<Automation.Instagram.InstagramJobExecutor>();
        services.AddSingleton<IPeopleService, Services.People.PeopleService>();

        // --- Theme ---
        services.AddScoped<IThemeService, ThemeService>();

        return services;
    }
}
