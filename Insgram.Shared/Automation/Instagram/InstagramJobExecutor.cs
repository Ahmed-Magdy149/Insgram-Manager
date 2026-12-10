using System.Text.RegularExpressions;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Insgram_Manager.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// How a job run ended. A null status means the user paused or cancelled it, so its status must not be overwritten.
/// A paused job with a ResumeAt continues by itself at that time.
/// </summary>
public sealed record JobRunResult(JobStatus? Status, string? Message, DateTime? ResumeAt = null);

/// <summary>
/// Runs a job that targets a list of people, one person at a time in the signed-in browser.
/// Each result is saved immediately. The job pauses itself when Instagram pushes back or a daily limit is reached.
/// </summary>
public sealed partial class InstagramJobExecutor(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IServiceScopeFactory scopeFactory,
    IBrowserProfileService profileService,
    IInstagramBrowserService browserService,
    InstagramProfileActions actions,
    IAutomationProgressService progressService,
    IDailyLimitService limits,
    IOptions<AutomationOptions> automationOptions,
    IOptions<BrowserAuthOptions> browserOptions,
    ILogger<InstagramJobExecutor> logger)
{
    /// <summary>Marks account rows whose bio was read from Instagram.</summary>
    public const string ScanSessionId = "profile-scan";

    private static readonly TimeSpan RetryLater = TimeSpan.FromMinutes(10);

    private readonly AutomationOptions _options = automationOptions.Value;

    public static bool Supports(AutomationType type) => type == AutomationType.ScanProfiles || DailyLimitService.RemovalTypes.Contains(type);

    public async Task<JobRunResult> RunAsync(string jobId, AutomationType type, CancellationToken cancellationToken)
    {
        if (!await HasItemsAsync(jobId, cancellationToken))
            return new JobRunResult(JobStatus.Failed, "No people were selected. Start this job from the People page.");

        var accountKey = await GetAccountKeyAsync(jobId, cancellationToken);
        if (accountKey is null)
            return new JobRunResult(JobStatus.Paused, "Log in to Instagram first, then resume.");

        if (profileService.GetProfileDirectory(accountKey) is not { } profileDirectory)
            return new JobRunResult(JobStatus.Paused, $"This job belongs to {accountKey}. Log in with that account, then resume.");

        if (await CheckDailyLimitAsync(jobId, accountKey, type, cancellationToken) is { } limitReached)
            return limitReached;

        IPage? page = null;
        try
        {
            page = await browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            await page.RouteAsync("**/*", SkipMediaAsync);

            try
            {
                await page.GotoAsync(browserOptions.Value.BaseUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                logger.LogWarning(ex, "Could not open Instagram for job {JobId}", jobId);
                return new JobRunResult(JobStatus.Paused, "Instagram did not open. Check the internet connection.", DateTime.UtcNow + RetryLater);
            }

            if (!await browserService.IsLoggedInAsync(page, cancellationToken))
                return new JobRunResult(JobStatus.Paused, "The Instagram session ended. Log in again, then resume.");

            if (await IsOtherAccountAsync(page, accountKey, cancellationToken))
                return new JobRunResult(JobStatus.Paused, $"This job belongs to {accountKey}, but the browser is signed in to another account. Log in with {accountKey} again, then resume.");

            if (type == AutomationType.RemoveFollower)
            {
                if (await FindOwnUsernameAsync(page, accountKey, cancellationToken) is not { } ownUsername)
                    return new JobRunResult(JobStatus.Paused, "Log in with your username instead of your email or phone, then resume.");

                if (await actions.OpenFollowersListAsync(page, ownUsername, cancellationToken) is { } notOpened)
                    return new JobRunResult(JobStatus.Paused, notOpened.Note);
            }

            return await ProcessItemsAsync(page, jobId, accountKey, type, cancellationToken);
        }
        catch (BrowserBusyException ex)
        {
            return new JobRunResult(JobStatus.Paused, ex.Message, DateTime.UtcNow + RetryLater);
        }
        finally
        {
            await browserService.CloseAsync(page);
        }
    }

    private async Task<JobRunResult> ProcessItemsAsync(
        IPage page, string jobId, string accountKey, AutomationType type, CancellationToken cancellationToken)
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

            var result = await ProcessItemAsync(context, page, item.Username, type, cancellationToken);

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
        ApplicationDbContext context, IPage page, string username, AutomationType type, CancellationToken cancellationToken)
    {
        try
        {
            if (type == AutomationType.ScanProfiles)
            {
                var (scan, details) = await actions.ReadProfileAsync(page, username, cancellationToken);
                if (details is not null)
                    await SaveProfileAsync(context, username, details, cancellationToken);
                return scan;
            }

            var result = type switch
            {
                AutomationType.Unfollow => await actions.UnfollowAsync(page, username, cancellationToken),
                AutomationType.CancelPendingRequests => await actions.CancelRequestAsync(page, username, cancellationToken),
                _ => await actions.RemoveFollowerAsync(page, username, cancellationToken)
            };

            if (result.Status is JobItemStatus.Done or JobItemStatus.NotFound)
                await MarkRemovedAsync(context, username, type, cancellationToken);

            return result;
        }
        catch (PlaywrightException ex) when (page.IsClosed)
        {
            logger.LogWarning(ex, "Browser closed while processing a job");
            return new ProfileActionResult(JobItemStatus.Failed, "The browser window was closed.", MustStop: true);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            logger.LogWarning(ex, "Failed to process {Username}", username);
            return new ProfileActionResult(JobItemStatus.Failed, ex.Message.Split('\n')[0]);
        }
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

    /// <summary>
    /// The user can switch accounts inside the browser window itself. Login stores Instagram's numeric user id
    /// as the username, so it can be compared with the one in the browser.
    /// </summary>
    private async Task<bool> IsOtherAccountAsync(IPage page, string accountKey, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var expected = await context.InstagramAuthSessions
            .Where(s => s.AccountKey == accountKey)
            .Select(s => s.Username)
            .FirstOrDefaultAsync(cancellationToken);

        // When the id was not found at login, the typed name or phone number was stored instead.
        if (string.IsNullOrEmpty(expected) || expected == accountKey || !expected.All(char.IsAsciiDigit))
            return false;

        var cookies = await page.Context.CookiesAsync([browserOptions.Value.BaseUrl]);
        return cookies.FirstOrDefault(c => c.Name == "ds_user_id") is { } current && current.Value != expected;
    }

    /// <summary>People can log in with an email or phone number, but the followers list is under the username.</summary>
    private async Task<string?> FindOwnUsernameAsync(IPage page, string accountKey, CancellationToken cancellationToken)
    {
        if (UsernameRegex().IsMatch(accountKey))
            return accountKey;

        if (await actions.FindOwnUsernameAsync(page) is { } shown)
            return shown;

        // Instagram names every export file after the account it belongs to.
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var names = await context.ImportRecords
            .Where(r => r.FileName.StartsWith("instagram-"))
            .OrderByDescending(r => r.Id)
            .Select(r => r.FileName)
            .Take(20)
            .ToListAsync(cancellationToken);

        return names.Select(n => ExportFileRegex().Match(n)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
    }

    // Pages load much faster without pictures, and the buttons do not need them.
    private static Task SkipMediaAsync(IRoute route) =>
        route.Request.ResourceType is "image" or "media" or "font" ? route.AbortAsync() : route.ContinueAsync();

    // A name made only of digits is taken as a phone number.
    [GeneratedRegex(@"^(?!\d+$)[A-Za-z0-9._]{1,30}$")]
    private static partial Regex UsernameRegex();

    [GeneratedRegex(@"^instagram-([A-Za-z0-9._]{1,30})-\d{4}-\d{2}-\d{2}")]
    private static partial Regex ExportFileRegex();
}
