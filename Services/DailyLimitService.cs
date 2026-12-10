using Insgram_Manager.Data;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Services;

public sealed class DailyLimitService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    ISettingsService settings,
    IOptions<AutomationOptions> options) : IDailyLimitService
{
    public const int MaxRemovalLimit = 5000;

    private const string SettingKey = "Automation.MaxRemovalsPerDay";
    private const string CarriedKey = "Automation.CarriedUsage";

    /// <summary>What an account did in jobs that are deleted now.</summary>
    private sealed record CarriedUsage(string AccountKey, bool IsScan, int Done, DateTime NewestAt);

    public static readonly IReadOnlyList<AutomationType> RemovalTypes =
        [AutomationType.Unfollow, AutomationType.CancelPendingRequests, AutomationType.RemoveFollower];

    public async Task<int> GetRemovalLimitAsync()
    {
        var saved = await settings.GetAsync<int>(SettingKey);
        return saved is { Success: true, Data: > 0 } ? saved.Data : options.Value.MaxRemovalsPerDay;
    }

    public async Task SetRemovalLimitAsync(int limit)
    {
        if (limit is < 1 or > MaxRemovalLimit)
            throw new ArgumentOutOfRangeException(nameof(limit), $"Choose a number from 1 to {MaxRemovalLimit:N0}.");

        await settings.SetAsync(SettingKey, limit);
    }

    public async Task<DailyUsage> GetUsageAsync(string accountKey, AutomationType type, CancellationToken cancellationToken = default)
    {
        var isScan = type == AutomationType.ScanProfiles;
        var types = isScan ? [AutomationType.ScanProfiles] : RemovalTypes.ToArray();
        var since = DateTime.UtcNow.AddDays(-1);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var done = context.AutomationJobItems
            .Where(i => i.Status == JobItemStatus.Done && i.CompletedAt >= since)
            .Where(i => context.AutomationJobs.Any(j => j.JobId == i.JobId && j.AccountKey == accountKey && types.Contains(j.Type)));

        var newest = await done.MaxAsync(i => i.CompletedAt, cancellationToken);
        var count = await done.CountAsync(cancellationToken);

        if ((await GetCarriedAsync()).FirstOrDefault(c => c.AccountKey == accountKey && c.IsScan == isScan && c.NewestAt >= since) is { } carried)
        {
            count += carried.Done;
            newest = newest > carried.NewestAt ? newest : carried.NewestAt;
        }

        return new DailyUsage(
            isScan ? options.Value.MaxProfileScansPerDay : await GetRemovalLimitAsync(),
            count,
            newest?.AddDays(1).AddMinutes(1));
    }

    public async Task CarryUsageOverAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var accounts = await context.AutomationJobs
            .Where(j => j.AccountKey != null)
            .Select(j => j.AccountKey!)
            .Distinct()
            .ToListAsync(cancellationToken);

        var carried = new List<CarriedUsage>();
        foreach (var account in accounts.Union((await GetCarriedAsync()).Select(c => c.AccountKey)))
        {
            foreach (var type in new[] { AutomationType.Unfollow, AutomationType.ScanProfiles })
            {
                if (await GetUsageAsync(account, type, cancellationToken) is { Done: > 0, NextBatchAt: { } next } usage)
                    carried.Add(new(account, type == AutomationType.ScanProfiles, usage.Done, next.AddDays(-1).AddMinutes(-1)));
            }
        }

        await settings.SetAsync(CarriedKey, carried);
    }

    private async Task<List<CarriedUsage>> GetCarriedAsync() =>
        await settings.GetAsync<List<CarriedUsage>>(CarriedKey) is { Success: true, Data: { } carried } ? carried : [];
}
