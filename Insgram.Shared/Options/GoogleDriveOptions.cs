namespace Insgram_Manager.Options;

/// <summary>
/// Google endpoints used to read Instagram exports from the user's Drive.
/// Bound from the optional "GoogleDrive" section in appsettings.json. Keys are entered in the app, never here.
/// </summary>
public sealed class GoogleDriveOptions
{
    public const string SectionName = "GoogleDrive";

    public string ConsentUrl { get; set; } = "https://accounts.google.com/o/oauth2/v2/auth";

    public string TokenUrl { get; set; } = "https://oauth2.googleapis.com/token";

    public string RevokeUrl { get; set; } = "https://oauth2.googleapis.com/revoke";

    public string ApiUrl { get; set; } = "https://www.googleapis.com/drive/v3";
}
