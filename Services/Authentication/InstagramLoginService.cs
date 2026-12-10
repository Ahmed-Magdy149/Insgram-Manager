using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Services.Authentication;

/// <summary>
/// Orchestrates the Instagram login flow using Playwright browser automation.
/// The browser is hidden. Security codes and other steps that need a person are shown on the app's own login page.
/// Persists session metadata to the database and manages browser profiles.
/// Never saves passwords. Never bypasses Instagram security.
/// </summary>
public sealed class InstagramLoginService : IInstagramLoginService
{
    /// <summary>Cookies that name this browser, not the person: datr and sb on Facebook, ig_did and mid on Instagram.</summary>
    private static readonly string[] DeviceCookies = ["datr", "sb", "ig_did", "mid"];

    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;
    private readonly IBrowserProfileService _profileService;
    private readonly IInstagramBrowserService _browserService;
    private readonly InstagramLoginActions _loginActions;
    private readonly IAutomationService _automationService;
    private readonly IAccountLock _accountLock;
    private readonly IFreshStartService _freshStart;
    private readonly BrowserAuthOptions _options;
    private readonly ILogger<InstagramLoginService> _logger;

    public InstagramLoginService(
        IDbContextFactory<ApplicationDbContext> contextFactory,
        IBrowserProfileService profileService,
        IInstagramBrowserService browserService,
        InstagramLoginActions loginActions,
        IAutomationService automationService,
        IAccountLock accountLock,
        IFreshStartService freshStart,
        IOptions<BrowserAuthOptions> options,
        ILogger<InstagramLoginService> logger)
    {
        _contextFactory = contextFactory;
        _profileService = profileService;
        _browserService = browserService;
        _loginActions = loginActions;
        _automationService = automationService;
        _accountLock = accountLock;
        _freshStart = freshStart;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<InstagramLoginResult> LoginAsync(LoginRequest request, LoginAssistant assistant, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Username);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Password);

        var accountKey = request.Username.Trim().ToLowerInvariant();
        var profileDirectory = _profileService.GetOrCreateProfileDirectory(accountKey);

        _logger.LogInformation("Starting login for {Username} with {Provider}", accountKey, request.Provider);

        InstagramLoginResult result;
        IPage? page = null;
        try
        {
            page = await _browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken, request.ShowWindow);
            result = await _loginActions.RunAsync(page, request, assistant, cancellationToken);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            _logger.LogError(ex, "The login for {Username} stopped", accountKey);
            return new InstagramLoginResult
            {
                Username = accountKey,
                Status = InstagramLoginStatus.Error,
                Error = "Instagram did not open. Check the internet connection and try again."
            };
        }
        finally
        {
            await _browserService.CloseAsync(page);
        }

        if (!result.Success)
        {
            _logger.LogWarning("Login failed for {Username}: {Status}. {Error}", accountKey, result.Status, result.Error);
            return result;
        }

        // A file that was added before the very first login belongs to this login, so it stays.
        var isFirstLogin = (await GetSessionsAsync(CancellationToken.None)).Count == 0;

        accountKey = await UseKnownAccountKeyAsync(accountKey, result.Username);
        await PersistSessionAsync(accountKey, result, request.RememberSession);

        if (!isFirstLogin)
        {
            assistant.Report("Logged in. Emptying the app for a new backup...");
            result = result with { Warning = await StartFreshAsync() };
        }

        await _accountLock.SetAsync(false);

        _logger.LogInformation("Login successful for {Username}", accountKey);
        return result;
    }

    /// <summary>Returns what to tell the user when the old data is still there. The login itself already worked.</summary>
    private async Task<string?> StartFreshAsync()
    {
        try
        {
            // Never stopped halfway, also when the user leaves the page.
            await _freshStart.StartFreshAsync(CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The old data could not be cleared after a login");
            return "You are logged in, but the old data could not be fully cleared. Close the app, open it and log in again.";
        }
    }

    /// <summary>
    /// The same account can be opened by username, phone number or Facebook. Jobs belong to the key it was first saved with,
    /// so the new login is stored under that key.
    /// </summary>
    private async Task<string> UseKnownAccountKeyAsync(string accountKey, string instagramId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var known = await context.InstagramAuthSessions
            .Where(s => s.Username == instagramId)
            .OrderByDescending(s => s.LastLoginAt)
            .Select(s => s.AccountKey)
            .ToListAsync();

        if (known.Count == 0 || known.Contains(accountKey))
            return accountKey;

        return await _profileService.MoveProfileAsync(accountKey, known[0]) ? known[0] : accountKey;
    }

    public async Task<bool> ValidateSessionAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountKey);

        var profileDirectory = _profileService.GetProfileDirectory(accountKey);
        if (profileDirectory is null)
        {
            _logger.LogWarning("No browser profile found for {AccountKey}", accountKey);
            return false;
        }

        IPage? page = null;
        try
        {
            page = await _browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            await page.GotoAsync(_options.BaseUrl, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.NetworkIdle,
                Timeout = _options.NavigationTimeoutSeconds * 1000f
            });

            var isLoggedIn = await _browserService.IsLoggedInAsync(page, cancellationToken);

            await UpdateSessionStatusAsync(accountKey, isLoggedIn, cancellationToken);
            await _browserService.CloseAsync(page);

            _logger.LogInformation("Session validation for {AccountKey}: {Status}", accountKey, isLoggedIn ? "Valid" : "Invalid");
            return isLoggedIn;
        }
        catch (BrowserBusyException)
        {
            // A running job is using this very session; keep the last known state instead of logging the user out.
            var session = await GetSessionAsync(accountKey, cancellationToken);
            return session?.IsLoggedIn ?? false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to validate session for {AccountKey}", accountKey);
            await _browserService.CloseAsync(page);
            return false;
        }
    }

    public async Task<InstagramProfileInfo?> GetProfileInfoAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountKey);

        var profileDirectory = _profileService.GetProfileDirectory(accountKey);
        if (profileDirectory is null)
            return null;

        IPage? page = null;
        try
        {
            page = await _browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            await page.GotoAsync(_options.BaseUrl, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.NetworkIdle,
                Timeout = _options.NavigationTimeoutSeconds * 1000f
            });

            var profileInfo = await _browserService.GetProfileInfoAsync(page, cancellationToken);
            await _browserService.CloseAsync(page);

            return profileInfo;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get profile info for {AccountKey}", accountKey);
            await _browserService.CloseAsync(page);
            return null;
        }
    }

    public async Task LogoutAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountKey);

        _logger.LogInformation("Logging out and removing session for {AccountKey}", accountKey);
        await ReleaseBrowserAsync(accountKey, cancellationToken);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var session = await context.InstagramAuthSessions
            .FirstOrDefaultAsync(s => s.AccountKey == accountKey, cancellationToken);

        if (session is not null)
        {
            session.IsLoggedIn = false;
            session.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
        }

        if (_profileService.GetProfileDirectory(accountKey) is { } profileDirectory && !await ForgetLoginAsync(accountKey, profileDirectory, cancellationToken))
            throw new IOException("The saved login could not be deleted. Close the app, open it again and log out once more.");

        // Another account may still be logged in here.
        if (!await context.InstagramAuthSessions.AnyAsync(s => s.IsLoggedIn, cancellationToken))
            await _accountLock.SetAsync(true);

        _logger.LogInformation("Logged out and deleted browser profile for {AccountKey}", accountKey);
    }

    /// <summary>
    /// Deletes the whole browser profile, but gives the new one the same device numbers. Without them Instagram and Facebook
    /// see an unknown device at every login, and ask for letters and codes again.
    /// </summary>
    private async Task<bool> ForgetLoginAsync(string accountKey, string profileDirectory, CancellationToken cancellationToken)
    {
        var device = await UseProfileAsync(profileDirectory, context => context.CookiesAsync(), cancellationToken);
        if (!await _profileService.DeleteProfileAsync(accountKey))
            return false;

        var kept = (device ?? [])
            .Where(c => DeviceCookies.Contains(c.Name))
            .Select(c => new Cookie
            {
                Name = c.Name, Value = c.Value, Domain = c.Domain, Path = c.Path,
                Expires = c.Expires, HttpOnly = c.HttpOnly, Secure = c.Secure, SameSite = c.SameSite
            })
            .ToList();

        if (kept.Count > 0)
        {
            await UseProfileAsync(_profileService.GetOrCreateProfileDirectory(accountKey), async context =>
            {
                await context.AddCookiesAsync(kept);
                return true;
            }, cancellationToken);
        }

        return true;
    }

    private async Task<T?> UseProfileAsync<T>(string profileDirectory, Func<IBrowserContext, Task<T>> action, CancellationToken cancellationToken)
    {
        IPage? page = null;
        try
        {
            page = await _browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            return await action(page.Context);
        }
        catch (PlaywrightException ex)
        {
            // Logging out must work without this too.
            _logger.LogWarning(ex, "The browser could not keep the device numbers");
            return default;
        }
        finally
        {
            await _browserService.CloseAsync(page);
        }
    }

    /// <summary>A running job uses the login that is about to be deleted, so it stops first, after the person it is working on.</summary>
    private async Task ReleaseBrowserAsync(string accountKey, CancellationToken cancellationToken)
    {
        foreach (var job in await _automationService.GetAllJobsAsync())
        {
            if (job.AccountKey == accountKey && job.Status is (JobStatus.Running or JobStatus.Pending))
                await _automationService.PauseJobAsync(job.JobId);
        }

        await _browserService.WaitUntilFreeAsync(TimeSpan.FromSeconds(45), cancellationToken);
    }

    public async Task<IReadOnlyList<InstagramAuthSessionDto>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.InstagramAuthSessions
            .AsNoTracking()
            .OrderByDescending(s => s.LastLoginAt ?? s.CreatedAt)
            .Select(s => new InstagramAuthSessionDto
            {
                Id = s.Id,
                AccountKey = s.AccountKey,
                Username = s.Username,
                DisplayName = s.DisplayName,
                ProfilePictureUrl = s.ProfilePictureUrl,
                ProfileDirectory = s.ProfileDirectory,
                IsLoggedIn = s.IsLoggedIn,
                RememberSession = s.RememberSession,
                LastLoginAt = s.LastLoginAt,
                LastValidatedAt = s.LastValidatedAt,
                CreatedAt = s.CreatedAt
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<InstagramAuthSessionDto?> GetSessionAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountKey);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.InstagramAuthSessions
            .AsNoTracking()
            .Where(s => s.AccountKey == accountKey)
            .Select(s => new InstagramAuthSessionDto
            {
                Id = s.Id,
                AccountKey = s.AccountKey,
                Username = s.Username,
                DisplayName = s.DisplayName,
                ProfilePictureUrl = s.ProfilePictureUrl,
                ProfileDirectory = s.ProfileDirectory,
                IsLoggedIn = s.IsLoggedIn,
                RememberSession = s.RememberSession,
                LastLoginAt = s.LastLoginAt,
                LastValidatedAt = s.LastValidatedAt,
                CreatedAt = s.CreatedAt
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task PersistSessionAsync(string accountKey, InstagramLoginResult login, bool rememberSession)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var existing = await context.InstagramAuthSessions
            .FirstOrDefaultAsync(s => s.AccountKey == accountKey);

        var profileDirectory = _profileService.GetOrCreateProfileDirectory(accountKey);
        var now = DateTime.UtcNow;

        if (existing is null)
        {
            context.InstagramAuthSessions.Add(new InstagramAuthSession
            {
                AccountKey = accountKey,
                Username = login.Username,
                DisplayName = login.DisplayName,
                ProfilePictureUrl = login.ProfilePictureUrl,
                ProfileDirectory = profileDirectory,
                IsLoggedIn = true,
                LastLoginAt = now,
                LastValidatedAt = now,
                RememberSession = rememberSession,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        else
        {
            existing.Username = login.Username;
            existing.DisplayName = login.DisplayName;
            existing.ProfilePictureUrl = login.ProfilePictureUrl;
            existing.ProfileDirectory = profileDirectory;
            existing.IsLoggedIn = true;
            existing.LastLoginAt = now;
            existing.LastValidatedAt = now;
            existing.RememberSession = rememberSession;
            existing.UpdatedAt = now;
        }

        await context.SaveChangesAsync();
    }

    private async Task UpdateSessionStatusAsync(string accountKey, bool isLoggedIn, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var session = await context.InstagramAuthSessions
            .FirstOrDefaultAsync(s => s.AccountKey == accountKey, cancellationToken);

        if (session is null)
            return;

        session.IsLoggedIn = isLoggedIn;
        session.LastValidatedAt = DateTime.UtcNow;
        session.UpdatedAt = DateTime.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
    }
}
