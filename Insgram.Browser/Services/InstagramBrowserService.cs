using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Services.Authentication;

/// <summary>
/// Playwright-based Instagram browser service.
/// Launches persistent Chromium contexts, detects login state, and extracts profile information.
/// The browser stays hidden unless a caller asks for a window.
/// Never launches incognito — always uses persistent contexts to preserve session state.
/// </summary>
public sealed class InstagramBrowserService : IInstagramBrowserService, IAsyncDisposable
{
    private readonly BrowserAuthOptions _options;
    private readonly ILogger<InstagramBrowserService> _logger;
    private IPlaywright? _playwright;
    private IBrowserContext? _browserContext;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public InstagramBrowserService(IOptions<BrowserAuthOptions> options, ILogger<InstagramBrowserService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IPage> LaunchPersistentContextAsync(string profileDirectory, CancellationToken cancellationToken = default, bool isVisible = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!Directory.Exists(profileDirectory))
            Directory.CreateDirectory(profileDirectory);

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
            throw new BrowserBusyException();

        try
        {
            return await LaunchCoreAsync(profileDirectory, isVisible);
        }
        catch
        {
            await CloseCoreAsync();
            throw;
        }
    }

    private async Task<IPage> LaunchCoreAsync(string profileDirectory, bool isVisible)
    {
        _playwright = await Playwright.CreateAsync();

        _browserContext = await _playwright.Chromium.LaunchPersistentContextAsync(profileDirectory, new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = _options.Headless && !isVisible,
            Channel = _options.BrowserChannel,
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
            Locale = "en-US",
            TimezoneId = "America/New_York",
            Args =
            [
                "--disable-blink-features=AutomationControlled",
                "--no-first-run",
                "--no-default-browser-check"
            ]
        });

        var page = _browserContext.Pages.FirstOrDefault() ?? await _browserContext.NewPageAsync();
        page.SetDefaultTimeout(_options.NavigationTimeoutSeconds * 1000f);

        _logger.LogInformation("Launched persistent Chromium context at {ProfileDirectory}", profileDirectory);
        return page;
    }

    public async Task<bool> IsLoggedInAsync(IPage page, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var cookies = await page.Context.CookiesAsync();

            var hasSessionId = cookies.Any(c =>
                string.Equals(c.Name, "sessionid", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(c.Value));

            if (!hasSessionId)
                return false;

            var currentUrl = page.Url;
            if (currentUrl.Contains("/accounts/login", StringComparison.OrdinalIgnoreCase) ||
                currentUrl.Contains("/challenge/", StringComparison.OrdinalIgnoreCase) ||
                currentUrl.Contains("/checkpoint", StringComparison.OrdinalIgnoreCase) ||
                currentUrl.Contains("/auth_platform", StringComparison.OrdinalIgnoreCase) ||
                currentUrl.Contains("/two_factor", StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check login status");
            return false;
        }
    }

    public async Task<InstagramProfileInfo> GetProfileInfoAsync(IPage page, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var isLoggedIn = await IsLoggedInAsync(page, cancellationToken);
        if (!isLoggedIn)
            return new InstagramProfileInfo { IsLoggedIn = false };

        var currentUrl = page.Url;
        if (!currentUrl.Contains("instagram.com", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await page.GotoAsync(_options.BaseUrl, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.NetworkIdle,
                    Timeout = _options.NavigationTimeoutSeconds * 1000f
                });
                await page.WaitForTimeoutAsync(2000);
            }
            catch
            {
            }
        }

        var username = await ExtractUsernameAsync(page);
        var displayName = await ExtractDisplayNameAsync(page);
        var profilePictureUrl = await ExtractProfilePictureUrlAsync(page);

        return new InstagramProfileInfo
        {
            Username = username,
            DisplayName = displayName,
            ProfilePictureUrl = profilePictureUrl,
            IsLoggedIn = true
        };
    }

    public async Task WaitUntilFreeAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(timeout, cancellationToken))
            throw new BrowserBusyException();

        _gate.Release();
    }

    public async Task CloseAsync(IPage? page)
    {
        if (page is null || _browserContext is null || !ReferenceEquals(page.Context, _browserContext))
            return;

        await CloseCoreAsync();
    }

    private async Task CloseCoreAsync()
    {
        try
        {
            if (_browserContext is not null)
                await _browserContext.CloseAsync();
        }
        catch (PlaywrightException ex)
        {
            _logger.LogDebug(ex, "Browser was already closed");
        }
        finally
        {
            _browserContext = null;
            _playwright?.Dispose();
            _playwright = null;
            _gate.Release();
        }

        _logger.LogInformation("Closed Instagram browser context");
    }

    private static async Task<string> ExtractUsernameAsync(IPage page)
    {
        try
        {
            var cookies = await page.Context.CookiesAsync();
            var dsUserId = cookies.FirstOrDefault(c => string.Equals(c.Name, "ds_user_id", StringComparison.OrdinalIgnoreCase));
            if (dsUserId is not null && !string.IsNullOrEmpty(dsUserId.Value))
                return dsUserId.Value;

            var url = page.Url;
            if (url.Contains("instagram.com/") && !url.Contains("/accounts/"))
            {
                var segments = new Uri(url).Segments;
                if (segments.Length > 1)
                    return segments[1].TrimEnd('/');
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    private static async Task<string?> ExtractDisplayNameAsync(IPage page)
    {
        try
        {
            var headerElement = await page.QuerySelectorAsync("header h1, header h2");
            if (headerElement is not null)
            {
                var text = await headerElement.TextContentAsync();
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
        }
        catch
        {
        }

        return null;
    }

    private static async Task<string?> ExtractProfilePictureUrlAsync(IPage page)
    {
        try
        {
            var profileImg = await page.QuerySelectorAsync("header img, img[alt*='profile']");
            if (profileImg is not null)
            {
                var src = await profileImg.GetAttributeAsync("src");
                if (!string.IsNullOrWhiteSpace(src))
                    return src;
            }
        }
        catch
        {
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_browserContext is not null)
            await CloseCoreAsync();
    }
}
