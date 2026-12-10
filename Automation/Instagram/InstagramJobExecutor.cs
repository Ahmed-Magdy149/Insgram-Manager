using System.Text.RegularExpressions;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// How a job run ended. A null status means the user paused or cancelled it, so its status must not be overwritten.
/// </summary>
public sealed record JobRunResult(JobStatus? Status, string? Message);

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
    IOptions<AutomationOptions> automationOptions,
    IOptions<BrowserAuthOptions> browserOptions,
    ILogger<InstagramJobExecutor> logger)
{
    /// <summary>Marks account rows whose bio was read from Instagram.</summary>
    public const string ScanSessionId = "profile-scan";

    private static readonly AutomationType[] RemovalTypes =
        [AutomationType.Unfollow, AutomationType.CancelPendingRequests, AutomationType.RemoveFollower];

    private readonly AutomationOptions _options = automationOptions.Value;

    public static bool Supports(AutomationType type) => type == AutomationType.ScanProfiles || RemovalTypes.Contains(type);

    public async Task<JobRunResult> RunAsync(string jobId, AutomationType type, CancellationToken cancellationToken)
    {
        if (!await HasItemsAsync(jobId, cancellationToken))
            return new JobRunResult(JobStatus.Failed, "No people were selected. Start this job from the People page.");

        var accountKey = await GetAccountKeyAsync(cancellationToken);
        var profileDirectory = accountKey is null ? null : profileService.GetProfileDirectory(accountKey);
        if (accountKey is null || profileDirectory is null)
            return new JobRunResult(JobStatus.Paused, "Log in to Instagram first, then resume.");

        IPage? page = null;
        try
        {
            page = await browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            await page.RouteAsync("**/*", SkipMediaAsync);
            await page.GotoAsync(browserOptions.Value.BaseUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded });

            if (!await browserService.IsLoggedInAsync(page, cancellationToken))
                return new JobRunResult(JobStatus.Paused, "The Instagram session ended. Log in again, then resume.");

            if (type == AutomationType.RemoveFollower)
            {
                if (await FindOwnUsernameAsync(page, accountKey, cancellationToken) is not { } ownUsername)
                    return new JobRunResult(JobStatus.Paused, "Log in with your username instead of your email or phone, then resume.");

                if (await actions.OpenFollowersListAsync(page, ownUsername, cancellationToken) is { } notOpened)
                    return new JobRunResult(JobStatus.Paused, notOpened.Note);
            }

            return await ProcessItemsAsync(page, jobId, type, cancellationToken);
        }
        catch (BrowserBusyException ex)
        {
            return new JobRunResult(JobStatus.Paused, ex.Message);
        }
        finally
        {
            await browserService.CloseAsync(page);
        }
    }

    private async Task<JobRunResult> ProcessItemsAsync(IPage page, string jobId, AutomationType type, CancellationToken cancellationToken)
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

            if (await IsDailyLimitReachedAsync(context, type, cancellationToken))
                return new JobRunResult(JobStatus.Paused, "The daily limit was reached. Resume tomorrow; the job continues where it stopped.");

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

    private async Task<bool> IsDailyLimitReachedAsync(ApplicationDbContext context, AutomationType type, CancellationToken cancellationToken)
    {
        var isScan = type == AutomationType.ScanProfiles;
        AutomationType[] types = isScan ? [AutomationType.ScanProfiles] : RemovalTypes;
        var since = DateTime.UtcNow.AddDays(-1);

        var done = await context.AutomationJobItems
            .Where(i => i.Status == JobItemStatus.Done && i.CompletedAt >= since)
            .Where(i => context.AutomationJobs.Any(j => j.JobId == i.JobId && types.Contains(j.Type)))
            .CountAsync(cancellationToken);

        return done >= (isScan ? _options.MaxProfileScansPerDay : _options.MaxRemovalsPerDay);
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

    private async Task<string?> GetAccountKeyAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IApplicationSessionService>().GetCurrentAccountKeyAsync(cancellationToken);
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
