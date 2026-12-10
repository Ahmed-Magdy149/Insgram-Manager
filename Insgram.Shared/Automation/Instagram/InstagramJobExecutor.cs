using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Insgram_Manager.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// How a job run ended. A null status means the user paused or cancelled it, so its status must not be overwritten.
/// A paused job with a ResumeAt continues by itself at that time.
/// </summary>
public sealed record JobRunResult(JobStatus? Status, string? Message, DateTime? ResumeAt = null);

/// <summary>
/// Runs a job that targets a list of people, one person at a time in the signed-in Instagram.
/// Each result is saved immediately. The job pauses itself when Instagram pushes back or a daily limit is reached.
/// </summary>
public sealed class InstagramJobExecutor(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IServiceScopeFactory scopeFactory,
    IInstagramDriver driver,
    IAutomationProgressService progressService,
    IDailyLimitService limits,
    IOptions<AutomationOptions> automationOptions)
{
    /// <summary>Marks account rows whose bio was read from Instagram.</summary>
    public const string ScanSessionId = "profile-scan";

    private readonly AutomationOptions _options = automationOptions.Value;

    public static bool Supports(AutomationType type) => type == AutomationType.ScanProfiles || DailyLimitService.RemovalTypes.Contains(type);

    public async Task<JobRunResult> RunAsync(string jobId, AutomationType type, CancellationToken cancellationToken)
    {
        if (!await HasItemsAsync(jobId, cancellationToken))
            return new JobRunResult(JobStatus.Failed, "No people were selected. Start this job from the People page.");

        var accountKey = await GetAccountKeyAsync(jobId, cancellationToken);
        if (accountKey is null)
            return new JobRunResult(JobStatus.Paused, "Log in to Instagram first, then resume.");

        if (await CheckDailyLimitAsync(jobId, accountKey, type, cancellationToken) is { } limitReached)
            return limitReached;

        var (run, problem) = await driver.OpenAsync(accountKey, type, cancellationToken);
        if (run is null)
            return problem ?? new JobRunResult(JobStatus.Paused, "Instagram did not open.");

        await using (run)
            return await ProcessItemsAsync(run, jobId, accountKey, type, cancellationToken);
    }

    private async Task<JobRunResult> ProcessItemsAsync(
        IInstagramRun run, string jobId, string accountKey, AutomationType type, CancellationToken cancellationToken)
    {
        var failuresInARow = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

            var status = await context.AutomationJobs
                .Where(j => j.JobId == jobId)
                .Select(j => (JobStatus?)j.Status)
                .FirstOrDefaultAsync(cancellationToken);
            if (status != JobStatus.Running)
                return new JobRunResult(null, null);

            var item = await context.AutomationJobItems
                .Where(i => i.JobId == jobId && i.Status == JobItemStatus.Pending)
                .OrderBy(i => i.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (item is null)
                return new JobRunResult(JobStatus.Completed, await SummarizeAsync(context, jobId, cancellationToken));

            if (await CheckDailyLimitAsync(jobId, accountKey, type, cancellationToken) is { } limitReached)
                return limitReached;

            var result = await ProcessItemAsync(context, run, item.Username, type, cancellationToken);

            if (result.MustStop)
                return new JobRunResult(JobStatus.Paused, result.Note);

            item.Status = result.Status;
            item.Note = result.Note;
            item.CompletedAt = item.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            await progressService.NotifyJobProgressAsync(jobId);

            failuresInARow = result.Status == JobItemStatus.Failed ? failuresInARow + 1 : 0;
            if (failuresInARow >= _options.MaxConsecutiveFailures)
                return new JobRunResult(JobStatus.Paused, $"{failuresInARow} people failed in a row, so the job stopped. Last reason: {result.Note}");

            await Task.Delay(_options.DelayBetweenActionsMs, cancellationToken);
        }
    }

    private async Task<ProfileActionResult> ProcessItemAsync(
        ApplicationDbContext context, IInstagramRun run, string username, AutomationType type, CancellationToken cancellationToken)
    {
        if (type == AutomationType.ScanProfiles)
        {
            var (scan, details) = await run.ReadProfileAsync(username, cancellationToken);
            if (details is not null)
                await SaveProfileAsync(context, username, details, cancellationToken);
            return scan;
        }

        var result = await run.ApplyAsync(username, type, cancellationToken);
        if (result.Status is JobItemStatus.Done or JobItemStatus.NotFound)
            await MarkRemovedAsync(context, username, type, cancellationToken);

        return result;
    }

    private static async Task MarkRemovedAsync(ApplicationDbContext context, string username, AutomationType type, CancellationToken cancellationToken)
    {
        var relationshipType = type switch
        {
            AutomationType.Unfollow => RelationshipType.Following,
            AutomationType.CancelPendingRequests => RelationshipType.PendingRequests,
            _ => RelationshipType.Followers
        };

        var rows = await context.InstagramRelationships
            .Where(r => r.Username == username && r.RelationshipType == relationshipType)
            .ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            row.UpdatedAt = DateTime.UtcNow;

            if (type == AutomationType.CancelPendingRequests)
            {
                row.IsCancelled = true;
                row.CancelledAt = DateTime.UtcNow;
            }
            else
            {
                row.RemovedAt = DateTime.UtcNow;
            }
        }
    }

    private static async Task SaveProfileAsync(ApplicationDbContext context, string username, ProfileDetails details, CancellationToken cancellationToken)
    {
        var account = await context.InstagramAccounts.FirstOrDefaultAsync(a => a.Username == username, cancellationToken);
        if (account is null)
        {
            account = new InstagramAccount { Username = username };
            context.InstagramAccounts.Add(account);
        }

        account.FullName = details.FullName ?? account.FullName;
        account.Biography = details.Biography;
        account.FollowerCount = details.Followers ?? account.FollowerCount;
        account.FollowingCount = details.Following ?? account.FollowingCount;
        account.ImportSessionId = ScanSessionId;
        account.UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Returns how to pause when the account used up its limit, otherwise null.</summary>
    private async Task<JobRunResult?> CheckDailyLimitAsync(string jobId, string accountKey, AutomationType type, CancellationToken cancellationToken)
    {
        var usage = await limits.GetUsageAsync(accountKey, type, cancellationToken);
        if (!usage.IsReached)
            return null;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var left = await context.AutomationJobItems
            .CountAsync(i => i.JobId == jobId && i.Status == JobItemStatus.Pending, cancellationToken);

        return new JobRunResult(
            JobStatus.Paused,
            $"{usage.Done:N0} done in the last 24 hours, which is your daily limit. {left:N0} left.",
            usage.NextBatchAt);
    }

    private static async Task<string> SummarizeAsync(ApplicationDbContext context, string jobId, CancellationToken cancellationToken)
    {
        var counts = await context.AutomationJobItems
            .Where(i => i.JobId == jobId)
            .GroupBy(i => i.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        int Count(JobItemStatus status) => counts.GetValueOrDefault(status);
        return $"{Count(JobItemStatus.Done)} done, {Count(JobItemStatus.Skipped)} skipped, " +
               $"{Count(JobItemStatus.NotFound)} not found, {Count(JobItemStatus.Failed)} failed";
    }

    private async Task<bool> HasItemsAsync(string jobId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.AutomationJobItems.AnyAsync(i => i.JobId == jobId, cancellationToken);
    }

    /// <summary>The account the job belongs to. A job created before anyone logged in takes the current account.</summary>
    private async Task<string?> GetAccountKeyAsync(string jobId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var job = await context.AutomationJobs.FirstAsync(j => j.JobId == jobId, cancellationToken);
        if (job.AccountKey is not null)
            return job.AccountKey;

        await using var scope = scopeFactory.CreateAsyncScope();
        job.AccountKey = await scope.ServiceProvider.GetRequiredService<IApplicationSessionService>().GetCurrentAccountKeyAsync(cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        return job.AccountKey;
    }
}
