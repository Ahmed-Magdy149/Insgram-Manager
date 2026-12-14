namespace Insgram_Manager.Interfaces;

/// <summary>The Instagram app on this phone. Only the phone app has one.</summary>
public interface IInstagramApp
{
    bool IsInstalled { get; }

    /// <summary>The user gave this app permission to press buttons in Instagram.</summary>
    bool IsAllowed { get; }

    /// <summary>Opens the phone's list of apps with this permission.</summary>
    void OpenPermission();

    /// <summary>Opens the phone's page about this app. Android hides "Allow restricted settings" there.</summary>
    void OpenAppDetails();

    /// <summary>Opens the page where Instagram prepares a copy of the user's data.</summary>
    Task OpenExportPageAsync();

    /// <summary>The app may look into the Download folder, where the file from Instagram arrives.</summary>
    bool CanReadDownloads { get; }

    /// <summary>Opens the phone's page where the user lets this app read the Download folder.</summary>
    void AllowDownloads();
}
