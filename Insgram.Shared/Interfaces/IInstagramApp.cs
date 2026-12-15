namespace Insgram_Manager.Interfaces;

/// <summary>Instagram on this phone: the login inside this app, and the Instagram app for the file. Only the phone app has one.</summary>
public interface IInstagramApp
{
    bool IsInstalled { get; }

    /// <summary>This app is logged in to instagram.com, so jobs can run inside it.</summary>
    bool IsLoggedIn { get; }

    /// <summary>Shows Instagram's own login page once. Returns whether the user is logged in afterwards.</summary>
    Task<bool> LogInAsync();

    Task LogOutAsync();

    /// <summary>Opens the page where Instagram prepares a copy of the user's data.</summary>
    Task OpenExportPageAsync();

    /// <summary>When the user last went to Instagram for the file. Android can close this app meanwhile, so it is stored.</summary>
    DateTime? ExportOpenedAt { get; }

    /// <summary>Shows the steps from the start again.</summary>
    void ForgetExport();

    /// <summary>The app may look into the Download folder, where the file from Instagram arrives.</summary>
    bool CanReadDownloads { get; }

    /// <summary>Opens the phone's page where the user lets this app read the Download folder.</summary>
    void AllowDownloads();
}
