using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Interfaces;

/// <summary>
/// Which group of people to show, based on how each person relates to the user.
/// </summary>
public enum PeopleSegment
{
    All = 0,
    NotFollowingBack = 1,
    NotFollowedByMe = 2,
    Mutual = 3,
    Followers = 4,
    Following = 5,
    PendingRequests = 6,
    LostFollowers = 7,
    UnfollowedByMe = 8,
    Blocked = 9,
    CloseFriends = 10,
    Favorites = 11,
    RecentRequests = 12,
    RemovedSuggestions = 13
}

/// <summary>
/// One person, combining every list they appear in with the bio that was read from their profile.
/// </summary>
public sealed record Person
{
    public required string Username { get; init; }
    public string? FullName { get; init; }
    public bool FollowsMe { get; init; }
    public bool FollowedByMe { get; init; }
    public bool HasPendingRequest { get; init; }

    /// <summary>When this person disappeared from the followers list, if they did.</summary>
    public DateTime? LostAt { get; init; }

    /// <summary>When the user stopped following this person, if Instagram still lists it.</summary>
    public DateTime? UnfollowedByMeAt { get; init; }

    public bool IsCloseFriend { get; init; }
    public bool IsFavorite { get; init; }
    public bool IsBlocked { get; init; }
    public bool IsRecentRequest { get; init; }
    public bool IsRemovedSuggestion { get; init; }

    public DateTime? Since { get; init; }
    public string? Biography { get; init; }
    public int? Age { get; init; }
    public bool IsScanned { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>Name, username and bio prepared for searching.</summary>
    public string SearchText { get; init; } = string.Empty;

    /// <summary>What the app last did with this person since the newest file was added, or null.</summary>
    public PersonAction? LastAction { get; init; }

    /// <summary>The app already finished this action for this person, so a new job would only skip them.</summary>
    public bool IsFinished(AutomationType type) =>
        LastAction is { Status: JobItemStatus.Done or JobItemStatus.NotFound } action && action.Type == type;
}

/// <summary>One result of a job for one person: unfollowed, request cancelled, removed, skipped, not found or failed.</summary>
public sealed record PersonAction(AutomationType Type, JobItemStatus Status, string? Note, DateTime? At);

public sealed record PeopleFilter
{
    /// <summary>Null keeps everyone, including people who are only blocked or suggested.</summary>
    public PeopleSegment? Segment { get; init; }

    /// <summary>Words separated by commas or new lines. A person matches when any of them is found.</summary>
    public string? Search { get; init; }

    public string? Category { get; init; }
    public int? MinAge { get; init; }
    public int? MaxAge { get; init; }
}

/// <summary>
/// Combines the imported lists into people, and filters them by relation, text, category and age.
/// </summary>
public interface IPeopleService
{
    Task<IReadOnlyList<Person>> GetPeopleAsync(CancellationToken cancellationToken = default);

    IReadOnlyList<Person> Filter(IReadOnlyList<Person> people, PeopleFilter filter);

    Task<IReadOnlyList<PeopleCategory>> GetCategoriesAsync(CancellationToken cancellationToken = default);

    Task AddCategoryAsync(PeopleCategory category, CancellationToken cancellationToken = default);

    Task DeleteCategoryAsync(int id, CancellationToken cancellationToken = default);
}
