using Insgram_Manager.Components.Shared;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for the Instagram Login page.
/// The whole login happens on this page: the browser is hidden, and a step that needs the user is shown here as a picture.
/// After a login the app starts empty, so the user goes on to get a new backup.
/// </summary>
public class LoginPageBase : BaseComponent
{
    [Inject]
    private IPendingActionService PendingActionService { get; set; } = null!;

    [Inject]
    private IInstagramLoginService LoginService { get; set; } = null!;

    [Inject]
    private IAccountLock AccountLock { get; set; } = null!;

    [Inject]
    private ILogger<LoginPageBase> Logger { get; set; } = null!;

    private CancellationTokenSource? _login;

    // Kept only while a login runs, so it can go on in a window without typing the password again.
    private string _password = string.Empty;

    protected LoginAssistant? Assistant { get; private set; }
    protected LoginProvider Provider { get; set; } = LoginProvider.Instagram;
    protected bool IsLocked { get; private set; }

    protected string Username { get; set; } = string.Empty;
    protected string Password { get; set; } = string.Empty;
    protected bool RememberSession { get; set; } = true;
    protected bool IsLoggingIn { get; set; }
    protected bool IsInWindow { get; private set; }
    protected bool IsValidating { get; set; }
    protected bool IsLoggingOut { get; set; }
    protected string? ErrorMessage { get; set; }
    protected string? SuccessMessage { get; set; }

    protected IReadOnlyList<InstagramAuthSessionDto> Sessions { get; set; } = [];
    protected InstagramAuthSessionDto? ActiveSession { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (Platform.UsesInstagramApp)
        {
            NavigationManager.NavigateTo("instagram-app");
            return;
        }

        await LoadSessionsAsync();
    }

    /// <summary>
    /// Facebook asks a hidden browser to prove that it is not a robot, and sends no notification before that.
    /// In a normal window it goes straight to the notification.
    /// </summary>
    protected Task HandleLoginAsync() => LoginAsync(showWindow: Provider == LoginProvider.Facebook);

    /// <summary>Starts the same login again in a normal browser window, for a step that does not work inside the app.</summary>
    protected async Task OpenWindowAsync()
    {
        if (IsInWindow || !IsLoggingIn)
            return;

        IsInWindow = true;
        var password = _password;
        CancelLogin();

        // The hidden browser has to close before the same profile can open in a window.
        while (IsLoggingIn)
            await Task.Delay(100);

        Password = password;
        await LoginAsync(showWindow: true);
    }

    private async Task LoginAsync(bool showWindow)
    {
        if (IsLoggingIn)
            return;

        ErrorMessage = null;
        SuccessMessage = null;

        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = "Type your username and password first.";
            return;
        }

        IsLoggingIn = true;
        IsInWindow = showWindow;
        _password = Password;
        Assistant = new LoginAssistant();
        Assistant.Changed += Refresh;
        _login = new CancellationTokenSource();

        try
        {
            var request = new LoginRequest(Provider, Username.Trim(), Password, RememberSession, showWindow);
            var result = await LoginService.LoginAsync(request, Assistant, _login.Token);

            if (result.Success)
            {
                if (result.Warning is not null)
                    MessageService.Warning(result.Warning);
                else
                    MessageService.Success("You are logged in. Now get your newest data.");

                // The app is empty after a login, so the next step is always a backup.
                PendingActionService.Clear();
                NavigationManager.NavigateTo("/import?backup=open");
                return;
            }

            ErrorMessage = result.Error ?? "The login did not work. Try again.";
        }
        catch (OperationCanceledException)
        {
            // The user pressed Cancel or left the page.
        }
        catch (BrowserBusyException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error during login");
            ErrorMessage = "The login stopped because of a problem in the app. Try again.";
        }
        finally
        {
            Password = _password = string.Empty;
            IsLoggingIn = false;
            Assistant.Changed -= Refresh;
            Assistant = null;
            _login.Dispose();
            _login = null;
        }
    }

    protected void CancelLogin() => _login?.Cancel();

    private void Refresh() => InvokeAsync(async () =>
    {
        StateHasChanged();

        // A picture puzzle only works well in a real window.
        if (Assistant?.Screen is { HasPuzzle: true })
            await OpenWindowAsync();
    });

    protected override void Dispose(bool disposing)
    {
        // A login without its page could never get an answer, so it would only keep the browser busy.
        _login?.Cancel();
        base.Dispose(disposing);
    }

    protected async Task HandleValidateSessionAsync(string accountKey)
    {
        IsValidating = true;
        ErrorMessage = null;
        SuccessMessage = null;

        try
        {
            var isValid = await LoginService.ValidateSessionAsync(accountKey);
            SuccessMessage = isValid
                ? "Session is valid — Instagram is still logged in."
                : "Session is no longer valid. Please log in again.";

            await LoadSessionsAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to validate session for {AccountKey}", accountKey);
            ErrorMessage = $"Failed to validate session: {ex.Message}";
        }
        finally
        {
            IsValidating = false;
        }
    }

    protected async Task HandleLogoutAsync(string accountKey)
    {
        IsLoggingOut = true;
        ErrorMessage = null;
        SuccessMessage = null;

        try
        {
            await LoginService.LogoutAsync(accountKey);
            SuccessMessage = await AccountLock.IsLockedAsync() ? null : "That account is logged out.";
            await LoadSessionsAsync();
        }
        catch (BrowserBusyException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to logout for {AccountKey}", accountKey);
            ErrorMessage = $"Failed to logout: {ex.Message}";
        }
        finally
        {
            IsLoggingOut = false;
        }
    }

    protected string GetSessionStatusColor(bool isLoggedIn) => isLoggedIn ? "green" : "red";

    protected string GetSessionStatusText(bool isLoggedIn) => isLoggedIn ? "Connected" : "Disconnected";

    protected string FormatDate(DateTime? date) => date?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";

    private async Task LoadSessionsAsync()
    {
        Sessions = await LoginService.GetSessionsAsync();
        ActiveSession = Sessions.FirstOrDefault(s => s.IsLoggedIn);
        IsLocked = await AccountLock.IsLockedAsync();
    }
}
