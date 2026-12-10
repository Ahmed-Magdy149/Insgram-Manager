using Insgram_Manager.Import.Models;
using Insgram_Manager.Interfaces;
using Microsoft.Extensions.Logging;

namespace Insgram_Manager.Services;

/// <summary>
/// Service for broadcasting import progress updates to open pages.
/// Used by ImportService to push real-time progress, statistics, and completion events.
/// </summary>
public interface IImportProgressService
{
    Task NotifyProgressAsync(string sessionId, ImportStatistics statistics, ImportSessionStatus status);

    Task NotifyStartedAsync(string sessionId, string fileName);

    Task NotifyCompletedAsync(string sessionId, ImportStatistics statistics);

    Task NotifyFailedAsync(string sessionId, string errorMessage);
}

/// <summary>
/// Implementation of IImportProgressService.
/// Broadcasts import progress to all open pages.
/// </summary>
public sealed class ImportProgressService : IImportProgressService
{
    private readonly LiveUpdates _updates;
    private readonly IDataOverviewService _overview;
    private readonly ILogger<ImportProgressService> _logger;

    public ImportProgressService(LiveUpdates updates, IDataOverviewService overview, ILogger<ImportProgressService> logger)
    {
        _updates = updates;
        _overview = overview;
        _logger = logger;
    }

    public async Task NotifyProgressAsync(string sessionId, ImportStatistics statistics, ImportSessionStatus status)
    {
        _logger.LogDebug("Import progress: {SessionId} — {Progress}% — {Status}",
            sessionId, statistics.ProgressPercentage, status);

        await _updates.SendAsync("ImportProgress", new
        {
            SessionId = sessionId,
            Status = status.ToString(),
            statistics.TotalRecords,
            statistics.ImportedRecords,
            statistics.SkippedRecords,
            statistics.FailedRecords,
            statistics.DuplicateRecords,
            statistics.ProcessedRecords,
            statistics.ProgressPercentage
        });
    }

    public async Task NotifyStartedAsync(string sessionId, string fileName)
    {
        _logger.LogInformation("Import started: {SessionId} — {FileName}", sessionId, fileName);
        await _updates.SendAsync("ImportStarted", new { SessionId = sessionId, FileName = fileName });
    }

    public async Task NotifyCompletedAsync(string sessionId, ImportStatistics statistics)
    {
        _logger.LogInformation("Import completed: {SessionId} — {Imported}/{Total} records",
            sessionId, statistics.ImportedRecords, statistics.TotalRecords);
        _overview.Invalidate();
        await _updates.SendAsync("ImportCompleted", new
        {
            SessionId = sessionId,
            statistics.TotalRecords,
            statistics.ImportedRecords,
            statistics.SkippedRecords,
            statistics.FailedRecords,
            statistics.DuplicateRecords
        });
    }

    public async Task NotifyFailedAsync(string sessionId, string errorMessage)
    {
        _logger.LogError("Import failed: {SessionId} — {Error}", sessionId, errorMessage);
        await _updates.SendAsync("ImportFailed", new { SessionId = sessionId, Error = errorMessage });
    }
}
