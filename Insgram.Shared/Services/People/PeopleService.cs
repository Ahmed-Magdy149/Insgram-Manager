using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Insgram_Manager.Services.People;

/// <inheritdoc cref="IPeopleService"/>
public sealed class PeopleService(IDbContextFactory<ApplicationDbContext> contextFactory) : IPeopleService
{
    private static readonly RelationshipType[] CurrentTypes =
        [RelationshipType.Followers, RelationshipType.Following, RelationshipType.PendingRequests];

    public async Task<IReadOnlyList<Person>> GetPeopleAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var relationships = await context.InstagramRelationships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var profiles = (await context.InstagramAccounts
                .AsNoTracking()
                .Where(a => a.ImportSessionId == InstagramJobExecutor.ScanSessionId)
                .ToListAsync(cancellationToken))
            .GroupBy(a => a.Username, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // People the user removed did not leave on their own, so they are not "lost".
        var removedByUser = (await context.AutomationJobItems
                .AsNoTracking()
                .Where(i => i.Status == JobItemStatus.Done &&
                            context.AutomationJobs.Any(j => j.JobId == i.JobId && j.Type == AutomationType.RemoveFollower))
                .Select(i => i.Username)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var actions = await GetLastActionsAsync(context, cancellationToken);

        var rules = (await GetCategoriesAsync(cancellationToken))
            .Select(c => (Category: c, Terms: PeopleText.SplitTerms(c.Keywords)))
            .ToList();

        return relationships
            .GroupBy(r => r.Username, StringComparer.OrdinalIgnoreCase)
            .Select(g => BuildPerson(g.Key, [.. g], profiles.GetValueOrDefault(g.Key), rules, removedByUser.Contains(g.Key), actions.GetValueOrDefault(g.Key)))
            .Where(p => IsConnected(p) || p.IsBlocked || p.IsCloseFriend || p.IsFavorite || p.IsRecentRequest || p.IsRemovedSuggestion)
            .OrderBy(p => p.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<Person> Filter(IReadOnlyList<Person> people, PeopleFilter filter)
    {
        var terms = PeopleText.SplitTerms(filter.Search);

        return people
            .Where(p => filter.Segment is not { } segment || IsInSegment(p, segment))
            .Where(p => terms.Count == 0 || terms.Any(p.SearchText.Contains))
            .Where(p => string.IsNullOrEmpty(filter.Category) || p.Categories.Contains(filter.Category))
            .Where(p => filter.MinAge is null || p.Age >= filter.MinAge)
            .Where(p => filter.MaxAge is null || p.Age <= filter.MaxAge)
            .ToList();
    }

    public async Task<IReadOnlyList<PeopleCategory>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.PeopleCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);
    }

    public async Task AddCategoryAsync(PeopleCategory category, CancellationToken cancellationToken = default)
    {
        category.Name = category.Name.Trim();
        if (category.Name.Length == 0)
            throw new ArgumentException("Give the category a name.");

        if (PeopleText.SplitTerms(category.Keywords).Count == 0 && category.MinAge is null && category.MaxAge is null)
            throw new ArgumentException("Add at least one word or an age.");

        if (category.MinAge > category.MaxAge)
            throw new ArgumentException("The minimum age is higher than the maximum.");

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        if (await context.PeopleCategories.AnyAsync(c => c.Name == category.Name, cancellationToken))
            throw new ArgumentException("A category with this name already exists.");

        context.PeopleCategories.Add(category);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteCategoryAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await context.PeopleCategories.Where(c => c.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    private static Person BuildPerson(
        string username,
        List<InstagramRelationship> rows,
        InstagramAccount? profile,
        List<(PeopleCategory Category, IReadOnlyList<string> Terms)> rules,
        bool removedByUser,
        PersonAction? action)
    {
        // Until a newer file comes, people stay in the lists of the file, and their result is shown next to them.
        var keptType = action is { Status: JobItemStatus.Done or JobItemStatus.NotFound } ? KeptType(action.Type) : null;
        bool Has(RelationshipType type) => rows.Any(r => r.RelationshipType == type && (r.RemovedAt is null && !r.IsCancelled || type == keptType));

        var followsMe = Has(RelationshipType.Followers);
        var followedByMe = Has(RelationshipType.Following);
        var fullName = profile?.FullName ?? rows.Select(r => r.FullName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        var searchText = PeopleText.Normalize($"{username}\n{fullName}\n{profile?.Biography}");
        var age = PeopleText.FindAge(profile?.Biography, DateTime.Today.Year);

        return new Person
        {
            Username = username,
            FullName = fullName,
            FollowsMe = followsMe,
            FollowedByMe = followedByMe,
            HasPendingRequest = Has(RelationshipType.PendingRequests),
            LostAt = followsMe || removedByUser
                ? null
                : rows.Where(r => r.RelationshipType == RelationshipType.Followers).Max(r => r.RemovedAt),
            UnfollowedByMeAt = followedByMe
                ? null
                : rows.Where(r => r.RelationshipType == RelationshipType.RecentlyUnfollowed).Max(r => (DateTime?)(r.FollowDate ?? r.CreatedAt)),
            IsCloseFriend = Has(RelationshipType.CloseFriends),
            IsFavorite = Has(RelationshipType.Favorites),
            IsBlocked = Has(RelationshipType.Blocked),
            IsRecentRequest = Has(RelationshipType.RecentFollowRequests),
            IsRemovedSuggestion = Has(RelationshipType.RemovedSuggestions),
            Since = rows.Where(r => r.RemovedAt is null && CurrentTypes.Contains(r.RelationshipType)).Min(r => r.FollowDate)
                ?? rows.Where(r => r.RemovedAt is null && r.RelationshipType != RelationshipType.RecentlyUnfollowed).Min(r => r.FollowDate),
            Biography = profile?.Biography,
            Age = age,
            IsScanned = profile is not null,
            SearchText = searchText,
            LastAction = action,
            Categories = rules
                .Where(r => Matches(r.Category, r.Terms, searchText, age))
                .Select(r => r.Category.Name)
                .ToList()
        };
    }

    /// <summary>
    /// The newest result of an unfollow, cancel or remove job for each person, from jobs made after the newest file was added.
    /// A newer file shows the real state again, so older results no longer count.
    /// </summary>
    private static async Task<Dictionary<string, PersonAction>> GetLastActionsAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var lastImport = await context.ImportRecords.MaxAsync(r => (DateTime?)r.StartedAt, cancellationToken) ?? DateTime.MinValue;

        var items = await (
                from item in context.AutomationJobItems.AsNoTracking()
                join job in context.AutomationJobs.AsNoTracking() on item.JobId equals job.JobId
                where job.CreatedAt >= lastImport &&
                      (job.Type == AutomationType.Unfollow || job.Type == AutomationType.CancelPendingRequests || job.Type == AutomationType.RemoveFollower)
                select new { item.Username, job.Type, item.Status, item.Note, item.CompletedAt, item.Id })
            .ToListAsync(cancellationToken);

        return items
            .GroupBy(i => i.Username, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(i => i.Id).Select(i => new PersonAction(i.Type, i.Status, i.Note, i.CompletedAt)).First(),
                StringComparer.OrdinalIgnoreCase);
    }

    private static RelationshipType? KeptType(AutomationType type) => type switch
    {
        AutomationType.Unfollow => RelationshipType.Following,
        AutomationType.CancelPendingRequests => RelationshipType.PendingRequests,
        AutomationType.RemoveFollower => RelationshipType.Followers,
        _ => null
    };

    // Words and an age range in the same category must both match.
    private static bool Matches(PeopleCategory category, IReadOnlyList<string> terms, string searchText, int? age) =>
        (terms.Count == 0 || terms.Any(searchText.Contains)) &&
        (category.MinAge is null || age >= category.MinAge) &&
        (category.MaxAge is null || age <= category.MaxAge);

    private static bool IsInSegment(Person person, PeopleSegment segment) => segment switch
    {
        PeopleSegment.NotFollowingBack => person.FollowedByMe && !person.FollowsMe,
        PeopleSegment.NotFollowedByMe => person.FollowsMe && !person.FollowedByMe,
        PeopleSegment.Mutual => person.FollowsMe && person.FollowedByMe,
        PeopleSegment.Followers => person.FollowsMe,
        PeopleSegment.Following => person.FollowedByMe,
        PeopleSegment.PendingRequests => person.HasPendingRequest,
        PeopleSegment.LostFollowers => person.LostAt is not null,
        PeopleSegment.UnfollowedByMe => person.UnfollowedByMeAt is not null,
        PeopleSegment.Blocked => person.IsBlocked,
        PeopleSegment.CloseFriends => person.IsCloseFriend,
        PeopleSegment.Favorites => person.IsFavorite,
        PeopleSegment.RecentRequests => person.IsRecentRequest,
        PeopleSegment.RemovedSuggestions => person.IsRemovedSuggestion,
        _ => IsConnected(person)
    };

    private static bool IsConnected(Person person) =>
        person.FollowsMe || person.FollowedByMe || person.HasPendingRequest || person.LostAt is not null || person.UnfollowedByMeAt is not null;
}
