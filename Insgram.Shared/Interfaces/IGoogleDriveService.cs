namespace Insgram_Manager.Interfaces;

/// <summary>
/// Reads Instagram exports from the user's Google Drive. Read-only: it never changes anything in Drive.
/// </summary>
public interface IGoogleDriveService
{
    /// <summary>True when the Google client ID and secret were entered.</summary>
    Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default);

    /// <summary>True when the user allowed access to their Drive.</summary>
    Task<bool> IsConnectedAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves the Google client. The secret is stored encrypted.</summary>
    Task SaveClientAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default);

    /// <summary>Builds the address of Google's permission page.</summary>
    Task<string> CreateConsentUrlAsync(string redirectUri, CancellationToken cancellationToken = default);

    /// <summary>Finishes the connection when Google sends the user back. Returns false when it was refused or is not valid.</summary>
    Task<bool> CompleteConsentAsync(string? state, string? code, CancellationToken cancellationToken = default);

    /// <summary>Withdraws the permission at Google and forgets it here.</summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Looks for an Instagram export created after the given time and saves it as a ZIP file.
    /// Returns the saved path, or null when no complete export is there yet.
    /// </summary>
    Task<string?> TryDownloadExportAsync(string accountKey, DateTime createdAfter, string folder, CancellationToken cancellationToken = default);
}

/// <summary>Thrown when Google no longer accepts the saved permission and the user has to connect again.</summary>
public sealed class GoogleDriveDisconnectedException()
    : InvalidOperationException("Google Drive is not connected. Connect it again, then continue.");
