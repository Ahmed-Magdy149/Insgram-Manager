namespace Insgram_Manager.Options;

/// <summary>
/// Configuration options for the import module.
/// Bound from the "Import" section in appsettings.json.
/// </summary>
public sealed class ImportOptions
{
    public const string SectionName = "Import";

    public int MaxFileSizeMb { get; set; } = 50;

    public string[] AllowedExtensions { get; set; } = [".json", ".csv", ".html"];

    public int BatchSize { get; set; } = 100;

    public bool SkipDuplicates { get; set; } = true;

    /// <summary>Import new Instagram exports automatically when they finish downloading.</summary>
    public bool AutoImportEnabled { get; set; } = true;

    /// <summary>Folder to watch. Empty means the current user's Downloads folder.</summary>
    public string? WatchFolder { get; set; }

    /// <summary>More folders to watch, for example Documents on a phone.</summary>
    public string[] ExtraWatchFolders { get; set; } = [];

    public int WatchIntervalSeconds { get; set; } = 15;

    /// <summary>Folder for the media and history taken from exports. Empty means a private folder in the Windows user profile.</summary>
    public string? LibraryFolder { get; set; }
}
