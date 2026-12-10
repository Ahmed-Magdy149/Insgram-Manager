using System.Text.RegularExpressions;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// Logs in to Instagram, directly or with Facebook, in a hidden page. It opens the right form and fills it.
/// Every other step (a notification to approve, a security code, letters to copy) goes to the user through <see cref="LoginAssistant"/>.
/// The password is only typed on the site the user chose, and it is never stored or logged.
/// </summary>
public sealed partial class InstagramLoginActions(
    IInstagramBrowserService browser, IOptions<BrowserAuthOptions> options, ILogger<InstagramLoginActions> logger)
{
    private const int PageWidth = 600;
    private const int PageHeight = 900;

    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(8);

    private readonly BrowserAuthOptions _options = options.Value;

    private sealed class Progress
    {
        private readonly HashSet<string> _done = [];

        public string Page { get; set; } = string.Empty;
        public string Shown { get; set; } = string.Empty;
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
        public DateTime ActiveAt { get; set; } = DateTime.UtcNow;
        public DateTime AnsweredAt { get; set; }
        public bool IsSubmitted { get; set; }

        public bool IsFirstTime(string step) => _done.Add(step);
    }

    public async Task<InstagramLoginResult> RunAsync(
        IPage page, LoginRequest request, LoginAssistant assistant, CancellationToken cancellationToken)
    {
        assistant.Report("Opening Instagram...");
        if (!request.ShowWindow)
            await page.SetViewportSizeAsync(PageWidth, PageHeight);

        await page.GotoAsync(_options.LoginPageUrl, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = _options.NavigationTimeoutSeconds * 1000f
        });

        var progress = new Progress();
        var timeout = TimeSpan.FromSeconds(_options.LoginTimeoutSeconds);

        while (DateTime.UtcNow - progress.ActiveAt < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (page.IsClosed)
                return Failed(request, InstagramLoginStatus.Error, "The browser closed before the login finished. Try again.");

            if (await browser.IsLoggedInAsync(page, cancellationToken))
                return await SucceedAsync(page, request, assistant, cancellationToken);

            try
            {
                if (await StepAsync(page, request, assistant, progress) is { } failure)
                    return failure;
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                // The page was changing while it was read. The next round sees the new one.
                logger.LogDebug(ex, "The login page changed during a step");
            }

            await Task.Delay(400, cancellationToken);
        }

        return Failed(request, InstagramLoginStatus.Timeout, "The login waited too long for an answer, so it stopped. Try again.");
    }

    private async Task<InstagramLoginResult?> StepAsync(IPage page, LoginRequest request, LoginAssistant assistant, Progress progress)
    {
        while (assistant.TryGetInput(out var input))
        {
            progress.ActiveAt = progress.AnsweredAt = DateTime.UtcNow;
            progress.Shown = string.Empty;
            await LoginScreenReader.ApplyAsync(page, input);
        }

        var text = await page.Locator("body").InnerTextAsync(new() { Timeout = 5000 });

        // Digits are left out, because a countdown would make the page look new every second.
        var current = page.Url + Digits().Replace(text, string.Empty);
        if (current != progress.Page)
        {
            progress.Page = current;
            progress.ChangedAt = progress.ActiveAt = DateTime.UtcNow;
        }

        var unchanged = DateTime.UtcNow - progress.ChangedAt;
        if (unchanged < Settled)
            return null;

        if (WaitText().Match(text) is { Success: true } wait)
            return Failed(request, InstagramLoginStatus.Error, $"{request.Provider} says: \"{LineWith(text, wait)}\" Try again in a few hours.");

        var (isHandled, failure) = await FillKnownFormAsync(page, text, request, assistant, progress);
        if (isHandled || failure is not null)
            return failure;

        var isWaitingForUser = SecurityUrl().IsMatch(page.Url) || assistant.Screen is not null || unchanged > StuckAfter;

        // After an answer the page needs a moment. Showing the old step again would look as if nothing happened.
        var isReacting = progress.AnsweredAt > progress.ChangedAt && DateTime.UtcNow - progress.AnsweredAt < TimeSpan.FromSeconds(4);
        if (isWaitingForUser && !isReacting)
            await ShowAsync(page, assistant, progress);

        return null;
    }

    private async Task ShowAsync(IPage page, LoginAssistant assistant, Progress progress)
    {
        var screen = await LoginScreenReader.ReadAsync(page, assistant.WantsPicture);

        var shown = System.Text.Json.JsonSerializer.Serialize(screen);
        if (shown == progress.Shown)
            return;

        // Only the kind of step is logged. Its texts can hold the user's name and phone number.
        if (progress.IsFirstTime("step " + screen.Title))
        {
            logger.LogInformation("Login step for the user at {Path}: {Fields} boxes, {Choices} choices, {Buttons} buttons, letters {Captcha}, puzzle {Puzzle}",
                new Uri(page.Url).GetLeftPart(UriPartial.Path), screen.Fields.Count, screen.Choices.Count, screen.Buttons.Count,
                screen.Captcha is not null, screen.HasPuzzle);
        }

        progress.Shown = shown;
        assistant.Show(screen);
    }

    /// <summary>Does the steps the app knows: open the form, fill it, and allow Facebook to log in to Instagram.</summary>
    private static async Task<(bool IsHandled, InstagramLoginResult? Failure)> FillKnownFormAsync(
        IPage page, string text, LoginRequest request, LoginAssistant assistant, Progress progress)
    {
        var isFacebook = IsFacebook(page.Url);

        var cookies = page.GetByRole(AriaRole.Button, new() { NameRegex = CookieButton() });
        if (await cookies.CountAsync() > 0 && progress.IsFirstTime($"cookies {isFacebook}"))
        {
            await cookies.First.ClickAsync(new() { Timeout = 5000 });
            return (true, null);
        }

        var password = page.Locator("input[type='password']:visible").First;
        if (await password.CountAsync() == 0)
        {
            // Facebook asks whether Instagram may use this account. The user already chose that in the app.
            var allow = page.GetByRole(AriaRole.Button, new() { NameRegex = FacebookContinue() });
            if (!isFacebook || request.Provider != LoginProvider.Facebook || SecurityUrl().IsMatch(page.Url) ||
                await allow.CountAsync() == 0 || !progress.IsFirstTime("allow"))
                return (false, null);

            await allow.First.ClickAsync(new() { Timeout = 5000 });
            assistant.Report("Facebook accepted. Going back to Instagram...");
            return (true, null);
        }

        if (request.Provider == LoginProvider.Facebook && !isFacebook)
        {
            var facebook = page.GetByText(FacebookButton());
            if (await facebook.CountAsync() == 0 || !progress.IsFirstTime("facebook"))
                return (false, null);

            assistant.Report("Opening Facebook...");
            await facebook.First.ClickAsync(new() { Timeout = 5000 });
            return (true, null);
        }

        // An Instagram password must never end up on Facebook's page.
        if (request.Provider == LoginProvider.Instagram && isFacebook)
            return (false, null);

        if (!progress.IsSubmitted)
        {
            assistant.Report($"Logging in with {request.Provider}...");
            await FillAsync(page, password, request);
            progress.IsSubmitted = true;
            progress.ChangedAt = DateTime.UtcNow;
            return (true, null);
        }

        return WrongPasswordText().Match(text) is { Success: true } wrong
            ? (true, Failed(request, InstagramLoginStatus.InvalidCredentials, $"{request.Provider} says: \"{LineWith(text, wrong)}\""))
            : (false, null);
    }

    private static async Task FillAsync(IPage page, ILocator password, LoginRequest request)
    {
        var username = page.Locator("input[name='email']:visible, input[name='username']:visible, input[autocomplete^='username']:visible").First;
        if (await username.CountAsync() > 0)
            await username.FillAsync(request.Username, new() { Timeout = 5000 });

        await password.FillAsync(request.Password, new() { Timeout = 5000 });

        var submit = page.GetByRole(AriaRole.Button, new() { NameRegex = LoginButton() });
        if (await submit.CountAsync() > 0)
            await submit.First.ClickAsync(new() { Timeout = 5000 });
        else
            await password.PressAsync("Enter");
    }

    private async Task<InstagramLoginResult> SucceedAsync(
        IPage page, LoginRequest request, LoginAssistant assistant, CancellationToken cancellationToken)
    {
        assistant.Report("Logged in. Saving...");
        var profile = await browser.GetProfileInfoAsync(page, cancellationToken);

        return new InstagramLoginResult
        {
            Success = true,
            Status = InstagramLoginStatus.Success,
            Username = string.IsNullOrEmpty(profile.Username) ? request.Username : profile.Username,
            DisplayName = profile.DisplayName,
            ProfilePictureUrl = profile.ProfilePictureUrl
        };
    }

    private static InstagramLoginResult Failed(LoginRequest request, InstagramLoginStatus status, string error) =>
        new() { Username = request.Username, Status = status, Error = error };

    private static string LineWith(string text, Match match)
    {
        var start = text.LastIndexOf('\n', match.Index) + 1;
        var end = text.IndexOf('\n', match.Index);
        return (end < 0 ? text[start..] : text[start..end]).Trim();
    }

    private static bool IsFacebook(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Host == "facebook.com" || uri.Host.EndsWith(".facebook.com", StringComparison.OrdinalIgnoreCase));

    // Facebook switches to the language of the account after the password, so the words below are needed in Arabic too.

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"two_factor|two_step|challenge|checkpoint|codeentry|auth_platform", RegexOptions.IgnoreCase)]
    private static partial Regex SecurityUrl();

    [GeneratedRegex(@"wait a few minutes before you try again|try again later|يرجى الانتظار (بضع|عدة) دقائق", RegexOptions.IgnoreCase)]
    private static partial Regex WaitText();

    [GeneratedRegex(@"\bincorrect\b|wrong (credentials|password)|invalid (username|password|login)|(isn.t|not) connected to an account|doesn.t belong to an account|couldn.t find your account|غير صحيح|غير مرتبط بأي حساب", RegexOptions.IgnoreCase)]
    private static partial Regex WrongPasswordText();

    [GeneratedRegex(@"^\s*(Log ?in|تسجيل الدخول)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex LoginButton();

    [GeneratedRegex(@"^\s*((Log in|Continue) with Facebook|تسجيل الدخول (بحساب|باستخدام|عبر) فيسبوك)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FacebookButton();

    [GeneratedRegex(@"^\s*(Continue( as .+)?|(ال)?متابعة( (باسم|بصفة) .+)?|الاستمرار باسم .+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FacebookContinue();

    [GeneratedRegex(@"^\s*(Decline optional cookies|Only allow essential cookies|رفض ملفات تعريف الارتباط الاختيارية)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex CookieButton();
}
