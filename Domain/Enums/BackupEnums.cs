namespace Insgram_Manager.Domain.Enums;

/// <summary>Where Instagram puts the exported file.</summary>
public enum BackupDestination
{
    Device = 0,
    GoogleDrive = 1
}

/// <summary>The date ranges Instagram offers on its export screen.</summary>
public enum BackupDateRange
{
    AllTime = 0,
    LastWeek = 1,
    LastMonth = 2,
    LastThreeMonths = 3,
    LastSixMonths = 4,
    LastYear = 5,
    LastThreeYears = 6
}

public enum BackupStatus
{
    /// <summary>Saved here, not sent to Instagram yet.</summary>
    Queued = 0,

    /// <summary>The app is filling in Instagram's export screens.</summary>
    Requesting = 1,

    /// <summary>Instagram is preparing the file.</summary>
    Waiting = 2,

    /// <summary>The file is being downloaded and imported.</summary>
    Importing = 3,

    Done = 4,

    /// <summary>Stopped until the user does something, such as typing a password.</summary>
    NeedsAttention = 5,

    Cancelled = 6
}
