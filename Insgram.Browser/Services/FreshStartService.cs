using Insgram_Manager.Data;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Import.Services;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Insgram_Manager.Services;

/// <inheritdoc cref="IFreshStartService"/>
public sealed class FreshStartService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IAutomationService automation,
    IBackupService backups,
    IInstagramBrowserService browser,
    IDailyLimitService limits,
    ISettingsService settings,
    IExportLibrary library,
    IDataOverviewService overview,
    ILogger<FreshStartService> logger) : IFreshStartService
{
    /// <summary>Files in the Downloads folder older than this belong to the previous login and are not added by themselves.</summary>
    public const string IgnoreFilesBeforeKey = "Import.IgnoreFilesBefore";

    private const int KeptArchives = 3;

    /// <summary>Logins, settings and the user's own categories stay.</summary>
    private static readonly string[] Tables =
        ["InstagramRelationships", "InstagramAccounts", "ImportRecords", "AutomationJobItems", "AutomationJobs", "BackupRequests", "InstagramInteractions"];

    public async Task StartFreshAsync(CancellationToken cancellationToken = default)
    {
        await StopWorkAsync(cancellationToken);

        // An import that is still running would write old people into the empty app.
        await ImportService.ImportLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
            var hasData = library.Index.Sections.Count > 0
                || await context.InstagramRelationships.IgnoreQueryFilters().AnyAsync(cancellationToken)
                || await context.ImportRecords.AnyAsync(cancellationToken)
                || await context.AutomationJobs.AnyAsync(cancellationToken);

            await settings.SetAsync(IgnoreFilesBeforeKey, DateTime.UtcNow);
            if (!hasData)
                return;

            var archive = Path.Combine(library.ArchiveRoot, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
            Directory.CreateDirectory(archive);
            await context.Database.ExecuteSqlAsync($"VACUUM INTO {Path.Combine(archive, "insgram.db")}", cancellationToken);

            // Instagram still counts what was done today, so the daily limit must not start again from zero.
            await limits.CarryUsageOverAsync(cancellationToken);

            await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken))
            {
#pragma warning disable EF1003 // The names are the constants above.
                foreach (var table in Tables)
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM \"" + table + "\"", cancellationToken);
#pragma warning restore EF1003

                await transaction.CommitAsync(cancellationToken);
            }

            await library.MoveToAsync(archive, cancellationToken);
            DeleteOldArchives();
            logger.LogInformation("Started fresh. The old data is in {Archive}", archive);
        }
        finally
        {
            ImportService.ImportLock.Release();
            overview.Invalidate();
        }
    }

    private async Task StopWorkAsync(CancellationToken cancellationToken)
    {
        foreach (var job in await automation.GetAllJobsAsync())
        {
            if (job.Status is not (JobStatus.Completed or JobStatus.Cancelled or JobStatus.Failed))
                await automation.CancelJobAsync(job.JobId);
        }

        foreach (var request in await backups.GetRecentAsync(cancellationToken))
        {
            if (request.Status is not (BackupStatus.Done or BackupStatus.Cancelled))
                await backups.CancelAsync(request.Id, cancellationToken);
        }

        await browser.WaitUntilFreeAsync(TimeSpan.FromSeconds(45), cancellationToken);
    }

    private void DeleteOldArchives()
    {
        // The names are dates, so the order of the names is the order of time.
        foreach (var old in Directory.GetDirectories(library.ArchiveRoot).OrderDescending().Skip(KeptArchives))
        {
            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "An old archive could not be deleted");
            }
        }
    }
}
