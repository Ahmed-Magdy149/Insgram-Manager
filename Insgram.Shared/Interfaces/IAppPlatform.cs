namespace Insgram_Manager.Interfaces;

/// <summary>The few things that the website, the computer and the phone do in their own way.</summary>
public interface IAppPlatform
{
    /// <summary>On a phone the app works through the Instagram app, so it needs no login and no browser of its own.</summary>
    bool UsesInstagramApp { get; }

    /// <summary>The address that Google sends the user back to. It must be registered in Google Cloud exactly like this.</summary>
    string DriveRedirectUri { get; }

    /// <summary>Opens Google's permission page. The user ends on the import page again.</summary>
    Task OpenDriveConsentAsync(string url);

    Task SaveFileAsync(string fileName, string contentType, byte[] content);
}
