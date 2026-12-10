using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.BackgroundJobs;

/// <summary>
/// Background worker that consumes the automation job queue channel.
/// Runs as a hosted service, processing jobs concurrently up to MaxConcurrentWorkers.
/// Jobs that use the Instagram browser run one at a time, because there is one signed-in session.
/// The worker handles retries and status changes, and broadcasts progress via SignalR.
/// </summary>
public sealed class BackgroundJobWorker : BackgroundService
{
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(2);

    private readonly AutomationService _automationService;
    private readonly IAutomationProgressService _progressService;
    private readonly Options.AutomationOptions _options;
    private readonly ILogger<BackgroundJobWorker> _logger;
    private readonly SemaphoreSlim _concurrencyLimiter;
    private readonly SemaphoreSlim _browserJobs = new(1, 1);
    private readonly InstagramJobExecutor _instagramExecutor;

    public BackgroundJobWorker(
        AutomationService automationService,
        IAutomationProgressService progressService,
        InstagramJobExecutor instagramExecutor,
        IOptions<Options.AutomationOptions> options,
        ILogger<BackgroundJobWorker> logger)
    {
        _automationService = automationService;
        _progressService = progressService;
        _instagramExecutor = instagramExecutor;
        _options = options.Value;
        _logger = logger;
        _concurrencyLimiter = new SemaphoreSlim(_options.MaxConcurrentWorkers, _options.MaxConcurrentWorkers);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _automationService.PauseInterruptedJobsAsync();

        if (!_options.Enabled)
        {
            _logger.LogInformation("Automation engine is disabled. Background worker will not start.");
            return;
        }

        _logger.LogInformation("Background job worker started. Max concurrent workers: {Max}", _options.MaxConcurrentWorkers);

        _ = ResumeDueJobsAsync(stoppingToken);

        await foreach (var signal in _automationService.QueueReader.ReadAllAsync(stoppingToken))
        {
            await _concurrencyLimiter.WaitAsync(stoppingToken);

            _ = ProcessJobAsync(signal, stoppingToken);
        }
    }

    /// <summary>Continues jobs that wait for the daily limit, also when their time passed while the app was closed.</summary>
    private async Task ResumeDueJobsAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));

        try
        {
            do
            {
                try
                {
                    await _automationService.ResumeDueJobsAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not continue waiting jobs");
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessJobAsync(QueuedJobSignal signal, CancellationToken cancellationToken)
    {
        var usesBrowser = InstagramJobExecutor.Supports(signal.Type);
        var hasBrowser = false;

        try
        {
            if (usesBrowser)
            {
                await _browserJobs.WaitAsync(cancellationToken);
                hasBrowser = true;
            }

            var job = await _automationService.GetJobAsync(signal.JobId);
            if (job is null || job.Status != JobStatus.Pending)
                return;

            await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Running);
            await _progressService.NotifyJobStartedAsync(signal.JobId, signal.Type);

            _logger.LogInformation("Processing automation job {JobId} of type {Type}", signal.JobId, signal.Type);

            try
            {
                var result = usesBrowser
                    ? await _instagramExecutor.RunAsync(signal.JobId, signal.Type, cancellationToken)
                    : new JobRunResult(JobStatus.Failed, $"{signal.Type} automation is not implemented.");

                await ApplyResultAsync(signal, result);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Paused, "The app was closed before this job finished. Resume to continue.");
            }
            catch (Exception ex)
            {
                await HandleJobFailureAsync(signal, ex.Message, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} could not be processed", signal.JobId);
            await PauseAfterErrorAsync(signal, ex);
        }
        finally
        {
            if (hasBrowser)
                _browserJobs.Release();
            _concurrencyLimiter.Release();
        }
    }

    /// <summary>Without this the job would stay "In line" forever, because its signal already left the queue.</summary>
    private async Task PauseAfterErrorAsync(QueuedJobSignal signal, Exception error)
    {
        try
        {
            var job = await _automationService.GetJobAsync(signal.JobId);
            if (job?.Status is not (JobStatus.Pending or JobStatus.Running or JobStatus.Retrying))
                return;

            var message = $"The app had a problem and could not go on with this job: {error.GetBaseException().Message}";
            await ApplyResultAsync(signal, new JobRunResult(JobStatus.Paused, message, DateTime.UtcNow + RetryAfterError));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} could not be paused after an error", signal.JobId);
        }
    }

    private async Task ApplyResultAsync(QueuedJobSignal signal, JobRunResult result)
    {
        switch (result.Status)
        {
            case JobStatus.Completed:
                await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Completed, resultMessage: result.Message);
                await _progressService.NotifyJobCompletedAsync(signal.JobId, signal.Type, result.Message);
                break;
            case JobStatus.Paused:
                await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Paused, errorMessage: result.Message, resumeAt: result.ResumeAt);
                await _progressService.NotifyJobPausedAsync(signal.JobId, result.Message);
                break;
            case JobStatus.Failed:
                await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Failed, errorMessage: result.Message);
                await _progressService.NotifyJobFailedAsync(signal.JobId, signal.Type, result.Message ?? "Unknown error");
                break;
        }
    }

    private async Task HandleJobFailureAsync(QueuedJobSignal signal, string error, CancellationToken cancellationToken)
    {
        var job = await _automationService.GetJobAsync(signal.JobId);
        if (job is null)
            return;

        if (job.RetryCount < job.MaxRetries)
        {
            _logger.LogWarning("Job {JobId} failed, scheduling retry {RetryCount}/{MaxRetries}: {Error}",
                signal.JobId, job.RetryCount + 1, job.MaxRetries, error);

            await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Retrying, errorMessage: error);
            await _progressService.NotifyJobRetryingAsync(signal.JobId, job.RetryCount + 1, job.MaxRetries);

            await Task.Delay(_options.RetryDelayMs, cancellationToken);

            await _automationService.RetryJobAsync(signal.JobId);
        }
        else
        {
            await _automationService.UpdateJobStatusAsync(signal.JobId, JobStatus.Failed, errorMessage: error);
            await _progressService.NotifyJobFailedAsync(signal.JobId, signal.Type, error);
        }
    }

    public override void Dispose()
    {
        _concurrencyLimiter.Dispose();
        base.Dispose();
    }
}
