using Microsoft.Playwright;

namespace Insgram_Manager.Interfaces.Authentication;

/// <summary>
/// Abstraction over Playwright browser operations for Instagram.
/// Manages launching persistent Chromium contexts, navigating pages,
/// and extracting session/profile data.
/// </summary>
public interface IInstagramBrowserService : IAsyncDisposable
{
    /// <summary>
    /// Launches a persistent Chromium browser context using the given profile directory.
    /// The browser state (cookies, localStorage, sessionStorage) is persisted in the profile directory.
    /// The browser is hidden unless <paramref name="isVisible"/> is set.
    /// Only one browser can be open at a time. Throws <see cref="BrowserBusyException"/> when another operation holds it.
    /// </summary>
    Task<IPage> LaunchPersistentContextAsync(string profileDirectory, CancellationToken cancellationToken = default, bool isVisible = false);

    /// <summary>
    /// Checks whether the browser is currently logged in to Instagram by inspecting cookies and page state.
    /// </summary>
    Task<bool> IsLoggedInAsync(IPage page, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts the Instagram profile information (username, display name, profile picture) from the browser.
    /// </summary>
    Task<InstagramProfileInfo> GetProfileInfoAsync(IPage page, CancellationToken cancellationToken = default);

    /// <summary>Waits until nothing uses the browser. Throws <see cref="BrowserBusyException"/> when that takes too long.</summary>
    Task WaitUntilFreeAsync(TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes the browser that owns the given page. Does nothing when the page is null or its
    /// browser is already closed, so a caller can never close someone else's browser.
    /// </summary>
    Task CloseAsync(IPage? page);
}

/// <summary>
/// Thrown when the Instagram browser is already being used by another operation.
/// </summary>
public sealed class BrowserBusyException()
    : InvalidOperationException("The Instagram browser is busy. Pause the running job or wait for it to finish.");
