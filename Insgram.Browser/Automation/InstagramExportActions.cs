using System.Text.RegularExpressions;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Options;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

public enum ExportCheckOutcome
{
    NotReady,
    Downloaded,
    NeedsUser,

    /// <summary>Instagram lists neither a running export nor a new file.</summary>
    Missing
}

public sealed record ExportCheckResult(ExportCheckOutcome Outcome, IReadOnlyList<string> Files, string? Note = null);

/// <summary>
/// Drives Instagram's "Export your information" screens: asks for an export, and downloads it when it is ready.
/// It reads the visible text to know which screen is open, so the user can take over at any point
/// (password, Google sign-in, a screen that changed) and the flow continues from wherever they left it.
/// </summary>
public sealed partial class InstagramExportActions(IOptions<BrowserAuthOptions> options, ILogger<InstagramExportActions> logger)
{
    private const string CreateExport = "Create export";
    private const string StartExport = "Start export";
    private const string DateRangeRow = "Date range";
    private const string FormatRow = "Format";
    private const string CustomizeRow = "Customize information";
    private const string AllInformation = "All available information";
    private const string FollowersSection = "Followers and following";
    private const int MaxTriesPerStep = 3;

    private static readonly string[] ForwardButtons = ["Next", "Continue", "Connect", "Confirm"];

    private readonly TimeSpan _userTimeout = TimeSpan.FromSeconds(options.Value.LoginTimeoutSeconds * 2);
    private readonly TimeSpan _stuckAfter = TimeSpan.FromSeconds(options.Value.ExportStuckSeconds);

    public static string GetLabel(BackupDateRange range) => range switch
    {
        BackupDateRange.LastWeek => "Last week",
        BackupDateRange.LastMonth => "Last month",
        BackupDateRange.LastThreeMonths => "Last 3 months",
        BackupDateRange.LastSixMonths => "Last 6 months",
        BackupDateRange.LastYear => "Last year",
        BackupDateRange.LastThreeYears => "Last 3 years",
        _ => "All time"
    };

    /// <summary>
    /// Goes through the export screens. Returns null when Instagram accepted the request, otherwise the reason it did not.
    /// Never presses "Start export" before the date range and format on the summary match the request.
    /// Fills <see cref="BackupRequest.KnownDownloads"/> and <see cref="BackupRequest.MayBeIncomplete"/> on the request.
    /// </summary>
    public async Task<string?> RequestAsync(
        IPage page, BackupRequest request, Func<string?, Task> tellUser, CancellationToken cancellationToken)
    {
        await OpenAsync(page);

        var state = new RequestState(request);
        var lastScreen = string.Empty;
        var lastChange = DateTime.UtcNow;
        var told = false;

        while (DateTime.UtcNow - lastChange < _userTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var screen = await ReadScreenAsync(page);
            if (screen.Signature != lastScreen)
            {
                lastScreen = screen.Signature;
                lastChange = DateTime.UtcNow;
                if (told)
                    await tellUser(null);
                told = false;
            }

            var isStuck = DateTime.UtcNow - lastChange > _stuckAfter;

            if (screen.IsHome && state.Baseline is null)
            {
                // The list of earlier exports loads after the rest of the window.
                await page.WaitForTimeoutAsync(3000);
                screen = await ReadScreenAsync(page);
                if (!screen.IsHome)
                    continue;

                state.Baseline = screen;
                request.KnownDownloads = string.Join('\n', await ReadDownloadsAsync(screen));
                request.MayBeIncomplete = screen.PendingCount > 0;
            }

            // The user may press "Start export" by hand, so this looks at the result, not at who pressed it.
            if (screen.IsHome && state.SawSummary)
            {
                if (screen.PendingCount > state.Baseline!.PendingCount ||
                    (state.Started && request.Destination == BackupDestination.GoogleDrive) ||
                    (state.Started && FindNew(await ReadDownloadsAsync(screen), request.KnownDownloads) >= 0))
                    return null;

                if (state.Started)
                {
                    if (isStuck)
                        return "Instagram closed the export window without creating an export.";

                    await page.WaitForTimeoutAsync(500);
                    continue;
                }
            }

            string? problem = null;
            if (screen.NeedsSignIn)
                problem = "Sign in inside the browser window that just opened. The app never sees your password, and it continues by itself.";
            else if (!await StepAsync(page, screen, state, isStuck) && isStuck)
                problem = $"Finish this step yourself in the browser window: \"{screen.Title}\". {state.Hint} The app continues by itself after it.";

            if (problem is not null && !request.ShowBrowser)
            {
                if (isStuck)
                    return screen.NeedsSignIn
                        ? "Instagram wants your password again for this step. Press Try again, and a window opens for it."
                        : $"This step needs you: \"{screen.Title}\". Press Try again, and a window opens for it.";
            }
            else if (problem is not null && !told)
            {
                told = true;
                await tellUser(problem);
            }

            await page.WaitForTimeoutAsync(700);
        }

        return $"Nothing happened in Instagram's export window for {_userTimeout.TotalMinutes:0} minutes.";
    }

    /// <summary>Opens the export page and downloads the new file if it is there.</summary>
    public async Task<ExportCheckResult> TryDownloadAsync(
        IPage page, BackupRequest request, string folder, Func<string?, Task> tellUser, CancellationToken cancellationToken)
    {
        await OpenAsync(page);

        // A visible window gives the user time to sign in. A hidden one can only wait for the page to load.
        var patience = request.ShowBrowser ? _userTimeout : _stuckAfter * 2;
        var ask = request.ShowBrowser ? tellUser : null;

        if (await WaitForAsync(page, s => s.IsHome, patience, ask, cancellationToken) is null)
            return new(ExportCheckOutcome.NeedsUser, [],
                "Instagram did not show your exports, probably because it wants you to sign in again. Press Check now, and a window opens for it.");

        // The list of exports loads after the rest of the window.
        await page.WaitForTimeoutAsync(3000);
        var home = await ReadScreenAsync(page);

        var index = FindNew(await ReadDownloadsAsync(home), request.KnownDownloads);
        if (index < 0)
            return new(home.PendingCount > 0 ? ExportCheckOutcome.NotReady : ExportCheckOutcome.Missing, []);

        var downloads = new List<IDownload>();
        void OnDownload(object? sender, IDownload download) => downloads.Add(download);
        void OnPage(object? sender, IPage popup) => popup.Download += OnDownload;

        page.Download += OnDownload;
        page.Context.Page += OnPage;
        try
        {
            await tellUser("The file is ready. Downloading it...");
            await (await FindVisibleAsync(home.Scope, "Download"))[index].ClickAsync();

            var files = await WaitForAsync(page, s => s.Has("Download your files") || downloads.Count > 0, patience, ask, cancellationToken);
            if (files is null)
                return new(ExportCheckOutcome.NeedsUser, [], "Instagram did not open the download. Press Check now, and a window opens for it.");

            if (downloads.Count == 0)
            {
                // Instagram splits a large export into several files, each with its own button.
                var count = (await FindVisibleAsync(files.Scope, "Download")).Count;
                for (var i = 0; i < count; i++)
                {
                    var scope = (await ReadScreenAsync(page)).Scope;
                    await (await FindVisibleAsync(scope, "Download"))[i].ClickAsync();

                    if (await WaitForAsync(page, _ => downloads.Count > i, patience, ask, cancellationToken) is null)
                        return new(ExportCheckOutcome.NeedsUser, [],
                            "The download did not start. Press Check now, and a window opens for it. Instagram may ask for your password.");
                }
            }

            var paths = new List<string>();
            foreach (var download in downloads.ToList())
            {
                var path = Path.Combine(folder, $"{paths.Count}-{Path.GetFileName(download.SuggestedFilename)}");
                await download.SaveAsAsync(path).WaitAsync(cancellationToken);
                paths.Add(path);
            }

            return new(ExportCheckOutcome.Downloaded, paths);
        }
        finally
        {
            page.Download -= OnDownload;
            page.Context.Page -= OnPage;
        }
    }

    private Task OpenAsync(IPage page) => page.GotoAsync(options.Value.ExportCenterUrl, new PageGotoOptions
    {
        WaitUntil = WaitUntilState.DOMContentLoaded,
        Timeout = options.Value.NavigationTimeoutSeconds * 1000f
    });

    /// <summary>Does the one thing the open screen needs. Returns false when it cannot, so the user has to.</summary>
    private async Task<bool> StepAsync(IPage page, ExportScreen screen, RequestState state, bool isStuck)
    {
        var request = state.Request;
        var range = GetLabel(request.DateRange);

        if (screen.Has(StartExport))
        {
            state.SawSummary = true;
            if (state.Started)
                return false;

            var shownRange = screen.ValueAfter(DateRangeRow);
            var shownFormat = screen.ValueAfter(FormatRow);

            if (shownRange != range || shownFormat != "HTML")
            {
                // A value that cannot be read is never assumed to be right.
                var row = shownRange != range ? DateRangeRow : FormatRow;
                state.Hint = $"Set Date range to {range} and Format to HTML.";
                return state.CanTry(row) && await ClickAsync(screen, row);
            }

            // Everything also includes the follower lists, so if this choice fails the file is only larger.
            if (request.FollowersOnly && screen.ValueAfter(CustomizeRow) == AllInformation && state.CanTry(CustomizeRow))
                return await ClickAsync(screen, CustomizeRow);

            state.Hint = "Press Start export.";
            return state.CanTry(StartExport) && (state.Started = await ClickAsync(screen, StartExport));
        }

        if (screen.Has("Last week") && screen.Has("All time"))
            return state.CanTry("Save range") && await ClickAsync(screen, range) && await ClickAsync(screen, "Save");

        if (screen.Has("HTML") && screen.Has("JSON"))
            return state.CanTry("Save format") && await ClickAsync(screen, "HTML") && await ClickAsync(screen, "Save");

        if (screen.Has("Export to device") && screen.Has("Export to external service"))
        {
            var target = request.Destination == BackupDestination.Device ? "Export to device" : "Export to external service";
            return state.CanTry(target) && await ClickAsync(screen, target);
        }

        if (state.HasTried(CustomizeRow) && !screen.IsHome && !screen.Has("Google Drive"))
        {
            var isListed = (await FindVisibleAsync(screen.Scope, FollowersSection)).Count > 0;
            if (isListed || isStuck)
            {
                if (isListed && state.CanTry(FollowersSection) && await SelectFollowersOnlyAsync(page, screen))
                    return true;

                // Start over without this choice instead of leaving a half-made selection behind.
                logger.LogWarning("Could not select only the follower lists. Asking for the full export instead");
                state.Exhaust(CustomizeRow);
                await OpenAsync(page);
                return true;
            }

            if (screen.Has("Connections"))
                return state.CanTry("Connections") && await ClickAsync(screen, "Connections");
        }

        if (request.Destination == BackupDestination.GoogleDrive && screen.Has("Google Drive"))
        {
            state.Hint = "Choose Google Drive and allow Instagram to save files there.";
            return state.CanTry("Google Drive") && await ClickAsync(screen, "Google Drive") && (await ClickForwardAsync(screen) || true);
        }

        if (screen.Has("Once") && screen.Lines.Any(l => l is "Daily" or "Monthly" or "Yearly"))
            return state.CanTry("Once") && await ClickAsync(screen, "Once") &&
                   (await ClickForwardAsync(screen) || await ClickAsync(screen, "Save") || true);

        if (screen.IsHome)
            return state.CanTry(CreateExport) && await ClickAsync(screen, CreateExport);

        // Accounts Center can hold several profiles, so pick the one that is logged in here before going on.
        if (UsernameRegex().IsMatch(request.AccountKey) && screen.Has(request.AccountKey) && state.CanTry("profile"))
            await ClickAsync(screen, request.AccountKey);

        return state.CanTry("forward:" + screen.Title) && await ClickForwardAsync(screen);
    }

    /// <summary>Clears every box and ticks only the follower lists. Returns false unless exactly that is selected.</summary>
    private static async Task<bool> SelectFollowersOnlyAsync(IPage page, ExportScreen screen)
    {
        foreach (var text in new[] { "Clear all", "Deselect all" })
        {
            foreach (var button in await FindVisibleAsync(screen.Scope, text))
                await TryClickAsync(button);
        }

        var ticked = screen.Scope.GetByRole(AriaRole.Checkbox, new() { Checked = true });
        for (var left = await ticked.CountAsync(); left > 0; left--)
        {
            if (!await TryClickAsync(ticked.First))
                return false;
        }

        if (!await ClickAsync(screen, FollowersSection))
            return false;

        await page.WaitForTimeoutAsync(300);
        if (await ticked.CountAsync() != 1)
            return false;

        return await ClickAsync(screen, "Save") || await ClickForwardAsync(screen);
    }

    private async Task<ExportScreen?> WaitForAsync(
        IPage page, Func<ExportScreen, bool> isReached, TimeSpan timeout, Func<string?, Task>? ask, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        var told = false;

        while (DateTime.UtcNow - started < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var screen = await ReadScreenAsync(page);
            if (isReached(screen))
                return screen;

            if (!told && ask is not null && (screen.NeedsSignIn || DateTime.UtcNow - started > _stuckAfter))
            {
                told = true;
                await ask($"Finish this step in the browser window: \"{screen.Title}\". The app continues by itself after it.");
            }

            await page.WaitForTimeoutAsync(500);
        }

        return null;
    }

    private static async Task<ExportScreen> ReadScreenAsync(IPage page)
    {
        try
        {
            // Screens open on top of each other, so the last visible dialog is the one in front.
            var dialogs = page.Locator("[role=dialog]:visible");
            var count = await dialogs.CountAsync();
            var scope = count > 0 ? dialogs.Nth(count - 1) : page.Locator("body");
            var text = await scope.InnerTextAsync(new() { Timeout = 3000 });

            var needsSignIn = IsSignInUrl(page.Url)
                || page.Context.Pages.Any(p => p != page && IsSignInUrl(p.Url))
                || await page.Locator("input[type=password]:visible").CountAsync() > 0;

            return new ExportScreen(scope, SplitLines(text), needsSignIn);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is PlaywrightException && !page.IsClosed))
        {
            // The screen changed while it was being read. The next round reads the new one.
            return new ExportScreen(page.Locator("body"), [], false);
        }
    }

    private static bool IsSignInUrl(string url) =>
        url.Contains("/login", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("/challenge", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>Describes each file offered for download, in the same order as the visible "Download" buttons.</summary>
    private static async Task<IReadOnlyList<string>> ReadDownloadsAsync(ExportScreen screen)
    {
        var cards = new List<string>();
        foreach (var button in await FindVisibleAsync(screen.Scope, "Download"))
        {
            var text = await button.EvaluateAsync<string>(
                "e => { while (e && !/Expires/.test(e.innerText)) e = e.parentElement; return e ? e.innerText : ''; }");
            cards.Add(string.Join(" | ", SplitLines(text)));
        }

        return cards;
    }

    /// <summary>Finds an Instagram file that was not offered before. Two identical descriptions count as two files.</summary>
    private static int FindNew(IReadOnlyList<string> downloads, string? known)
    {
        var old = (known ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        var result = -1;

        // The newest file should be on top, so old descriptions are matched from the bottom up.
        for (var i = downloads.Count - 1; i >= 0; i--)
        {
            if (!old.Remove(downloads[i]) && downloads[i].Contains("(Instagram)", StringComparison.Ordinal))
                result = i;
        }

        return result;
    }

    private static async Task<bool> ClickForwardAsync(ExportScreen screen)
    {
        foreach (var text in ForwardButtons)
        {
            if (screen.Has(text) && await ClickAsync(screen, text))
                return true;
        }

        return false;
    }

    private static async Task<bool> ClickAsync(ExportScreen screen, string text)
    {
        var matches = await FindVisibleAsync(screen.Scope, text);
        return matches.Count > 0 && await TryClickAsync(matches[^1]);
    }

    private static async Task<bool> TryClickAsync(ILocator locator)
    {
        try
        {
            await locator.ClickAsync(new() { Timeout = 5000 });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static async Task<List<ILocator>> FindVisibleAsync(ILocator scope, string text)
    {
        var visible = new List<ILocator>();
        foreach (var match in await scope.GetByText(text, new() { Exact = true }).AllAsync())
        {
            if (await match.IsVisibleAsync())
                visible.Add(match);
        }

        return visible;
    }

    private static List<string> SplitLines(string text) =>
        [.. text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];

    [GeneratedRegex(@"^(?!\d+$)[A-Za-z0-9._]{1,30}$")]
    private static partial Regex UsernameRegex();

    private sealed class RequestState(BackupRequest request)
    {
        private readonly Dictionary<string, int> _tries = [];

        public BackupRequest Request { get; } = request;

        /// <summary>The export list as it was before this request.</summary>
        public ExportScreen? Baseline { get; set; }

        public bool SawSummary { get; set; }
        public bool Started { get; set; }
        public string Hint { get; set; } = string.Empty;

        /// <summary>Counts a try. Stops the app from going around in circles when a choice does not stick.</summary>
        public bool CanTry(string step)
        {
            var tries = _tries.GetValueOrDefault(step);
            if (tries >= MaxTriesPerStep)
                return false;

            _tries[step] = tries + 1;
            return true;
        }

        public bool HasTried(string step) => _tries.ContainsKey(step);

        public void Exhaust(string step) => _tries[step] = MaxTriesPerStep;
    }

    /// <summary>The text of the window in front, line by line.</summary>
    private sealed record ExportScreen(ILocator Scope, List<string> Lines, bool NeedsSignIn)
    {
        public string Signature => string.Join('\n', Lines);
        public bool IsHome => Has(CreateExport);
        public int PendingCount => Lines.Count(l => l.StartsWith("Requested on", StringComparison.Ordinal));
        public string Title => Lines.FirstOrDefault(l => !l.Contains('•')) ?? "the page that is open";

        public bool Has(string line) => Lines.Contains(line);

        public string? ValueAfter(string label)
        {
            var index = Lines.IndexOf(label);
            return index >= 0 && index + 1 < Lines.Count ? Lines[index + 1] : null;
        }
    }
}
