using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Interfaces;

/// <summary>
/// Provides automation job management: enqueue, pause, resume, retry, cancel,
/// and query job history. All operations are asynchronous and persisted.
/// </summary>
public interface IAutomationService
{
    /// <summary>
    /// Enqueues a new automation job and persists it to the database.
    /// Returns the generated job ID.
    /// </summary>
    Task<string> EnqueueJobAsync(AutomationType type, Dictionary<string, object>? parameters = null);

    /// <summary>
    /// Enqueues a job that processes the given people one by one. Returns the job ID.
    /// People who are already waiting in a job of the same type are left out.
    /// </summary>
    Task<string> EnqueuePeopleJobAsync(AutomationType type, IReadOnlyCollection<string> usernames);

    /// <summary>
    /// Returns the most recent jobs that target people, with their progress.
    /// </summary>
    Task<IReadOnlyList<PeopleJobDto>> GetPeopleJobsAsync(int take = 20);

    /// <summary>
    /// Returns every person in a job with the outcome.
    /// </summary>
    Task<IReadOnlyList<AutomationJobItem>> GetJobItemsAsync(string jobId);

    /// <summary>
    /// Pauses a running or pending job, or stops a paused job from continuing by itself.
    /// </summary>
    Task<bool> PauseJobAsync(string jobId);

    /// <summary>
    /// Resumes a paused job.
    /// </summary>
    Task<bool> ResumeJobAsync(string jobId);

    /// <summary>
    /// Saves how many people the app may remove in 24 hours. Jobs waiting for the limit check again right away.
    /// </summary>
    Task SetRemovalLimitAsync(int limit);

    /// <summary>
    /// Retries a failed job.
    /// </summary>
    Task<bool> RetryJobAsync(string jobId);

    /// <summary>
    /// Cancels a pending, running, or paused job.
    /// </summary>
    Task<bool> CancelJobAsync(string jobId);

    /// <summary>
    /// Returns all automation jobs ordered by most recent first.
    /// </summary>
    Task<IReadOnlyList<AutomationJobDto>> GetAllJobsAsync();

    /// <summary>
    /// Returns jobs filtered by status.
    /// </summary>
    Task<IReadOnlyList<AutomationJobDto>> GetJobsByStatusAsync(JobStatus status);

    /// <summary>
    /// Returns a single job by ID, or null if not found.
    /// </summary>
    Task<AutomationJobDto?> GetJobAsync(string jobId);

    /// <summary>
    /// Returns aggregate statistics about automation jobs.
    /// </summary>
    Task<AutomationStatsDto> GetStatsAsync();
}

/// <summary>
/// DTO representing an automation job for the UI layer.
/// </summary>
public sealed record AutomationJobDto
{
    public string JobId { get; init; } = string.Empty;
    public AutomationType Type { get; init; }
    public JobStatus Status { get; init; }
    public DateTime QueuedAt { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public int RetryCount { get; init; }
    public int MaxRetries { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ResultMessage { get; init; }
    public string? AccountKey { get; init; }
    public DateTime? ResumeAt { get; init; }

    /// <summary>Paused, and continues by itself at <see cref="ResumeAt"/>.</summary>
    public bool IsWaiting => Status == JobStatus.Paused && ResumeAt is not null;

    public TimeSpan? Duration => CompletedAt.HasValue ? CompletedAt - StartedAt : null;
}

/// <summary>
/// Aggregate statistics for the automation dashboard.
/// </summary>
public sealed record AutomationStatsDto
{
    public int TotalJobs { get; init; }
    public int PendingCount { get; init; }
    public int RunningCount { get; init; }
    public int CompletedCount { get; init; }
    public int FailedCount { get; init; }
    public int CancelledCount { get; init; }
    public int PausedCount { get; init; }
}

/// <summary>
/// A job that targets people, with counts per outcome.
/// </summary>
public sealed record PeopleJobDto(AutomationJobDto Job, IReadOnlyDictionary<JobItemStatus, int> Counts)
{
    public int Total => Counts.Values.Sum();
    public int Processed => Total - Count(JobItemStatus.Pending);
    public double Percentage => Total == 0 ? 0 : Math.Round((double)Processed / Total * 100, 1);
    public bool IsActive => Job.Status is JobStatus.Pending or JobStatus.Running or JobStatus.Retrying or JobStatus.Paused;
    public int Count(JobItemStatus status) => Counts.GetValueOrDefault(status);
}
