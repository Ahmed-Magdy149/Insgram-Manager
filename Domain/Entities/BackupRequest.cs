using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Domain.Entities;

/// <summary>
/// One backup the user asked for, followed from the request on Instagram until the file is imported.
/// </summary>
public class BackupRequest : BaseEntity
{
    public string AccountKey { get; set; } = string.Empty;

    public BackupDestination Destination { get; set; }

    public BackupDateRange DateRange { get; set; }

    /// <summary>Ask only for the follower lists. Much smaller and faster than everything.</summary>
    public bool FollowersOnly { get; set; } = true;

    public BackupStatus Status { get; set; }

    /// <summary>When Instagram accepted the request. Null until then.</summary>
    public DateTime? RequestedAt { get; set; }

    public DateTime? NextCheckAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    /// <summary>Show the browser window on the next check, because the user may have to type something in it.</summary>
    public bool ShowBrowser { get; set; }

    /// <summary>Downloads Instagram already offered before this request, one per line. Never downloaded again.</summary>
    public string? KnownDownloads { get; set; }

    /// <summary>The file may not match this request exactly, so people missing from it must not be marked as gone.</summary>
    public bool MayBeIncomplete { get; set; }

    public string? Message { get; set; }

    public string? FileName { get; set; }
}
