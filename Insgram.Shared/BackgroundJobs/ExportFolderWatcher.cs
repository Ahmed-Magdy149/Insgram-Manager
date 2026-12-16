using Insgram_Manager.Data;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Import.Services;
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

        string[] folders =
        [
            string.IsNullOrWhiteSpace(_options.WatchFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                : _options.WatchFolder,
            .. _options.ExtraWatchFolders
        ];

        logger.LogInformation("Watching {Folders} for new Instagram exports", string.Join(", ", folders));

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _options.WatchIntervalSeconds)));
        do
        {
            try
            {
                await CheckFoldersAsync(folders, stoppingToken);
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

    private async Task CheckFoldersAsync(string[] folders, CancellationToken cancellationToken)
    {
        var found = folders.Where(Directory.Exists).SelectMany(FindExports).OrderByDescending(e => e.Changed).FirstOrDefault();
        if (found is null || found.Length == 0 || found.Path == _lastAttempt)
            return;

        // Files from before the last login must not come back by themselves. The user can still add one by hand.
        if (await settings.GetAsync<DateTime>(IgnoreFilesBeforeKey) is { Success: true } start && found.Changed <= start.Data)
            return;

        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            if (!found.IsFolder)
                await FillLibraryAsync(new FileInfo(found.Path), context, cancellationToken);

            var lastImport = await context.ImportRecords.MaxAsync(r => (DateTime?)r.StartedAt, cancellationToken);
            if (found.Changed <= lastImport ||
                await context.ImportRecords.AnyAsync(r => r.FileName == found.Name, cancellationToken))
                return;
        }

        // Import only after the size stayed the same between two checks, so a running download is never read.
        var seen = (found.Path, found.Length);
        if (_lastSeen != seen)
        {
            _lastSeen = seen;
            return;
        }

        // A folder is an export the phone already opened. It is read only when the lists are inside.
        if (found.IsFolder && !ExportPacker.HasLists(new DirectoryInfo(found.Path)))
        {
            _lastAttempt = found.Path;
            return;
        }

        _lastAttempt = found.Path;
        var packed = found.IsFolder ? ExportPacker.PackFolder(new DirectoryInfo(found.Path)) : null;
        try
        {
            await using var stream = new FileStream(packed ?? found.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var scope = scopeFactory.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<IImportService>()
                .ImportAsync(new ImportRequest { FileName = found.Name, FileStream = stream, Format = ImportFormat.Html });

            logger.LogInformation("Automatic import of {File}: {Message}", found.Name, result.Message);
        }
        finally
        {
            if (packed is not null)
                File.Delete(packed);
        }
    }

    /// <summary>
    /// Browsers and file apps put a download in the folder itself or one level down (for example Download/Edge),
    /// and some phones open the ZIP into a folder with the same name.
    /// </summary>
    private static IEnumerable<FoundExport> FindExports(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true };
        var root = new DirectoryInfo(folder);

        foreach (var file in root.EnumerateFiles("instagram-*.zip", options))
            yield return new FoundExport(file.FullName, file.Name, file.Length, file.LastWriteTimeUtc, IsFolder: false);

        foreach (var dir in root.EnumerateDirectories("instagram-*", options))
        {
            var files = dir.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList();
            if (files.Count == 0)
                continue;

            var changed = files.Max(f => f.LastWriteTimeUtc);
            yield return new FoundExport(dir.FullName, dir.Name + ".zip", files.Sum(f => f.Length) + files.Count,
                changed > dir.CreationTimeUtc ? changed : dir.CreationTimeUtc, IsFolder: true);
        }
    }

    private sealed record FoundExport(string Path, string Name, long Length, DateTime Changed, bool IsFolder);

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
