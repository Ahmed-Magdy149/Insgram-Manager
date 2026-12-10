using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Domain.Entities;

/// <summary>
/// Represents an Instagram relationship entry parsed from an Instagram data export.
/// Captures the account, display name, and the type of relationship (e.g., followers, following, blocked).
/// </summary>
public class InstagramRelationship : BaseEntity
{
    public string Username { get; set; } = string.Empty;

    public string? FullName { get; set; }

    public string? ProfileUrl { get; set; }

    public RelationshipType RelationshipType { get; set; }

    public string? SourceFileName { get; set; }

    public string? ImportSessionId { get; set; }

    public DateTime? FollowDate { get; set; }

    public bool IsCancelled { get; set; }

    public DateTime? CancelledAt { get; set; }

    /// <summary>
    /// When this relationship stopped existing (missing from a newer export, or removed by a job).
    /// Removed rows are hidden from every query by a global filter in the DbContext.
    /// </summary>
    public DateTime? RemovedAt { get; set; }
}
