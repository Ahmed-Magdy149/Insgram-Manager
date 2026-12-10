using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Interfaces;

/// <summary>What one account did in the last 24 hours against its limit.</summary>
/// <param name="NextBatchAt">When everything counted here is older than 24 hours, so a full batch fits again.</param>
public sealed record DailyUsage(int Limit, int Done, DateTime? NextBatchAt)
{
    public bool IsReached => Done >= Limit;
}

/// <summary>
/// The app's own daily limit on jobs. Instagram does not publish a limit, so the user can change this one.
/// </summary>
public interface IDailyLimitService
{
    /// <summary>Unfollows, cancelled requests and removed followers allowed per account in any 24 hours.</summary>
    Task<int> GetRemovalLimitAsync();

    Task SetRemovalLimitAsync(int limit);

    Task<DailyUsage> GetUsageAsync(string accountKey, AutomationType type, CancellationToken cancellationToken = default);

    /// <summary>Remembers today's usage before the jobs it is counted from are deleted.</summary>
    Task CarryUsageOverAsync(CancellationToken cancellationToken = default);
}
