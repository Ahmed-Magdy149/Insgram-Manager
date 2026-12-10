namespace Insgram_Manager.Domain.Enums;

/// <summary>
/// Outcome of one person inside an Instagram automation job.
/// </summary>
public enum JobItemStatus
{
    Pending = 0,
    Done = 1,
    Skipped = 2,
    NotFound = 3,
    Failed = 4
}
