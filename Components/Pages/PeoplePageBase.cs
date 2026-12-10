using System.Text;
using AntDesign;
using Insgram_Manager.Components.Shared;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services.People;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.JSInterop;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for the People page: compare followers and following, search, categorize,
/// pick people, and start background jobs on them.
/// </summary>
public class PeoplePageBase : BaseComponent, IAsyncDisposable
{
    [Inject] private IPeopleService PeopleService { get; set; } = default!;
    [Inject] private IAutomationService AutomationService { get; set; } = default!;
    [Inject] private IJSRuntime JSRuntime { get; set; } = default!;

    private static readonly PeopleSegment[] MainSegments =
    [
        PeopleSegment.NotFollowingBack, PeopleSegment.NotFollowedByMe, PeopleSegment.Mutual, PeopleSegment.Followers, PeopleSegment.Following,
        PeopleSegment.PendingRequests, PeopleSegment.LostFollowers, PeopleSegment.UnfollowedByMe, PeopleSegment.All
    ];

    /// <summary>Which list to open, as written in the address: /people/followers.</summary>
    [Parameter]
    public string? List { get; set; }

    /// <summary>The main lists, plus the open one when it is a smaller list picked from the menu.</summary>
    protected IEnumerable<PeopleList> Segments => MainSegments.Append(Segment).Distinct().Select(PeopleLists.Get);

    protected static readonly AutomationType[] Actions =
        [AutomationType.ScanProfiles, AutomationType.Unfollow, AutomationType.CancelPendingRequests, AutomationType.RemoveFollower];

    private static readonly string[] ReloadEvents =
        ["ImportCompleted", "AutomationJobStarted", "AutomationJobCompleted", "AutomationJobPaused", "AutomationJobFailed", "AutomationJobCancelled"];

    private IReadOnlyList<Person> _people = [];
    private HubConnection? _hubConnection;
    private DateTime _lastJobRefresh = DateTime.MinValue;

    protected List<Person> Visible { get; private set; } = [];
    protected Dictionary<PeopleSegment, int> SegmentCounts { get; private set; } = [];
    protected HashSet<string> Selected { get; } = new(StringComparer.OrdinalIgnoreCase);
    protected IReadOnlyList<PeopleCategory> Categories { get; private set; } = [];
    protected IReadOnlyList<PeopleJobDto> Jobs { get; private set; } = [];

    protected PeopleSegment Segment { get; private set; } = PeopleSegment.NotFollowingBack;
    protected string? Search { get; set; }
    protected string? Category { get; set; }
    protected int? MinAge { get; set; }
    protected int? MaxAge { get; set; }
    protected int PageIndex { get; set; } = 1;
    protected bool IsLoading { get; private set; } = true;

    protected AutomationType? PendingAction { get; private set; }
    protected IReadOnlyList<string> PendingTargets { get; private set; } = [];

    protected bool ShowCategories { get; set; }
    protected PeopleCategory NewCategory { get; private set; } = new();

    protected PeopleJobDto? Report { get; private set; }
    protected IReadOnlyList<AutomationJobItem> ReportItems { get; private set; } = [];

    protected int ScannedCount => _people.Count(p => p.IsScanned);
    protected bool AllVisibleSelected => Visible.Count > 0 && Visible.All(p => Selected.Contains(p.Username));

    protected override async Task OnInitializedAsync()
    {
        Segment = GetRequestedSegment();
        await ReloadAsync();
        await ConnectAsync();
    }

    protected override void OnParametersSet()
    {
        if (Segment == GetRequestedSegment())
            return;

        Segment = GetRequestedSegment();
        OnFilterChanged();
    }

    private PeopleSegment GetRequestedSegment() => PeopleLists.FindBySlug(List)?.Segment ?? PeopleSegment.NotFollowingBack;

    protected async Task ReloadAsync()
    {
        try
        {
            Categories = await PeopleService.GetCategoriesAsync();
            _people = await PeopleService.GetPeopleAsync();
            Jobs = await AutomationService.GetPeopleJobsAsync();
            Selected.IntersectWith(_people.Select(p => p.Username));
            ApplyFilter(keepState: true);
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Failed to load people.", ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    protected void OnFilterChanged() => ApplyFilter(keepState: false);

    private void ApplyFilter(bool keepState)
    {
        var matching = PeopleService.Filter(_people, new PeopleFilter
        {
            Search = Search,
            Category = Category,
            MinAge = MinAge,
            MaxAge = MaxAge
        });

        SegmentCounts = PeopleLists.All.ToDictionary(
            s => s.Segment,
            s => PeopleService.Filter(matching, new PeopleFilter { Segment = s.Segment }).Count);
        Visible = [.. PeopleService.Filter(matching, new PeopleFilter { Segment = Segment })];

        if (keepState)
            return;

        // People hidden by the new filter must never end up in a removal.
        Selected.IntersectWith(Visible.Select(p => p.Username));
        PageIndex = 1;
    }

    protected void ClearFilters()
    {
        Search = Category = null;
        MinAge = MaxAge = null;
        OnFilterChanged();
    }

    protected void Toggle(string username, bool isSelected)
    {
        if (isSelected)
            Selected.Add(username);
        else
            Selected.Remove(username);
    }

    protected void ToggleAllVisible(bool isSelected)
    {
        foreach (var person in Visible)
            Toggle(person.Username, isSelected);
    }

    protected int CountTargets(AutomationType type) => FindTargets(type).Count();

    private IEnumerable<Person> FindTargets(AutomationType type) =>
        _people.Where(p => Selected.Contains(p.Username) && type switch
        {
            AutomationType.Unfollow => p.FollowedByMe,
            AutomationType.CancelPendingRequests => p.HasPendingRequest,
            AutomationType.RemoveFollower => p.FollowsMe,
            _ => true
        });

    protected void AskToRun(AutomationType type)
    {
        PendingTargets = FindTargets(type).Select(p => p.Username).ToList();
        PendingAction = type;
    }

    protected void CancelAction() => PendingAction = null;

    /// <summary>People in the confirmation list whom the user marked on Instagram as close friends or favorites.</summary>
    protected IReadOnlyList<string> PendingFriends => _people
        .Where(p => (p.IsCloseFriend || p.IsFavorite) && PendingTargets.Contains(p.Username))
        .Select(p => p.Username)
        .ToList();

    protected async Task ConfirmActionAsync()
    {
        if (PendingAction is not { } type)
            return;

        PendingAction = null;
        await StartJobAsync(type, PendingTargets);
        Selected.Clear();
    }

    protected async Task RetryFailedAsync()
    {
        if (Report is null)
            return;

        var failed = ReportItems.Where(i => i.Status == JobItemStatus.Failed).Select(i => i.Username).ToList();
        var type = Report.Job.Type;
        Report = null;
        await StartJobAsync(type, failed);
    }

    private async Task StartJobAsync(AutomationType type, IReadOnlyList<string> usernames)
    {
        try
        {
            await AutomationService.EnqueuePeopleJobAsync(type, usernames);
            MessageService.Success($"Started: {GetActionLabel(type)} for {usernames.Count} people.");
            Jobs = await AutomationService.GetPeopleJobsAsync();
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Could not start the job.", ex);
        }
    }

    protected Task PauseAsync(string jobId) => ChangeJobAsync(AutomationService.PauseJobAsync(jobId));

    protected Task ResumeAsync(string jobId) => ChangeJobAsync(AutomationService.ResumeJobAsync(jobId));

    protected Task StopAsync(string jobId) => ChangeJobAsync(AutomationService.CancelJobAsync(jobId));

    private async Task ChangeJobAsync(Task<bool> change)
    {
        if (!await change)
            MessageService.Warning("The job had already changed, so the list was refreshed.");

        Jobs = await AutomationService.GetPeopleJobsAsync();
    }

    protected async Task OpenReportAsync(PeopleJobDto job)
    {
        ReportItems = await AutomationService.GetJobItemsAsync(job.Job.JobId);
        Report = job;
    }

    protected void CloseReport() => Report = null;

    protected async Task AddCategoryAsync()
    {
        try
        {
            await PeopleService.AddCategoryAsync(NewCategory);
            NewCategory = new PeopleCategory();
            await ReloadAsync();
        }
        catch (ArgumentException ex)
        {
            MessageService.Warning(ex.Message);
        }
    }

    protected async Task DeleteCategoryAsync(PeopleCategory category)
    {
        await PeopleService.DeleteCategoryAsync(category.Id);
        if (Category == category.Name)
            Category = null;

        await ReloadAsync();
    }

    protected Task ExportPeopleAsync() => DownloadCsvAsync("people",
        ["Username", "Full name", "Follows me", "I follow", "Request sent", "Since", "Unfollowed me", "I unfollowed", "Close friend", "Favorite", "Age", "Categories", "Bio"],
        Visible.Select(p => new[]
        {
            p.Username, p.FullName, YesNo(p.FollowsMe), YesNo(p.FollowedByMe), YesNo(p.HasPendingRequest),
            p.Since?.ToString("yyyy-MM-dd"), p.LostAt?.ToString("yyyy-MM-dd"),
            p.UnfollowedByMeAt?.ToString("yyyy-MM-dd"), YesNo(p.IsCloseFriend), YesNo(p.IsFavorite), p.Age?.ToString(),
            string.Join(" / ", p.Categories), p.Biography
        }));

    protected Task ExportReportAsync() => DownloadCsvAsync("report",
        ["Username", "Result", "Note", "Time (UTC)"],
        ReportItems.Select(i => new[]
        {
            i.Username, i.Status.ToString(), i.Note, i.CompletedAt?.ToString("yyyy-MM-dd HH:mm:ss")
        }));

    private async Task DownloadCsvAsync(string name, string[] headers, IEnumerable<string?[]> rows)
    {
        var csv = new StringBuilder().AppendLine(string.Join(",", headers));
        foreach (var row in rows)
            csv.AppendLine(string.Join(",", row.Select(EscapeCsv)));

        // The byte order mark makes Excel read Arabic correctly.
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
        await JSRuntime.InvokeVoidAsync("downloadFileFromStream",
            $"instagram-{name}-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            $"data:text/csv;base64,{Convert.ToBase64String(bytes)}");
    }

    private static string YesNo(bool value) => value ? "Yes" : "No";

    private static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;

        // Names and bios are written by strangers; a leading = + - @ would run as a formula in Excel.
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0]))
            text = "'" + text;

        return $"\"{text.Replace("\"", "\"\"")}\"";
    }

    protected static string GetActionLabel(AutomationType type) => type switch
    {
        AutomationType.Unfollow => "Unfollow",
        AutomationType.CancelPendingRequests => "Cancel requests",
        AutomationType.RemoveFollower => "Remove followers",
        AutomationType.ScanProfiles => "Read bios",
        _ => type.ToString()
    };

    protected static string GetItemColor(JobItemStatus status) => status switch
    {
        JobItemStatus.Done => "green",
        JobItemStatus.Failed => "red",
        JobItemStatus.Pending => "blue",
        _ => "default"
    };

    protected static string GetJobColor(JobStatus status) => status switch
    {
        JobStatus.Completed => "green",
        JobStatus.Failed => "red",
        JobStatus.Paused => "orange",
        JobStatus.Cancelled => "default",
        _ => "blue"
    };

    private async Task ConnectAsync()
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(NavigationManager.ToAbsoluteUri("/hubs/notifications"))
            .WithAutomaticReconnect()
            .Build();

        _hubConnection.On<object>("AutomationJobProgress", _ => RefreshJobsAsync());

        foreach (var name in ReloadEvents)
        {
            _hubConnection.On<object>(name, _ => InvokeAsync(async () =>
            {
                await ReloadAsync();
                StateHasChanged();
            }));
        }

        try
        {
            await _hubConnection.StartAsync();
        }
        catch (Exception ex)
        {
            LogService.LogWarning("Live updates are unavailable on the People page: {Message}", ex.Message);
        }
    }

    private Task RefreshJobsAsync() => InvokeAsync(async () =>
    {
        if (DateTime.UtcNow - _lastJobRefresh < TimeSpan.FromSeconds(1))
            return;

        _lastJobRefresh = DateTime.UtcNow;
        Jobs = await AutomationService.GetPeopleJobsAsync();
        StateHasChanged();
    });

    public async ValueTask DisposeAsync()
    {
        if (_hubConnection is not null)
            await _hubConnection.DisposeAsync();

        Dispose();
    }
}
