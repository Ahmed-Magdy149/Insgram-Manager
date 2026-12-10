namespace Insgram_Manager.Options;

/// <summary>
/// Configuration options for the automation engine.
/// Bound from the "Automation" section in appsettings.json.
/// </summary>
public sealed class AutomationOptions
{
    public const string SectionName = "Automation";

    public int MaxConcurrentWorkers { get; set; } = 3;

    public int QueuePollingIntervalMs { get; set; } = 1000;

    public int MaxRetries { get; set; } = 3;

    public int RetryDelayMs { get; set; } = 5000;

    public bool Enabled { get; set; } = false;

    /// <summary>Pause between two people in an Instagram job.</summary>
    public int DelayBetweenActionsMs { get; set; } = 1500;

    /// <summary>Unfollows, cancelled requests and removed followers allowed in any 24 hours.</summary>
    public int MaxRemovalsPerDay { get; set; } = 200;

    /// <summary>Profiles whose bio may be read in any 24 hours.</summary>
    public int MaxProfileScansPerDay { get; set; } = 300;

    /// <summary>The job pauses itself after this many failures in a row.</summary>
    public int MaxConsecutiveFailures { get; set; } = 5;
}
