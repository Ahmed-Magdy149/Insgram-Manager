using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// Outcome of one action on one profile. <see cref="MustStop"/> means Instagram refused or the session ended,
/// so the caller must not continue with the next person.
/// </summary>
public sealed record ProfileActionResult(JobItemStatus Status, string? Note = null, bool MustStop = false);

/// <summary>What a profile page says about a person.</summary>
public sealed record ProfileDetails(string? FullName, string? Biography, int? Followers, int? Following);

/// <summary>Instagram is open and ready, or the reason why the job has to wait.</summary>
public sealed record DriverStart(IInstagramRun? Run, JobRunResult? Problem = null);

/// <summary>
/// Opens Instagram for a job. On a computer this is a Chrome browser that the app controls.
/// On a phone it is the Instagram app, where the user is already logged in.
/// </summary>
public interface IInstagramDriver
{
    Task<DriverStart> OpenAsync(string accountKey, AutomationType type, CancellationToken cancellationToken);
}

/// <summary>Instagram while one job uses it. Disposing closes it.</summary>
public interface IInstagramRun : IAsyncDisposable
{
    /// <summary>Unfollows, cancels a request or removes a follower, and reports success only after Instagram shows it.</summary>
    Task<ProfileActionResult> ApplyAsync(string username, AutomationType type, CancellationToken cancellationToken);

    Task<(ProfileActionResult Result, ProfileDetails? Details)> ReadProfileAsync(string username, CancellationToken cancellationToken);
}
