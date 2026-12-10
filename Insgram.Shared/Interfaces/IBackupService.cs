using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Interfaces;

/// <summary>What the user picked in the "Get a new backup" window.</summary>
public sealed class BackupOptions
{
    public string AccountKey { get; set; } = string.Empty;
    public BackupDestination Destination { get; set; } = BackupDestination.Device;
    public BackupDateRange DateRange { get; set; } = BackupDateRange.AllTime;
    public bool FollowersOnly { get; set; } = true;
}

/// <summary>
/// Stores backup requests and their progress. The work itself is done by the backup worker.
/// </summary>
public interface IBackupService
{
    Task<IReadOnlyList<BackupRequest>> GetRecentAsync(CancellationToken cancellationToken = default);

    /// <summary>Queues a new backup. Throws <see cref="InvalidOperationException"/> when one is already running for the account.</summary>
    Task StartAsync(BackupOptions options, CancellationToken cancellationToken = default);

    /// <summary>Continues a stopped request, or checks a waiting one right away, with the browser window visible.</summary>
    Task ContinueAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>The user asked Instagram for the export by hand, so only wait for the file.</summary>
    Task MarkRequestedAsync(int id, CancellationToken cancellationToken = default);

    Task CancelAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>The next request that has something to do now, or null.</summary>
    Task<BackupRequest?> GetDueAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves a change and tells open pages. Returns false when the request is already finished or cancelled.</summary>
    Task<bool> UpdateAsync(int id, Action<BackupRequest> change, CancellationToken cancellationToken = default);

    /// <summary>Puts requests that were interrupted by closing the app back into a safe state.</summary>
    Task RecoverInterruptedAsync(CancellationToken cancellationToken = default);

    /// <summary>A token that is cancelled when the user cancels this request.</summary>
    CancellationToken GetCancellationToken(int id);
}
