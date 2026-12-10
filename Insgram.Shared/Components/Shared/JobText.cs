using System.Globalization;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;

namespace Insgram_Manager.Components.Shared;

/// <summary>Words and colors for jobs, the same on every page.</summary>
public static class JobText
{
    public static string Action(AutomationType type) => type switch
    {
        AutomationType.Unfollow => "Unfollow",
        AutomationType.CancelPendingRequests => "Cancel requests",
        AutomationType.RemoveFollower => "Remove followers",
        AutomationType.ScanProfiles => "Read bios",
        _ => type.ToString()
    };

    public static string Status(AutomationJobDto job) => job.IsWaiting ? "Waiting" : job.Status switch
    {
        JobStatus.Pending => "In line",
        JobStatus.Cancelled => "Stopped",
        _ => job.Status.ToString()
    };

    public static string Color(AutomationJobDto job) => job.IsWaiting ? "blue" : job.Status switch
    {
        JobStatus.Completed => "green",
        JobStatus.Failed => "red",
        JobStatus.Paused => "orange",
        JobStatus.Cancelled => "default",
        _ => "purple"
    };

    /// <summary>When a waiting job goes on, in the user's own time.</summary>
    public static string Continues(AutomationJobDto job)
    {
        if (job.ResumeAt is not { } resumeAt)
            return string.Empty;

        // SQLite returns times without a kind; everything stored is UTC.
        var local = DateTime.SpecifyKind(resumeAt, DateTimeKind.Utc).ToLocalTime();
        if (local <= DateTime.Now.AddSeconds(30))
            return "in a moment";

        var time = local.ToString("h:mm tt", CultureInfo.InvariantCulture);
        return (local.Date - DateTime.Today).Days switch
        {
            0 => $"today at {time}",
            1 => $"tomorrow at {time}",
            _ => $"on {local.ToString("d MMMM", CultureInfo.InvariantCulture)} at {time}"
        };
    }
}
