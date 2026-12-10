using System.Linq.Expressions;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Services;

/// <summary>
/// Automation service that manages job lifecycle: enqueue, pause, resume, retry, cancel.
/// Persists all state changes to the database and broadcasts progress via SignalR.
/// Uses an in-memory channel-based queue for the background worker to consume.
/// </summary>
public sealed class AutomationService : IAutomationService
{
    private readonly IDbContextFactory<Data.ApplicationDbContext> _contextFactory;
    private readonly IAutomationProgressService _progressService;
    private readonly IOptions<Options.AutomationOptions> _options;
    private readonly ILogger<AutomationService> _logger;
    private readonly IDailyLimitService _limits;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly System.Threading.Channels.Channel<QueuedJobSignal> _queue;

    private static readonly Expression<Func<AutomationJob, AutomationJobDto>> ToDto = j => new AutomationJobDto
    {
        JobId = j.JobId,
        Type = j.Type,
        Status = j.Status,
        QueuedAt = j.QueuedAt,
        StartedAt = j.StartedAt,
        CompletedAt = j.CompletedAt,
        RetryCount = j.RetryCount,
        MaxRetries = j.MaxRetries,
        ErrorMessage = j.ErrorMessage,
        ResultMessage = j.ResultMessage,
        AccountKey = j.AccountKey,
        ResumeAt = j.ResumeAt
    };

    public AutomationService(
        IDbContextFactory<Data.ApplicationDbContext> contextFactory,
        IAutomationProgressService progressService,
        IOptions<Options.AutomationOptions> options,
        IDailyLimitService limits,
        IServiceScopeFactory scopeFactory,
        ILogger<AutomationService> logger)
    {
        _limits = limits;
        _scopeFactory = scopeFactory;
        _contextFactory = contextFactory;
        _progressService = progressService;
        _options = options;
        _logger = logger;
        _queue = System.Threading.Channels.Channel.CreateUnbounded<QueuedJobSignal>();
    }

    /// <summary>
    /// Reader channel for the background worker to consume queued job signals.
    /// </summary>
    public System.Threading.Channels.ChannelReader<QueuedJobSignal> QueueReader => _queue.Reader;

    public async Task<string> EnqueueJobAsync(AutomationType type, Dictionary<string, object>? parameters = null) =>
        await EnqueueAsync(type, parameters, [], null);

    public async Task<string> EnqueuePeopleJobAsync(AutomationType type, IReadOnlyCollection<string> usernames)
    {
        var people = usernames
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (people.Count == 0)
            throw new InvalidOperationException("Select at least one person.");

        var accountKey = await GetCurrentAccountKeyAsync();
        var waiting = await GetWaitingUsernamesAsync(type, accountKey);
        people.RemoveAll(waiting.Contains);

        if (people.Count == 0)
            throw new InvalidOperationException("These people are already waiting in a job.");

        return await EnqueueAsync(type, null, people, accountKey);
    }

    private async Task<string?> GetCurrentAccountKeyAsync()
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IApplicationSessionService>().GetCurrentAccountKeyAsync();
    }

    private async Task<HashSet<string>> GetWaitingUsernamesAsync(AutomationType type, string? accountKey)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var usernames = await context.AutomationJobItems
            .Where(i => i.Status == JobItemStatus.Pending)
            .Where(i => context.AutomationJobs.Any(j =>
                j.JobId == i.JobId && j.Type == type && j.AccountKey == accountKey &&
                j.Status != JobStatus.Completed && j.Status != JobStatus.Failed && j.Status != JobStatus.Cancelled))
            .Select(i => i.Username)
            .ToListAsync();

        return usernames.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<PeopleJobDto>> GetPeopleJobsAsync(int take = 20)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var jobs = (await GetAllJobsAsync())
            .Where(j => Automation.Instagram.InstagramJobExecutor.Supports(j.Type))
            .Take(take)
            .ToList();
        var ids = jobs.Select(j => j.JobId).ToList();

        var counts = await context.AutomationJobItems
            .Where(i => ids.Contains(i.JobId))
            .GroupBy(i => new { i.JobId, i.Status })
            .Select(g => new { g.Key.JobId, g.Key.Status, Count = g.Count() })
            .ToListAsync();

        return jobs
            .Select(j => new PeopleJobDto(j, counts.Where(c => c.JobId == j.JobId).ToDictionary(c => c.Status, c => c.Count)))
            .Where(j => j.Total > 0)
            .ToList();
    }

    public async Task<IReadOnlyList<AutomationJobItem>> GetJobItemsAsync(string jobId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.AutomationJobItems.AsNoTracking().Where(i => i.JobId == jobId).OrderBy(i => i.Id).ToListAsync();
    }

    /// <summary>
    /// The queue lives in memory, so jobs left over from a previous run would never start again.
    /// They are paused instead of resumed, because they change the user's account.
    /// </summary>
    public async Task PauseInterruptedJobsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.AutomationJobs
            .Where(j => j.Status == JobStatus.Running || j.Status == JobStatus.Pending || j.Status == JobStatus.Retrying)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Paused)
                .SetProperty(j => j.ErrorMessage, "The app was closed before this job finished. Resume to continue."));
    }

    /// <summary>Continues the jobs that paused themselves and whose time has come. Called by the background worker.</summary>
    public async Task ResumeDueJobsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var due = await context.AutomationJobs
            .Where(j => j.Status == JobStatus.Paused && j.ResumeAt <= now)
            .OrderBy(j => j.Id)
            .Select(j => j.JobId)
            .ToListAsync();

        foreach (var jobId in due)
            await ResumeJobAsync(jobId);
    }

    public async Task SetRemovalLimitAsync(int limit)
    {
        await _limits.SetRemovalLimitAsync(limit);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var types = DailyLimitService.RemovalTypes.ToArray();
        var waiting = await context.AutomationJobs
            .Where(j => j.Status == JobStatus.Paused && j.ResumeAt != null && types.Contains(j.Type))
            .Select(j => new { j.JobId, j.Type, j.AccountKey })
            .ToListAsync();

        foreach (var job in waiting)
        {
            if (job.AccountKey is null || !(await _limits.GetUsageAsync(job.AccountKey, job.Type)).IsReached)
                await ResumeJobAsync(job.JobId);
        }
    }

    private async Task<string> EnqueueAsync(
        AutomationType type, Dictionary<string, object>? parameters, List<string> usernames, string? accountKey)
    {
        var jobId = Guid.NewGuid().ToString("N");
        var maxRetries = _options.Value.MaxRetries;

        await using var context = await _contextFactory.CreateDbContextAsync();

        var job = new AutomationJob
        {
            JobId = jobId,
            Type = type,
            Status = JobStatus.Pending,
            ParametersJson = AutomationJob.SerializeParameters(parameters ?? []),
            QueuedAt = DateTime.UtcNow,
            MaxRetries = maxRetries,
            AccountKey = accountKey
        };

        context.AutomationJobs.Add(job);
        context.AutomationJobItems.AddRange(usernames.Select(u => new AutomationJobItem { JobId = jobId, Username = u }));
        await context.SaveChangesAsync();

        await _progressService.NotifyJobQueuedAsync(jobId, type);

        await _queue.Writer.WriteAsync(new QueuedJobSignal(jobId, type));

        _logger.LogInformation("Enqueued automation job {JobId} of type {Type}", jobId, type);
        return jobId;
    }

    public async Task<bool> PauseJobAsync(string jobId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var job = await context.AutomationJobs.FirstOrDefaultAsync(j => j.JobId == jobId);
        var isWaiting = job is { Status: JobStatus.Paused, ResumeAt: not null };
        if (job is null || (job.Status is not (JobStatus.Running or JobStatus.Pending) && !isWaiting))
            return false;

        job.Status = JobStatus.Paused;
        job.ResumeAt = null;
        job.ErrorMessage = null;
        job.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();

        await _progressService.NotifyJobPausedAsync(jobId);
        return true;
    }

    public async Task<bool> ResumeJobAsync(string jobId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var job = await context.AutomationJobs.FirstOrDefaultAsync(j => j.JobId == jobId);
        if (job is null || job.Status != JobStatus.Paused)
            return false;

        job.Status = JobStatus.Pending;
        job.ResumeAt = null;
        job.ErrorMessage = null;
        job.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();

        await _progressService.NotifyJobResumedAsync(jobId);

        await _queue.Writer.WriteAsync(new QueuedJobSignal(jobId, job.Type));
        return true;
    }

    public async Task<bool> RetryJobAsync(string jobId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var job = await context.AutomationJobs.FirstOrDefaultAsync(j => j.JobId == jobId);
        if (job is null || job.Status is not (JobStatus.Failed or JobStatus.Retrying))
            return false;

        job.Status = JobStatus.Pending;
        job.RetryCount++;
        job.ErrorMessage = null;
        job.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();

        await _progressService.NotifyJobRetryingAsync(jobId, job.RetryCount, job.MaxRetries);

        await _queue.Writer.WriteAsync(new QueuedJobSignal(jobId, job.Type));
        return true;
    }

    public async Task<bool> CancelJobAsync(string jobId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var job = await context.AutomationJobs.FirstOrDefaultAsync(j => j.JobId == jobId);
        if (job is null)
            return false;

        if (job.Status is JobStatus.Completed or JobStatus.Cancelled)
            return false;

        job.Status = JobStatus.Cancelled;
        job.ResumeAt = null;
        job.CompletedAt = DateTime.UtcNow;
        job.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();

        await _progressService.NotifyJobCancelledAsync(jobId);
        return true;
    }

    public async Task<IReadOnlyList<AutomationJobDto>> GetAllJobsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        return await context.AutomationJobs
            .AsNoTracking()
            .OrderByDescending(j => j.QueuedAt)
            .Select(ToDto)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<AutomationJobDto>> GetJobsByStatusAsync(JobStatus status)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        return await context.AutomationJobs
            .AsNoTracking()
            .Where(j => j.Status == status)
            .OrderByDescending(j => j.QueuedAt)
            .Select(ToDto)
            .ToListAsync();
    }

    public async Task<AutomationJobDto?> GetJobAsync(string jobId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        return await context.AutomationJobs
            .AsNoTracking()
            .Where(j => j.JobId == jobId)
            .Select(ToDto)
            .FirstOrDefaultAsync();
    }

    public async Task<AutomationStatsDto> GetStatsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var jobs = context.AutomationJobs.AsNoTracking();

        return new AutomationStatsDto
        {
            TotalJobs = await jobs.CountAsync(),
            PendingCount = await jobs.CountAsync(j => j.Status == JobStatus.Pending),
            RunningCount = await jobs.CountAsync(j => j.Status == JobStatus.Running),
            CompletedCount = await jobs.CountAsync(j => j.Status == JobStatus.Completed),
            FailedCount = await jobs.CountAsync(j => j.Status == JobStatus.Failed),
            CancelledCount = await jobs.CountAsync(j => j.Status == JobStatus.Cancelled),
            PausedCount = await jobs.CountAsync(j => j.Status == JobStatus.Paused)
        };
    }

    /// <summary>
    /// Updates job status in the database. Called by the background worker.
    /// </summary>
    public async Task UpdateJobStatusAsync(
        string jobId, JobStatus status, string? errorMessage = null, string? resultMessage = null, DateTime? resumeAt = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var job = await context.AutomationJobs.FirstOrDefaultAsync(j => j.JobId == jobId);
        if (job is null)
            return;

        job.Status = status;
        job.ResumeAt = resumeAt;
        job.UpdatedAt = DateTime.UtcNow;

        if (status == JobStatus.Running && job.StartedAt is null)
            job.StartedAt = DateTime.UtcNow;

        if (status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled)
            job.CompletedAt = DateTime.UtcNow;

        if (errorMessage is not null)
            job.ErrorMessage = errorMessage;

        if (resultMessage is not null)
            job.ResultMessage = resultMessage;

        await context.SaveChangesAsync();
    }
}

/// <summary>
/// Signal sent through the channel queue to notify the background worker of a job to process.
/// </summary>
public sealed record QueuedJobSignal(string JobId, AutomationType Type);
