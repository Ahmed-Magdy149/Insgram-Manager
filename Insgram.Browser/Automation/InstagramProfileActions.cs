using System.Text.RegularExpressions;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Options;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// Outcome of one action on one profile. <see cref="MustStop"/> means Instagram refused or the session ended,
/// so the caller must not continue with the next person.
/// </summary>
public sealed record ProfileActionResult(JobItemStatus Status, string? Note = null, bool MustStop = false);

/// <summary>
/// What a profile page says about a person.
/// </summary>
public sealed record ProfileDetails(string? FullName, string? Biography, int? Followers, int? Following);

/// <summary>
/// Performs single actions on Instagram pages in an already signed-in browser.
/// Every action waits for the page to reach the expected state instead of sleeping,
/// and reports success only after Instagram shows the new state.
/// </summary>
public sealed partial class InstagramProfileActions(IOptions<BrowserAuthOptions> options, ILogger<InstagramProfileActions> logger)
{
    private const float PageReadyTimeoutMs = 15000;
    private const float HeaderTimeoutMs = 5000;
    private static readonly TimeSpan StateChangeTimeout = TimeSpan.FromSeconds(10);

    private readonly BrowserAuthOptions _options = options.Value;

    private enum FollowState { Following, Requested, NotFollowing, NotFound, Stopped, Unknown }

    public Task<ProfileActionResult> UnfollowAsync(IPage page, string username, CancellationToken cancellationToken)
        => EndFollowAsync(page, username, FollowState.Following, cancellationToken);

    /// <summary>
    /// Withdraws a follow request. A request that was accepted in the meantime is left alone.
    /// </summary>
    public Task<ProfileActionResult> CancelRequestAsync(IPage page, string username, CancellationToken cancellationToken)
        => EndFollowAsync(page, username, FollowState.Requested, cancellationToken);

    public async Task<(ProfileActionResult Result, ProfileDetails? Details)> ReadProfileAsync(
        IPage page, string username, CancellationToken cancellationToken)
    {
        var (state, note, _) = await OpenProfileAsync(page, username, cancellationToken);
        if (ToEarlyResult(state, note) is { } early)
            return (early, null);

        var description = await page.EvaluateAsync<string?>(
            "() => document.querySelector('meta[name=\"description\"]')?.content ?? document.querySelector('meta[property=\"og:description\"]')?.content ?? null");

        var details = ProfileDescriptionParser.Parse(description);
        return details is null
            ? (new ProfileActionResult(JobItemStatus.Failed, "Instagram did not provide profile details."), null)
            : (new ProfileActionResult(JobItemStatus.Done, details.Biography is null ? "No bio" : null), details);
    }

    /// <summary>
    /// Reads the signed-in user's name from the Profile link in Instagram's menu, or null when it is not shown.
    /// </summary>
    public async Task<string?> FindOwnUsernameAsync(IPage page)
    {
        try
        {
            var link = page.GetByRole(AriaRole.Link, new() { NameRegex = new Regex("Profile$") }).First;
            var href = await link.GetAttributeAsync("href", new() { Timeout = HeaderTimeoutMs });
            var match = Regex.Match(href ?? string.Empty, @"^/([A-Za-z0-9._]{1,30})/?$");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens the signed-in user's own followers list, ready for <see cref="RemoveFollowerAsync"/>.
    /// Returns null when the list is open.
    /// </summary>
    public async Task<ProfileActionResult?> OpenFollowersListAsync(IPage page, string ownUsername, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var response = await GoToAsync(page, $"{_options.BaseUrl}/{Uri.EscapeDataString(ownUsername)}/");
        if (await DetectStopAsync(page, response) is { } stop)
            return new ProfileActionResult(JobItemStatus.Failed, stop, MustStop: true);

        try
        {
            await page.Locator($"a[href*='/{ownUsername}/followers']").First.ClickAsync(new() { Timeout = PageReadyTimeoutMs });
            await page.Locator("[role=dialog] input").First.WaitForAsync(new() { Timeout = PageReadyTimeoutMs });
            return null;
        }
        catch (TimeoutException)
        {
            return new ProfileActionResult(JobItemStatus.Failed, "Could not open your followers list.", MustStop: true);
        }
    }

    /// <summary>
    /// Removes someone who follows the signed-in user. Requires the followers list to be open.
    /// </summary>
    public async Task<ProfileActionResult> RemoveFollowerAsync(IPage page, string username, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dialog = page.Locator("[role=dialog]").First;
        await dialog.Locator("input").First.FillAsync(username);

        // The row is the closest ancestor of the profile link that also holds a Remove button.
        var row = dialog
            .Locator($"a[href='/{username}/'], a[href$='instagram.com/{username}/']").First
            .Locator("xpath=ancestor::*[.//*[self::button or @role='button'][normalize-space()='Remove']][1]");

        try
        {
            await row.WaitForAsync(new() { Timeout = (float)StateChangeTimeout.TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            return await DetectStopAsync(page, null) is { } stop
                ? new ProfileActionResult(JobItemStatus.Failed, stop, MustStop: true)
                : new ProfileActionResult(JobItemStatus.NotFound, "Not in your followers list.");
        }

        // If the ancestor covers several rows, the right button is ambiguous. Never guess.
        var removeInRow = row.Locator("button, [role=button]").Filter(new() { HasTextRegex = RemoveText() });
        if (await removeInRow.CountAsync() != 1)
            return new ProfileActionResult(JobItemStatus.Failed, "Could not tell which Remove button belongs to this person.");

        await removeInRow.ClickAsync();

        var confirm = page.Locator("[role=dialog]").Last.Locator("button, [role=button]").Filter(new() { HasTextRegex = RemoveText() });
        var confirmed = false;

        return await PollAsync(page, async () =>
        {
            var dialogs = await page.Locator("[role=dialog]").CountAsync();
            if (!confirmed && dialogs > 1 && await confirm.CountAsync() == 1)
            {
                await confirm.ClickAsync();
                confirmed = true;
                return false;
            }

            return dialogs == 1 && await row.CountAsync() == 0;
        }, cancellationToken);
    }

    private async Task<ProfileActionResult> EndFollowAsync(IPage page, string username, FollowState expected, CancellationToken cancellationToken)
    {
        var (state, note, buttons) = await OpenProfileAsync(page, username, cancellationToken);
        if (ToEarlyResult(state, note) is { } early)
            return early;

        if (state == FollowState.NotFollowing)
            return new ProfileActionResult(JobItemStatus.Skipped, "You were not following or requesting this person.");

        if (state != expected)
        {
            return new ProfileActionResult(JobItemStatus.Skipped, state == FollowState.Following
                ? "The request was already accepted, so you follow this person now."
                : "This is still a pending request, not a follow.");
        }

        await buttons.First.ClickAsync();

        var unfollow = page.Locator("button, [role=button]").Filter(new() { HasTextRegex = UnfollowText() });
        var confirmed = false;

        var result = await PollAsync(page, async () =>
        {
            if (!confirmed && await unfollow.CountAsync() > 0 && await unfollow.Last.IsVisibleAsync())
            {
                await unfollow.Last.ClickAsync();
                confirmed = true;
                return false;
            }

            return await ReadStateAsync(buttons) == FollowState.NotFollowing;
        }, cancellationToken);

        if (result.Status == JobItemStatus.Failed)
            logger.LogWarning("Follow state did not change for {Username}: {Note}", username, result.Note);

        return result;
    }

    private static async Task<ProfileActionResult> PollAsync(IPage page, Func<Task<bool>> isDone, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + StateChangeTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await DetectStopAsync(page, null) is { } stop)
                return new ProfileActionResult(JobItemStatus.Failed, stop, MustStop: true);

            if (await isDone())
                return new ProfileActionResult(JobItemStatus.Done);

            await page.WaitForTimeoutAsync(150);
        }

        return new ProfileActionResult(JobItemStatus.Failed, "Instagram did not confirm the change.");
    }

    private async Task<(FollowState State, string? Note, ILocator Buttons)> OpenProfileAsync(
        IPage page, string username, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // "Suggested for you" also shows Follow buttons, sometimes before the profile's own button appears.
        // The profile's button is in the page header, so that one is always preferred.
        var anywhere = FollowButtons(page.Locator("body"));
        var inHeader = FollowButtons(page.Locator("header"));

        var response = await GoToAsync(page, $"{_options.BaseUrl}/{Uri.EscapeDataString(username)}/");
        if (await DetectStopAsync(page, response) is { } stop)
            return (FollowState.Stopped, stop, inHeader);

        var unavailable = page.GetByText(UnavailableText());
        if (!await AppearsAsync(anywhere.Or(unavailable), PageReadyTimeoutMs))
        {
            return await DetectStopAsync(page, null) is { } lateStop
                ? (FollowState.Stopped, lateStop, inHeader)
                : (FollowState.Unknown, "The profile page did not load as expected.", inHeader);
        }

        if (await unavailable.CountAsync() > 0)
            return (FollowState.NotFound, "The account was deleted, renamed or is unavailable.", inHeader);

        var buttons = await AppearsAsync(inHeader, HeaderTimeoutMs) ? inHeader : anywhere;
        var state = await ReadStateAsync(buttons);
        return (state, state == FollowState.Unknown ? "Could not read the follow button." : null, buttons);
    }

    private static async Task<bool> AppearsAsync(ILocator locator, float timeoutMs)
    {
        try
        {
            await locator.First.WaitForAsync(new() { Timeout = timeoutMs });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private Task<IResponse?> GoToAsync(IPage page, string url) =>
        page.GotoAsync(url, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = _options.NavigationTimeoutSeconds * 1000f
        });

    private static ProfileActionResult? ToEarlyResult(FollowState state, string? note) => state switch
    {
        FollowState.Stopped => new ProfileActionResult(JobItemStatus.Failed, note, MustStop: true),
        FollowState.NotFound => new ProfileActionResult(JobItemStatus.NotFound, note),
        FollowState.Unknown => new ProfileActionResult(JobItemStatus.Failed, note),
        _ => null
    };

    private static ILocator FollowButtons(ILocator scope) =>
        scope.Locator("button, [role=button]").Filter(new() { HasTextRegex = FollowButtonText() });

    private static async Task<FollowState> ReadStateAsync(ILocator buttons)
    {
        if (await buttons.CountAsync() == 0)
            return FollowState.Unknown;

        var text = (await buttons.First.TextContentAsync())?.Trim() ?? string.Empty;
        if (text.StartsWith("Following", StringComparison.OrdinalIgnoreCase))
            return FollowState.Following;

        return text.StartsWith("Requested", StringComparison.OrdinalIgnoreCase)
            ? FollowState.Requested
            : FollowState.NotFollowing;
    }

    private static async Task<string?> DetectStopAsync(IPage page, IResponse? response)
    {
        if (response?.Status == 429)
            return "Instagram is limiting requests. Wait a few hours before resuming.";

        var url = page.Url;
        if (url.Contains("/accounts/login", StringComparison.OrdinalIgnoreCase))
            return "The Instagram session ended. Log in again, then resume.";

        if (url.Contains("/challenge", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("/checkpoint", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("/accounts/suspended", StringComparison.OrdinalIgnoreCase))
            return "Instagram asks you to verify your account. Complete it yourself, then resume.";

        return await page.Locator("[role=dialog]").Filter(new() { HasTextRegex = BlockedText() }).CountAsync() > 0
            ? "Instagram temporarily blocked this action. Wait at least a day before resuming."
            : null;
    }

    [GeneratedRegex(@"^\s*(Following|Requested|Follow Back|Follow(?!ers|ed|ing))", RegexOptions.IgnoreCase)]
    private static partial Regex FollowButtonText();

    [GeneratedRegex(@"^\s*Unfollow\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UnfollowText();

    [GeneratedRegex(@"^\s*Remove\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex RemoveText();

    [GeneratedRegex(@"this page isn.t available|profile isn.t available", RegexOptions.IgnoreCase)]
    private static partial Regex UnavailableText();

    [GeneratedRegex(@"try again later|action blocked|we restrict certain activity|we limit how often", RegexOptions.IgnoreCase)]
    private static partial Regex BlockedText();
}
