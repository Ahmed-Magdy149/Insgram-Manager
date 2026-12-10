using System.IO.Compression;
using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.BackgroundJobs;

/// <summary>
/// Follows each backup from start to end: asks Instagram for the export, checks until the file is ready,
/// downloads it from Instagram or Google Drive, and imports it.
/// </summary>
public sealed class BackupWorker(
    IBackupService backups,
    IGoogleDriveService drive,
    InstagramExportActions exportActions,
    IInstagramBrowserService browser,
    IBrowserProfileService profiles,
    IServiceScopeFactory scopeFactory,
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IOptions<ImportOptions> importOptions,
    ILogger<BackupWorker> logger) : BackgroundService
{
    private const string WaitingMessage = "Waiting for Instagram to prepare the file.";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BusyRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MissingGrace = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await backups.RecoverInterruptedAsync(stoppingToken);

        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            try
            {
                if (await backups.GetDueAsync(stoppingToken) is { } request)
                    await ProcessAsync(request, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Backup check failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessAsync(BackupRequest request, CancellationToken stoppingToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, backups.GetCancellationToken(request.Id));
        var cancellationToken = linked.Token;
        var folder = Directory.CreateTempSubdirectory("InsgramManager_Backup_").FullName;

        try
        {
            if (request.Status == BackupStatus.Queued)
                await SendRequestAsync(request, cancellationToken);
            else
                await CheckAsync(request, folder, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stoppingToken.ThrowIfCancellationRequested();
        }
        catch (BrowserBusyException)
        {
            await PostponeAsync(request, BusyRetry, "Waiting for the browser. Another job is using it.");
        }
        catch (GoogleDriveDisconnectedException ex)
        {
            await NeedsAttentionAsync(request, ex.Message);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Google Drive check failed");
            await PostponeAsync(request, GetCheckInterval(request), $"Could not read Google Drive, trying again later. {ex.Message}");
        }
        catch (PlaywrightException ex)
        {
            logger.LogWarning(ex, "The browser stopped during backup {Id}", request.Id);
            await NeedsAttentionAsync(request, "The browser window closed or Instagram did not load. Check your connection and continue.");
        }
        catch (TimeoutException ex)
        {
            logger.LogWarning(ex, "Instagram timed out during backup {Id}", request.Id);
            await NeedsAttentionAsync(request, "Instagram took too long to answer. Check your connection and continue.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Backup {Id} failed", request.Id);
            await NeedsAttentionAsync(request, $"Something went wrong: {ex.Message}");
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    private async Task SendRequestAsync(BackupRequest request, CancellationToken cancellationToken)
    {
        const string working = "Filling in Instagram's export window...";

        var problem = await WithBrowserAsync(request, isVisible: true, async page =>
        {
            if (!await backups.UpdateAsync(request.Id, r => { r.Status = BackupStatus.Requesting; r.Message = working; }, cancellationToken))
                throw new OperationCanceledException(cancellationToken);

            return await exportActions.RequestAsync(page, request, text => TellAsync(request, text ?? working), cancellationToken);
        }, cancellationToken);

        if (problem is not null)
        {
            await NeedsAttentionAsync(request, problem);
            return;
        }

        await backups.UpdateAsync(request.Id, r =>
        {
            r.Status = BackupStatus.Waiting;
            r.RequestedAt = DateTime.UtcNow;
            r.NextCheckAt = DateTime.UtcNow.AddMinutes(3);
            r.KnownDownloads = request.KnownDownloads;
            r.MayBeIncomplete = request.MayBeIncomplete;
            r.ShowBrowser = false;
            r.Message = WaitingMessage;
        });
    }

    private async Task CheckAsync(BackupRequest request, string folder, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> files;

        if (request.Destination == BackupDestination.GoogleDrive)
        {
            var path = await drive.TryDownloadExportAsync(request.AccountKey, request.CreatedAt, folder, cancellationToken);
            files = path is null ? [] : [path];
        }
        else
        {
            var result = await WithBrowserAsync(request, request.ShowBrowser,
                page => exportActions.TryDownloadAsync(page, request, folder, text => TellAsync(request, text ?? WaitingMessage), cancellationToken),
                cancellationToken);

            if (result.Outcome == ExportCheckOutcome.NeedsUser)
            {
                await NeedsAttentionAsync(request, result.Note!);
                return;
            }

            if (result.Outcome == ExportCheckOutcome.Missing && DateTime.UtcNow - request.RequestedAt > MissingGrace)
            {
                await NeedsAttentionAsync(request, "Instagram no longer lists this export. It may have been cancelled or expired. Cancel it here and start a new one.");
                return;
            }

            files = result.Files;
        }

        if (files.Count > 0)
        {
            await ImportAsync(request, files, cancellationToken);
            return;
        }

        if (DateTime.UtcNow - request.RequestedAt > GiveUpAfter)
            await NeedsAttentionAsync(request, "The file did not arrive within 7 days. Cancel it and start a new one.");
        else
            await PostponeAsync(request, GetCheckInterval(request), WaitingMessage);
    }

    private async Task ImportAsync(BackupRequest request, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        // In an export split into several files, only one holds the lists.
        var source = files.FirstOrDefault(HasLists);
        if (source is null)
        {
            await NeedsAttentionAsync(request, "The downloaded file has no follower lists. Cancel it and start a new backup.");
            return;
        }

        var name = await GetFreeFileNameAsync(source, cancellationToken);
        if (!await backups.UpdateAsync(request.Id, r => { r.Status = BackupStatus.Importing; r.FileName = name; r.Message = "Reading the lists..."; }, cancellationToken))
            return;

        ImportResult result;
        await using (var scope = scopeFactory.CreateAsyncScope())
        await using (var stream = File.OpenRead(source))
        {
            result = await scope.ServiceProvider.GetRequiredService<IImportService>().ImportAsync(new ImportRequest
            {
                FileName = name,
                FileStream = stream,
                Format = ImportFormat.Html,
                IsPartial = request.DateRange != BackupDateRange.AllTime || request.MayBeIncomplete,
                OtherParts = [.. files.Where(f => f != source)]
            });
        }

        // Moved only after the import, so the folder watcher already knows this file and does not import it again.
        if (request.Destination == BackupDestination.Device)
            KeepFile(source, name);

        await backups.UpdateAsync(request.Id, r =>
        {
            r.Status = BackupStatus.Done;
            r.CompletedAt = DateTime.UtcNow;
            r.Message = result.Success
                ? $"Imported {result.ImportedRecords:N0} people from your lists. The dashboard is up to date."
                : $"Imported with warnings. {string.Join(" ", result.Errors)}";
        });
    }

    private async Task<T> WithBrowserAsync<T>(BackupRequest request, bool isVisible, Func<IPage, Task<T>> action, CancellationToken cancellationToken)
    {
        var profileDirectory = profiles.GetProfileDirectory(request.AccountKey)
            ?? throw new InvalidOperationException("This account is not logged in on this computer. Open Login first.");

        IPage? page = null;
        try
        {
            page = await browser.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            if (!isVisible)
                await MinimizeAsync(page);

            return await action(page);
        }
        finally
        {
            await browser.CloseAsync(page);
        }
    }

    // Routine checks should not cover what the user is doing.
    private async Task MinimizeAsync(IPage page)
    {
        try
        {
            var session = await page.Context.NewCDPSessionAsync(page);
            var window = await session.SendAsync("Browser.getWindowForTarget");
            await session.SendAsync("Browser.setWindowBounds", new Dictionary<string, object>
            {
                ["windowId"] = window!.Value.GetProperty("windowId").GetInt32(),
                ["bounds"] = new Dictionary<string, object> { ["windowState"] = "minimized" }
            });
        }
        catch (PlaywrightException ex)
        {
            logger.LogDebug(ex, "The browser window could not be minimized");
        }
    }

    private Task TellAsync(BackupRequest request, string message) =>
        backups.UpdateAsync(request.Id, r => r.Message = message);

    private Task PostponeAsync(BackupRequest request, TimeSpan delay, string message) =>
        backups.UpdateAsync(request.Id, r =>
        {
            r.NextCheckAt = DateTime.UtcNow + delay;
            r.ShowBrowser = false;
            r.Message = message;
        });

    private Task NeedsAttentionAsync(BackupRequest request, string message) =>
        backups.UpdateAsync(request.Id, r =>
        {
            r.Status = BackupStatus.NeedsAttention;
            r.ShowBrowser = false;
            r.Message = message;
        });

    /// <summary>Small exports are ready in minutes and large ones in hours or days, so checks slow down over time.</summary>
    private static TimeSpan GetCheckInterval(BackupRequest request) => (DateTime.UtcNow - request.RequestedAt) switch
    {
        { TotalMinutes: < 30 } => TimeSpan.FromMinutes(5),
        { TotalHours: < 4 } => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromHours(1)
    };

    private static bool HasLists(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.Entries.Any(e => HtmlImportParser.IsRelationshipFile(e.FullName));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private string GetKeepFolder() => string.IsNullOrWhiteSpace(importOptions.Value.WatchFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        : importOptions.Value.WatchFolder;

    private async Task<string> GetFreeFileNameAsync(string path, CancellationToken cancellationToken)
    {
        // Downloads are saved as "0-name.zip" to keep parts with the same name apart.
        var original = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(path), @"^\d-", string.Empty);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        for (var copy = 1; ; copy++)
        {
            var name = copy == 1 ? $"{original}.zip" : $"{original} ({copy}).zip";
            if (!File.Exists(Path.Combine(GetKeepFolder(), name)) &&
                !await context.ImportRecords.AnyAsync(r => r.FileName == name, cancellationToken))
                return name;
        }
    }

    private void KeepFile(string source, string name)
    {
        try
        {
            File.Move(source, Path.Combine(GetKeepFolder(), name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The backup was imported, but its file could not be saved to the Downloads folder");
        }
    }

    private void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Temporary backup folder could not be deleted");
        }
    }
}
