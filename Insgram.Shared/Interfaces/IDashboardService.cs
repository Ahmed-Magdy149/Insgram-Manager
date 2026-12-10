using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Interfaces;

/// <summary>
/// Provides aggregated dashboard statistics, relationship breakdowns,
/// and import history for the analytics dashboard.
/// All methods are asynchronous and read-only.
/// </summary>
public interface IDashboardService
{
    /// <summary>
    /// Returns recent import history records, ordered by most recent first.
    /// </summary>
    Task<IReadOnlyList<ImportHistoryItem>> GetImportHistoryAsync(int maxRecords = 10);
}

/// <summary>
/// A single import history record for the dashboard table.
/// </summary>
public sealed record ImportHistoryItem
{
    public string SessionId { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public DateTime StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string Status { get; init; } = string.Empty;
    public int TotalRecords { get; init; }
    public int ImportedRecords { get; init; }
    public int AccountCount { get; init; }
    public int RelationshipCount { get; init; }
    public string? ErrorMessage { get; init; }

    public TimeSpan? Duration => CompletedAt.HasValue ? CompletedAt - StartedAt : null;
}
