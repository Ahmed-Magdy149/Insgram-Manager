using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Domain.Entities;

/// <summary>
/// One person targeted by an automation job. Saved as soon as it is processed,
/// so an interrupted job continues where it stopped and the final report is always complete.
/// </summary>
public class AutomationJobItem : BaseEntity
{
    public string JobId { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public JobItemStatus Status { get; set; } = JobItemStatus.Pending;

    public string? Note { get; set; }

    public DateTime? CompletedAt { get; set; }
}
