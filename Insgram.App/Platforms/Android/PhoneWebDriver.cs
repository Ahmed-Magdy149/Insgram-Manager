using Android.Views;
using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace InsgramApp;

/// <summary>
/// Runs jobs on the phone in a browser behind the app's own screen, with the same steps as the computer:
/// open the profile, read the button, press it, confirm, and check that Instagram shows the new state.
/// The user only sees the app and its progress. Instagram itself does not open.
/// </summary>
public sealed class PhoneWebDriver(PhoneLoginService login, ILogger<PhoneWebDriver> logger) : IInstagramDriver
{
    public async Task<DriverStart> OpenAsync(string accountKey, AutomationType type, CancellationToken cancellationToken)
    {
        if (type == AutomationType.RemoveFollower)
            return Wait("The phone can unfollow, cancel requests and read bios. Remove followers on the computer.", JobStatus.Failed);

        // The browser lives behind the app's screen, so the app must be open. The screen can still be on its way when a job starts by itself.
        for (var i = 0; i < 10 && !MainActivity.IsOnScreen; i++)
            await Task.Delay(300, cancellationToken);
        if (!MainActivity.IsOnScreen)
            return Wait("Open the app and press Resume. The job runs while the app is open.");

        // Only when the user looks at the app: the login page opens, and the job goes on right after it.
        if (!InstagramWeb.IsLoggedIn)
        {
            if (!await InstagramLoginPage.ShowAsync())
                return Wait("Log in on \"Instagram login\" in the menu, then resume.");
            await login.RefreshAsync(cancellationToken);
        }

        return await InstagramWeb.OpenAsync() is { } web
            ? new DriverStart(new WebRun(web, logger))
            : Wait("Open the app and press Resume. The job runs while the app is open.");
    }

    private static DriverStart Wait(string message, JobStatus status = JobStatus.Paused) => new(null, new JobRunResult(status, message));

    private sealed class WebRun : IInstagramRun
    {
        private static readonly TimeSpan LoadTime = TimeSpan.FromSeconds(25);
        private static readonly TimeSpan HeaderTime = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan ChangeTime = TimeSpan.FromSeconds(12);

        // The scripts follow the computer's steps in InstagramProfileActions, word for word.
        private const string ReadState = """
            (() => {
              const text = e => (e.innerText || e.textContent || '').trim();
              const url = location.href;
              if (/\/accounts\/login/i.test(url)) return 'login';
              if (/\/challenge|\/checkpoint|\/accounts\/suspended/i.test(url)) return 'verify';
              if ([...document.querySelectorAll('[role=dialog]')].some(d => /try again later|action blocked|we restrict certain activity|we limit how often/i.test(text(d)))) return 'blocked';
              if (/this page isn.t available|profile isn.t available/i.test(document.body ? document.body.innerText : '')) return 'gone';
              const follow = /^\s*(Following|Requested|Follow Back|Follow(?!ers|ed|ing))/i;
              const buttons = root => root ? [...root.querySelectorAll('button,[role=button]')].filter(b => follow.test(text(b))) : [];
              let place = 'header', found = buttons(document.querySelector('header'));
              if (!found.length) { place = 'page'; found = buttons(document.body); }
              if (!found.length) return 'loading';
              const t = text(found[0]);
              return place + ':' + (/^Following/i.test(t) ? 'following' : /^Requested/i.test(t) ? 'requested' : 'none');
            })()
            """;

        private const string PressButton = """
            (() => {
              const text = e => (e.innerText || e.textContent || '').trim();
              const follow = /^\s*(Following|Requested)/i;
              const pick = root => root ? [...root.querySelectorAll('button,[role=button]')].filter(b => follow.test(text(b))) : [];
              const found = pick(document.querySelector('header')).concat(pick(document.body));
              if (!found.length) return 'none';
              found[0].click();
              return 'pressed';
            })()
            """;

        private const string Confirm = """
            (() => {
              const found = [...document.querySelectorAll('button,[role=button]')]
                .filter(b => /^\s*Unfollow\s*$/i.test(b.innerText || b.textContent || '') && b.getClientRects().length > 0);
              if (!found.length) return 'none';
              found[found.length - 1].click();
              return 'pressed';
            })()
            """;

        private const string ReadDescription = """
            (() => { const m = document.querySelector('meta[name="description"]') || document.querySelector('meta[property="og:description"]'); return m ? m.content : null; })()
            """;

        private readonly InstagramWeb _web;
        private readonly ILogger _logger;

        public WebRun(InstagramWeb web, ILogger logger)
        {
            _web = web;
            _logger = logger;
            KeepScreenOn(true);
        }

        public async Task<ProfileActionResult> ApplyAsync(string username, AutomationType type, CancellationToken cancellationToken)
        {
            try
            {
                return await EndFollowAsync(username, type, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "The browser failed for {Username}", username);
                return new ProfileActionResult(JobItemStatus.Failed, "The page did not answer.");
            }
        }

        private async Task<ProfileActionResult> EndFollowAsync(string username, AutomationType type, CancellationToken cancellationToken)
        {
            var (state, early) = await OpenProfileAsync(username, cancellationToken);
            if (early is not null)
                return early;

            var expected = type == AutomationType.Unfollow ? "following" : "requested";
            if (state == "none")
                return new ProfileActionResult(JobItemStatus.Skipped, "You were not following or requesting this person.");
            if (state != expected)
            {
                return new ProfileActionResult(JobItemStatus.Skipped, state == "following"
                    ? "The request was already accepted, so you follow this person now."
                    : "This is still a pending request, not a follow.");
            }

            if (await _web.RunAsync(PressButton) != "pressed")
                return new ProfileActionResult(JobItemStatus.Failed, "Could not press the follow button.");

            // Instagram asks once more with "Unfollow", in a list or a small window.
            var confirmed = false;
            var deadline = DateTime.UtcNow + ChangeTime;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(250, cancellationToken);

                var now = await _web.RunAsync(ReadState) ?? "loading";
                if (Stop(now) is { } stop)
                    return stop;
                if (now.EndsWith(":none", StringComparison.Ordinal))
                    return new ProfileActionResult(JobItemStatus.Done);
                if (!confirmed && await _web.RunAsync(Confirm) == "pressed")
                    confirmed = true;
            }

            _logger.LogWarning("The follow state did not change for {Username}", username);
            return new ProfileActionResult(JobItemStatus.Failed, "Instagram did not confirm the change.");
        }

        public async Task<(ProfileActionResult Result, ProfileDetails? Details)> ReadProfileAsync(string username, CancellationToken cancellationToken)
        {
            string? description;
            try
            {
                var (_, early) = await OpenProfileAsync(username, cancellationToken);
                if (early is not null)
                    return (early, null);

                description = await _web.RunAsync(ReadDescription);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "The browser failed for {Username}", username);
                return (new ProfileActionResult(JobItemStatus.Failed, "The page did not answer."), null);
            }

            var details = ProfileDescriptionParser.Parse(description);
            return details is null
                ? (new ProfileActionResult(JobItemStatus.Failed, "Instagram did not provide profile details."), null)
                : (new ProfileActionResult(JobItemStatus.Done, details.Biography is null ? "No bio" : null), details);
        }

        /// <summary>
        /// Opens the profile and waits for its own button. "Suggested for you" also has Follow buttons,
        /// so a button outside the header counts only when the header has none after a while.
        /// </summary>
        private async Task<(string State, ProfileActionResult? Early)> OpenProfileAsync(string username, CancellationToken cancellationToken)
        {
            await _web.GoAsync($"{InstagramWeb.Site}/{Uri.EscapeDataString(username)}/");

            var started = DateTime.UtcNow;
            while (DateTime.UtcNow - started < LoadTime)
            {
                await Task.Delay(400, cancellationToken);

                if (_web.Status == 429)
                    return ("", new ProfileActionResult(JobItemStatus.Failed, "Instagram is limiting requests (429). Wait a few hours before resuming.", MustStop: true));

                var state = await _web.RunAsync(ReadState) ?? "loading";
                if (Stop(state) is { } stop)
                    return ("", stop);
                if (state == "gone")
                    return ("", new ProfileActionResult(JobItemStatus.NotFound, "The account was deleted, renamed or is unavailable."));
                if (state.StartsWith("header:", StringComparison.Ordinal) ||
                    (state.StartsWith("page:", StringComparison.Ordinal) && DateTime.UtcNow - started > HeaderTime))
                    return (state[(state.IndexOf(':') + 1)..], null);
            }

            _logger.LogWarning("The profile of {Username} did not load: {Url} {Status}", username, _web.Url, _web.Status);
            return ("", new ProfileActionResult(JobItemStatus.Failed, "The profile page did not load as expected."));
        }

        private static ProfileActionResult? Stop(string state) => state switch
        {
            "login" => new(JobItemStatus.Failed, "The Instagram login ended. Log in again on \"Instagram login\" in the menu, then resume.", MustStop: true),
            "verify" => new(JobItemStatus.Failed, "Instagram asks you to verify your account. Open Instagram, complete it there, then resume.", MustStop: true),
            "blocked" => new(JobItemStatus.Failed, "Instagram showed \"Try again later\" for this action. Wait at least a day before resuming.", MustStop: true),
            _ => null
        };

        /// <summary>The phone would turn the screen off during a long job, and then Android stops the app.</summary>
        private static void KeepScreenOn(bool on) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Platform.CurrentActivity?.Window is not { } window)
                return;

            if (on)
                window.AddFlags(WindowManagerFlags.KeepScreenOn);
            else
                window.ClearFlags(WindowManagerFlags.KeepScreenOn);
        });

        public async ValueTask DisposeAsync()
        {
            KeepScreenOn(false);
            await _web.DisposeAsync();
        }
    }
}
