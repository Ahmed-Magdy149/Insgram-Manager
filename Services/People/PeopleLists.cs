using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;

namespace Insgram_Manager.Services.People;

/// <summary>A list of people with its address under /people. Type is set when Instagram exports it as a file.</summary>
public sealed record PeopleList(PeopleSegment Segment, string Slug, string Label, RelationshipType? Type = null)
{
    public string Href => $"people/{Slug}";
}

public static class PeopleLists
{
    /// <summary>The lists in Instagram's "Followers and following" folder, in Instagram's order.</summary>
    public static readonly IReadOnlyList<PeopleList> Exported =
    [
        new(PeopleSegment.Blocked, "blocked", "Blocked", RelationshipType.Blocked),
        new(PeopleSegment.CloseFriends, "close-friends", "Close friends", RelationshipType.CloseFriends),
        new(PeopleSegment.Followers, "followers", "Followers", RelationshipType.Followers),
        new(PeopleSegment.Following, "following", "Following", RelationshipType.Following),
        new(PeopleSegment.PendingRequests, "pending-requests", "Pending follow requests", RelationshipType.PendingRequests),
        new(PeopleSegment.Favorites, "favorites", "Profiles you've favorited", RelationshipType.Favorites),
        new(PeopleSegment.RecentRequests, "recent-requests", "Recent follow requests", RelationshipType.RecentFollowRequests),
        new(PeopleSegment.UnfollowedByMe, "recently-unfollowed", "Recently unfollowed", RelationshipType.RecentlyUnfollowed),
        new(PeopleSegment.RemovedSuggestions, "removed-suggestions", "Removed suggestions", RelationshipType.RemovedSuggestions)
    ];

    /// <summary>Lists the app works out by comparing the exported ones.</summary>
    public static readonly IReadOnlyList<PeopleList> Compared =
    [
        new(PeopleSegment.NotFollowingBack, "not-following-back", "Don't follow me back"),
        new(PeopleSegment.NotFollowedByMe, "not-followed-by-me", "I don't follow back"),
        new(PeopleSegment.Mutual, "mutual", "Mutual"),
        new(PeopleSegment.LostFollowers, "unfollowed-me", "Unfollowed me"),
        new(PeopleSegment.All, "everyone", "Everyone")
    ];

    public static IEnumerable<PeopleList> All => Compared.Concat(Exported);

    public static PeopleList Get(PeopleSegment segment) => All.First(l => l.Segment == segment);

    public static PeopleList? FindBySlug(string? slug) =>
        All.FirstOrDefault(l => l.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase));
}
