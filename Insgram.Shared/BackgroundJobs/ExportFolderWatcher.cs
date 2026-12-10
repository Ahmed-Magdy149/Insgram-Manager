using Insgram_Manager.Data;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Options;
using Insgram_Manager.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.BackgroundJobs;

/// <summary>
/// Imports a new Instagram export as soon as it finishes downloading.
/// Only looks at files named "instagram-*.zip" that are newer than the last import, and never changes them.
/// </summary>
public sealed class ExportFolderWatcher(
    IServiceScopeFactory scopeFactory,
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IExportLibrary library,
    IDataOverviewService overview,
    ISettingsService settings,
    IOptions<ImportOptions> options,
    ILogger<ExportFolderWatcher> logger) : BackgroundService
{
    /// <summary>Files in the Downloads folder older than this belong to the previous login and are not added by themselves.</summary>
    public const string IgnoreFilesBeforeKey = "Import.IgnoreFilesBefore";

    private readonly ImportOptions _options = options.Value;
    private (string Path, long Length)? _lastSeen;
    private string? _lastAttempt;
    private bool _libraryChecked;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.AutoImportEnabled)
            return;

        var folder = string.IsNullOrWhiteSpace(_options.WatchFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : _options.WatchFolder;

        logger.LogInformation("Watching {Folder} for new Instagram exports", folder);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _options.WatchIntervalSeconds)));
        do
        {
            try
            {
                await CheckFolderAsync(folder, stoppingToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Export folder is not readable right now");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Automatic import check failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CheckFolderAsync(string folder, CancellationToken cancellationToken)
    {
        var file = new DirectoryInfo(folder)
            .EnumerateFiles("instagram-*.zip")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        if (file is null || file.Length == 0 || file.FullName == _lastAttempt)
            return;

        // Files from before the last login must not come back by themselves. The user can still add one by hand.
        if (await settings.GetAsync<DateTime>(IgnoreFilesBeforeKey) is { Success: true } start && file.LastWriteTimeUtc <= start.Data)
            return;

        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            await FillLibraryAsync(file, context, cancellationToken);

            var lastImport = await context.ImportRecords.MaxAsync(r => (DateTime?)r.StartedAt, cancellationToken);
            if (file.LastWriteTimeUtc <= lastImport ||
                await context.ImportRecords.AnyAsync(r => r.FileName == file.Name, cancellationToken))
                return;
        }

        // Import only after the size stayed the same between two checks, so a running download is never read.
        var seen = (file.FullName, file.Length);
        if (_lastSeen != seen)
        {
            _lastSeen = seen;
            return;
        }

        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        _lastAttempt = file.FullName;

        await using var scope = scopeFactory.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IImportService>()
            .ImportAsync(new ImportRequest { FileName = file.Name, FileStream = stream, Format = ImportFormat.Html });

        logger.LogInformation("Automatic import of {File}: {Message}", file.Name, result.Message);
    }

    /// <summary>
    /// Files imported before the app kept media and history gave it only the lists. Reads the rest once, without importing again.
    /// </summary>
    private async Task FillLibraryAsync(FileInfo file, ApplicationDbContext context, CancellationToken cancellationToken)
    {
        if (_libraryChecked)
            return;

        _libraryChecked = true;
        if (library.Index.Sections.Count > 0 ||
            await context.ImportRecords.Where(r => r.FileName == file.Name).OrderByDescending(r => r.Id).FirstOrDefaultAsync(cancellationToken) is not { } record)
            return;

        var update = await library.UpdateAsync([file.FullName], isPartial: false, cancellationToken);
        await library.SaveSummaryAsync(new ImportSummary
        {
            FileName = file.Name,
            ImportedAt = record.StartedAt,
            Groups = [ExportCatalog.PeopleGroup, .. update.Groups.Where(g => g != ExportCatalog.PeopleGroup)],
            Warnings = update.Warnings
        }, cancellationToken);
        overview.Invalidate();
        logger.LogInformation("Media and history were read from {File}", file.Name);
    }
}
