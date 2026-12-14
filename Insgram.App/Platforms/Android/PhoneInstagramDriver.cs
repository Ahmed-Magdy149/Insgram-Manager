using Android.Content;
using Android.OS;
using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Microsoft.Extensions.Logging;

namespace InsgramApp;

/// <summary>Runs jobs in the Instagram app of this phone, in the account that is already logged in there.</summary>
public sealed class PhoneInstagramDriver(IInstagramApp instagram, ILogger<PhoneInstagramDriver> logger) : IInstagramDriver
{
    public async Task<DriverStart> OpenAsync(string accountKey, AutomationType type, CancellationToken cancellationToken)
    {
        if (type is not (AutomationType.Unfollow or AutomationType.CancelPendingRequests))
            return new DriverStart(null, new JobRunResult(JobStatus.Failed, "The phone can unfollow and cancel requests. Do this one on the computer."));

        if (!instagram.IsInstalled)
            return Wait("Install Instagram on this phone and log in there first, then resume.");

        if (InstagramHelper.Current is null)
            return Wait("Open \"Instagram on this phone\" in the menu and allow it once, then resume.");

        // The screen can still be on its way to the app when a job starts by itself.
        for (var i = 0; i < 10 && !MainActivity.IsOnScreen; i++)
            await Task.Delay(300, cancellationToken);

        return MainActivity.IsOnScreen
            ? new DriverStart(new PhoneRun(logger))
            : Wait("Open the app and press resume, so Instagram does not open while you do something else.");
    }

    private static DriverStart Wait(string message) => new(null, new JobRunResult(JobStatus.Paused, message));

    private sealed class PhoneRun : IInstagramRun
    {
        private static readonly TimeSpan LoadTime = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan ChangeTime = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan AwayTime = TimeSpan.FromSeconds(5);

        private readonly ILogger _logger;
        private readonly PowerManager.WakeLock _screen;

        public PhoneRun(ILogger logger)
        {
            _logger = logger;

            // The phone would turn the screen off in the middle of a job.
            var power = (PowerManager)Android.App.Application.Context.GetSystemService(Context.PowerService)!;
#pragma warning disable CS0618, CA1422 // The replacement only works for a window of this app, and here Instagram is on the screen.
            _screen = power.NewWakeLock(WakeLockFlags.ScreenBright, "InsgramManager:Job")!;
#pragma warning restore CS0618, CA1422
            _screen.Acquire();
        }

        public async Task<ProfileActionResult> ApplyAsync(string username, AutomationType type, CancellationToken cancellationToken)
        {
            if (InstagramHelper.Current is not { } helper)
                return Stop("The permission for Instagram was turned off. Turn it on again, then resume.");

            helper.OpenProfile(username);

            var (profile, problem) = await WaitAsync(helper, LoadTime, items => InstagramScreen.IsProfileReady(items, username), cancellationToken);
            if (problem is not null)
                return problem;
            if (profile is null)
                return new ProfileActionResult(JobItemStatus.Failed, "The profile did not open in time.");
            if (InstagramScreen.FindFollowButton(profile) is not { } button)
                return new ProfileActionResult(JobItemStatus.NotFound, "The account was deleted, renamed or is unavailable.");

            var state = InstagramScreen.GetState(button);
            var expected = type == AutomationType.Unfollow ? FollowState.Following : FollowState.Requested;

            if (state == FollowState.Unknown)
            {
                LogButtons(helper);
                return new ProfileActionResult(JobItemStatus.Failed, $"The button says \"{button.Label}\", which the app does not know.");
            }

            if (state == FollowState.NotFollowing)
                return new ProfileActionResult(JobItemStatus.Skipped, "You were not following or requesting this person.");
            if (state != expected)
            {
                return new ProfileActionResult(JobItemStatus.Skipped, state == FollowState.Following
                    ? "The request was already accepted, so you follow this person now."
                    : "This is still a pending request, not a follow.");
            }

            if (!button.Press())
                return new ProfileActionResult(JobItemStatus.Failed, "The button could not be pressed.");

            // Instagram asks once more, in a list or a small window, and sometimes not at all.
            var confirmations = 0;
            var (changed, stopped) = await WaitAsync(helper, ChangeTime, items =>
            {
                if (confirmations < 2 && InstagramScreen.FindConfirm(items) is { } confirm)
                {
                    if (confirm.Press())
                        confirmations++;
                    return false;
                }

                return InstagramScreen.IsProfileReady(items, username) &&
                       InstagramScreen.FindFollowButton(items) is { } now && InstagramScreen.GetState(now) == FollowState.NotFollowing;
            }, cancellationToken);

            if (stopped is not null)
                return stopped;
            if (changed is not null)
                return new ProfileActionResult(JobItemStatus.Done);

            _logger.LogWarning("The follow state did not change for {Username}", username);
            LogButtons(helper);
            return new ProfileActionResult(JobItemStatus.Failed, "Instagram did not confirm the change.");
        }

        public Task<(ProfileActionResult Result, ProfileDetails? Details)> ReadProfileAsync(string username, CancellationToken cancellationToken) =>
            Task.FromResult<(ProfileActionResult, ProfileDetails?)>((new ProfileActionResult(JobItemStatus.Skipped, "Only on the computer."), null));

        /// <summary>Looks at the screen until it is as expected. Both results are null when the time is over.</summary>
        private static async Task<(IReadOnlyList<ScreenItem>? Items, ProfileActionResult? Problem)> WaitAsync(
            InstagramHelper helper, TimeSpan time, Func<IReadOnlyList<ScreenItem>, bool> isReady, CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + time;
            var lastSeen = DateTime.UtcNow;

            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(300, cancellationToken);

                if (!helper.IsScreenOn)
                    return (null, Stop("The phone was locked, so the job paused. Open the app and resume."));

                if (helper.Read() is not { } items)
                {
                    if (DateTime.UtcNow - lastSeen > AwayTime)
                        return (null, Stop("You left Instagram, so the job paused. Open the app and resume."));
                    continue;
                }

                lastSeen = DateTime.UtcNow;
                if (InstagramScreen.FindStop(items) is { } reason)
                    return (null, Stop(reason));
                if (isReady(items))
                    return (items, null);
            }

            return (null, null);
        }

        /// <summary>Instagram changes its buttons sometimes. With a cable, "adb logcat -s InsgramManager" shows what they are now.</summary>
        private static void LogButtons(InstagramHelper helper)
        {
            foreach (var item in helper.Read() ?? [])
            {
                if (item.Label.Length is > 0 and < 60 && (item.IsButton || item.Id.Contains("follow") || item.Id.Contains("sheet") || item.Id.Contains("dialog")))
                    Android.Util.Log.Warn("InsgramManager", $"{item.Id}: {item.Label}");
            }
        }

        private static ProfileActionResult Stop(string reason) => new(JobItemStatus.Failed, reason, MustStop: true);

        public ValueTask DisposeAsync()
        {
            _screen.Release();

            // Bring the report back, but not over another app that the user opened.
            if (InstagramHelper.Current is { } helper && helper.Read() is not null)
                helper.OpenThisApp();

            return ValueTask.CompletedTask;
        }
    }
}
