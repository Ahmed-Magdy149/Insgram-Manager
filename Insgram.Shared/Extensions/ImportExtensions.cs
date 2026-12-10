using Insgram_Manager.Import.Factories;
using Insgram_Manager.Import.Services;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Insgram_Manager.Extensions;

/// <summary>
/// Import module service registration.
/// Registers import-related services, parser factory, and progress service.
/// </summary>
public static class ImportExtensions
{
    /// <summary>
    /// Registers import module services.
    /// </summary>
    public static IServiceCollection AddImport(this IServiceCollection services)
    {
        // --- Backups requested from inside the app ---
        services.AddOptions<Options.GoogleDriveOptions>().BindConfiguration(Options.GoogleDriveOptions.SectionName);
        services.AddHttpClient();
        services.AddSingleton<Automation.Instagram.InstagramExportActions>();
        services.AddSingleton<IBackupService, Services.Exports.BackupService>();
        services.AddSingleton<IGoogleDriveService, Services.Exports.GoogleDriveService>();
        services.AddHostedService<BackgroundJobs.BackupWorker>();

        // --- Media, history and the numbers shown across the app ---
        services.AddSingleton<IExportLibrary, Services.Exports.ExportLibrary>();
        services.AddSingleton<IDataOverviewService, Services.Exports.DataOverviewService>();

        // --- A new login starts with an empty app ---
        services.AddSingleton<IFreshStartService, Services.FreshStartService>();

        // --- Import Services ---
        services.AddScoped<IImportService, ImportService>();

        // --- Parser Factory ---
        services.AddSingleton<IImportParserFactory, ImportParserFactory>();

        // --- Import Progress (SignalR) ---
        services.AddSingleton<IImportProgressService, ImportProgressService>();

        // --- Automatic import of new downloads ---
        services.AddHostedService<BackgroundJobs.ExportFolderWatcher>();

        return services;
    }
}
