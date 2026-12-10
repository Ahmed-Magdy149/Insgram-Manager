using Insgram_Manager.Components.Shared;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for the dashboard. Every number comes from the shared overview and opens the list behind it.
/// </summary>
public class DashboardPageBase : DataOverviewComponentBase
{
    [Inject]
    private IDashboardService DashboardService { get; set; } = default!;

    protected static readonly (PeopleSegment Segment, string Icon, string Color)[] Cards =
    [
        (PeopleSegment.Followers, "user-add", "blue"),
        (PeopleSegment.Following, "usergroup-add", "green"),
        (PeopleSegment.Mutual, "swap", "purple"),
        (PeopleSegment.PendingRequests, "clock-circle", "orange"),
        (PeopleSegment.NotFollowingBack, "user-delete", "orange"),
        (PeopleSegment.NotFollowedByMe, "question-circle", "blue"),
        (PeopleSegment.LostFollowers, "disconnect", "purple"),
        (PeopleSegment.UnfollowedByMe, "user", "green")
    ];

    /// <summary>The people lists are already in the cards above.</summary>
    protected IReadOnlyList<DataGroup> OtherGroups => [.. Overview!.Groups.Where(g => g.Key != ExportCatalog.PeopleGroup)];

    protected IReadOnlyList<ImportHistoryItem> ImportHistory { get; private set; } = [];

    /// <summary>The newest file that was really added. A failed one changed nothing.</summary>
    protected ImportHistoryItem? LastImport => ImportHistory.FirstOrDefault(i => i.Status != "Failed");

    protected override async Task OnOverviewLoadedAsync() =>
        ImportHistory = await DashboardService.GetImportHistoryAsync(10);

    protected static string GetStatusLabel(string status) => status switch
    {
        "Completed" => "Added",
        "CompletedWithErrors" => "Added with warnings",
        _ => status
    };

    protected static string GetStatusColor(string status) => status switch
    {
        "Completed" => "green",
        "CompletedWithErrors" => "orange",
        "Failed" => "red",
        _ => "default"
    };
}
