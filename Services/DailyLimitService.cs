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

        return new DailyUsage(
            isScan ? options.Value.MaxProfileScansPerDay : await GetRemovalLimitAsync(),
            await done.CountAsync(cancellationToken),
            newest?.AddDays(1).AddMinutes(1));
    }
}
