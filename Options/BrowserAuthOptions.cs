namespace Insgram_Manager.Options;

/// <summary>
/// Configuration options for Playwright-based Instagram browser authentication.
/// Bound from the "BrowserAuth" section in appsettings.json.
/// </summary>
public sealed class BrowserAuthOptions
{
    public const string SectionName = "BrowserAuth";

    /// <summary>
    /// Root directory where persistent browser profiles are stored.
    /// Each account gets a subdirectory named after its account key.
    /// </summary>
    public string ProfilesDirectory { get; set; } = "browserprofiles";

    /// <summary>
    /// Whether the browser works hidden. Set to false to watch it while looking for a problem.
    /// </summary>
    public bool Headless { get; set; } = true;

    /// <summary>
    /// How long a login may stand still, in seconds, for example while it waits for a security code.
    /// </summary>
    public int LoginTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// Timeout in seconds for page navigation operations.
    /// </summary>
    public int NavigationTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Instagram login page URL.
    /// </summary>
    public string LoginPageUrl { get; set; } = "https://www.instagram.com/accounts/login/";

    /// <summary>
    /// Instagram base URL.
    /// </summary>
    public string BaseUrl { get; set; } = "https://www.instagram.com";

    /// <summary>
    /// Instagram's "Export your information" page.
    /// </summary>
    public string ExportCenterUrl { get; set; } = "https://accountscenter.instagram.com/info_and_permissions/dyi/";

    /// <summary>
    /// How long an export screen may stay unchanged before the user is asked to help, in seconds.
    /// </summary>
    public int ExportStuckSeconds { get; set; } = 20;

    /// <summary>
    /// Channel to use for Playwright Chromium launch.
    /// </summary>
    public string BrowserChannel { get; set; } = "chrome";
}
