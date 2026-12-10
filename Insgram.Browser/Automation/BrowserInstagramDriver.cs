using System.Text.RegularExpressions;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>Runs jobs in the Chrome browser of the account that logged in through the app.</summary>
public sealed partial class BrowserInstagramDriver(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IBrowserProfileService profileService,
    IInstagramBrowserService browserService,
    InstagramProfileActions actions,
    IOptions<BrowserAuthOptions> browserOptions,
    ILogger<BrowserInstagramDriver> logger) : IInstagramDriver
{
    private static readonly TimeSpan RetryLater = TimeSpan.FromMinutes(10);

    public async Task<DriverStart> OpenAsync(string accountKey, AutomationType type, CancellationToken cancellationToken)
    {
        if (profileService.GetProfileDirectory(accountKey) is not { } profileDirectory)
            return Wait($"This job belongs to {accountKey}. Log in with that account, then resume.");

        IPage? page = null;
        DriverStart? start = null;
        try
        {
            page = await browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            return start = await PrepareAsync(page, accountKey, type, cancellationToken);
        }
        catch (BrowserBusyException ex)
        {
            return Wait(ex.Message, DateTime.UtcNow + RetryLater);
        }
        finally
        {
            if (start?.Run is null)
                await browserService.CloseAsync(page);
        }
    }

    private async Task<DriverStart> PrepareAsync(IPage page, string accountKey, AutomationType type, CancellationToken cancellationToken)
    {
        await page.RouteAsync("**/*", SkipMediaAsync);

        try
        {
            await page.GotoAsync(browserOptions.Value.BaseUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            logger.LogWarning(ex, "Could not open Instagram");
            return Wait("Instagram did not open. Check the internet connection.", DateTime.UtcNow + RetryLater);
        }

        if (!await browserService.IsLoggedInAsync(page, cancellationToken))
            return Wait("The Instagram session ended. Log in again, then resume.");

        if (await IsOtherAccountAsync(page, accountKey, cancellationToken))
            return Wait($"This job belongs to {accountKey}, but the browser is signed in to another account. Log in with {accountKey} again, then resume.");

        if (type == AutomationType.RemoveFollower)
        {
            if (await FindOwnUsernameAsync(page, accountKey, cancellationToken) is not { } ownUsername)
                return Wait("Log in with your username instead of your email or phone, then resume.");

            if (await actions.OpenFollowersListAsync(page, ownUsername, cancellationToken) is { } notOpened)
                return Wait(notOpened.Note);
        }

        return new DriverStart(new BrowserRun(page, browserService, actions, logger));
    }

    private static DriverStart Wait(string? message, DateTime? resumeAt = null) =>
        new(null, new JobRunResult(JobStatus.Paused, message, resumeAt));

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

    private sealed class BrowserRun(
        IPage page, IInstagramBrowserService browserService, InstagramProfileActions actions, ILogger logger) : IInstagramRun
    {
        public Task<ProfileActionResult> ApplyAsync(string username, AutomationType type, CancellationToken cancellationToken) =>
            GuardAsync(username, () => type switch
            {
                AutomationType.Unfollow => actions.UnfollowAsync(page, username, cancellationToken),
                AutomationType.CancelPendingRequests => actions.CancelRequestAsync(page, username, cancellationToken),
                _ => actions.RemoveFollowerAsync(page, username, cancellationToken)
            });

        public async Task<(ProfileActionResult Result, ProfileDetails? Details)> ReadProfileAsync(string username, CancellationToken cancellationToken)
        {
            ProfileDetails? details = null;
            var result = await GuardAsync(username, async () =>
            {
                (var scan, details) = await actions.ReadProfileAsync(page, username, cancellationToken);
                return scan;
            });
            return (result, details);
        }

        public async ValueTask DisposeAsync() => await browserService.CloseAsync(page);

        private async Task<ProfileActionResult> GuardAsync(string username, Func<Task<ProfileActionResult>> action)
        {
            try
            {
                return await action();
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
    }
}
