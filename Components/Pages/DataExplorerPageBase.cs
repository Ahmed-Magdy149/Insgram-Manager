using System.Text;
using Insgram_Manager.Components.Shared;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using AntDesign;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.SignalR.Client;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Filter options for the Status column in the Data Explorer table.
/// </summary>
public enum StatusFilterType
{
    All = 0,
    Pending = 1,
    Cancelled = 2
}

/// <summary>
/// Code-behind for the Data Explorer page.
/// Provides browsing, search, sorting, pagination, column selection, and CSV export for imported relationship data.
/// </summary>
public class DataExplorerPageBase : BaseComponent
{
    private static readonly string[] ReloadEvents = ["ImportCompleted", "AutomationJobCompleted", "AutomationJobPaused", "AutomationJobCancelled"];

    [Inject]
    private IDbContextFactory<Data.ApplicationDbContext> DbContextFactory { get; set; } = default!;

    [Inject]
    private IJSRuntime JSRuntime { get; set; } = default!;

    [Inject]
    private IAutomationService AutomationService { get; set; } = default!;

    protected List<InstagramRelationship> FilteredItems { get; set; } = [];

    protected string SearchTerm { get; set; } = string.Empty;
    protected RelationshipType SelectedType { get; set; } = RelationshipType.Followers;
    protected StatusFilterType SelectedStatusFilter { get; set; } = StatusFilterType.All;
    protected List<InstagramRelationship> SelectedRows { get; set; } = [];

    protected int PageIndex { get; set; } = 1;
    protected int PageSize { get; set; } = 10;
    protected int TotalCount { get; set; }
    protected bool IsLoading { get; set; }
    protected bool ShowUsername { get; set; } = true;
    protected bool ShowFullName { get; set; } = true;
    protected bool ShowProfileUrl { get; set; } = true;
    protected bool ShowType { get; set; } = false;
    protected bool ShowImportedAt { get; set; } = true;
    protected bool ShowFollowDate { get; set; } = true;
    protected bool ShowStatus { get; set; } = true;

    private string? _lastSearchTerm;
    private HubConnection? _hubConnection;

    protected override async Task OnInitializedAsync()
    {
        await LoadDataAsync();
        await SetupSignalRConnectionAsync();
    }

    private async Task SetupSignalRConnectionAsync()
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(NavigationManager.ToAbsoluteUri("/hubs/notifications"))
            .WithAutomaticReconnect()
            .Build();

        foreach (var name in ReloadEvents)
        {
            _hubConnection.On<object>(name, _ => InvokeAsync(async () =>
            {
                await LoadDataAsync();
                StateHasChanged();
            }));
        }

        try
        {
            await _hubConnection.StartAsync();
        }
        catch (Exception ex)
        {
            LogService.LogWarning("Failed to connect to SignalR hub for data explorer: {Message}", ex.Message);
        }
    }

    protected bool IsInstagramSideActionSupported => SelectedType == RelationshipType.PendingRequests;

    protected async Task LoadDataAsync()
    {
        IsLoading = true;
        try
        {
            await using var context = await DbContextFactory.CreateDbContextAsync();

            var query = context.InstagramRelationships
                .AsNoTracking()
                .Where(r => r.RelationshipType == SelectedType);

            if (SelectedStatusFilter == StatusFilterType.Pending)
                query = query.Where(r => !r.IsCancelled);
            else if (SelectedStatusFilter == StatusFilterType.Cancelled)
                query = query.Where(r => r.IsCancelled);

            if (!string.IsNullOrWhiteSpace(SearchTerm))
            {
                var term = SearchTerm.Trim().ToLowerInvariant();
                query = query.Where(r =>
                    r.Username.ToLower().Contains(term) ||
                    (r.FullName != null && r.FullName.ToLower().Contains(term)));
            }

            TotalCount = await query.CountAsync();

            FilteredItems = await query
                .OrderByDescending(r => r.CreatedAt)
                .Skip((PageIndex - 1) * PageSize)
                .Take(PageSize)
                .ToListAsync();
        }
        finally
        {
            IsLoading = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_hubConnection is not null)
            {
                try
                {
                    _hubConnection.DisposeAsync().AsTask().Wait();
                }
                catch { }
            }
        }

        base.Dispose(disposing);
    }

    protected async Task OnSearch()
    {
        if (_lastSearchTerm == SearchTerm)
            return;

        _lastSearchTerm = SearchTerm;
        PageIndex = 1;
        await LoadDataAsync();
        StateHasChanged();
    }

    protected async Task OnStatusFilterChanged(StatusFilterType filter)
    {
        SelectedStatusFilter = filter;
        PageIndex = 1;
        await LoadDataAsync();
        StateHasChanged();
    }

    protected async Task OnTypeTabChanged(string key)
    {
        if (int.TryParse(key, out var value) && Enum.IsDefined(typeof(RelationshipType), value))
        {
            SelectedType = (RelationshipType)value;
            PageIndex = 1;
            await LoadDataAsync();
            StateHasChanged();
        }
    }

    protected async Task OnTableChange(AntDesign.TableModels.QueryModel<InstagramRelationship> query)
    {
        PageIndex = query.PageIndex;
        PageSize = query.PageSize;
        await LoadDataAsync();
    }

    protected void OnSelectedRowsChanged(IEnumerable<InstagramRelationship> selectedRows)
    {
        SelectedRows = selectedRows.DistinctBy(r => r.Id).ToList();
    }

    protected Task CancelSelectedAsync() => StartCancelJobAsync([.. SelectedRows.Select(r => r.Username)]);

    protected Task CancelRowAsync(InstagramRelationship item) => StartCancelJobAsync([item.Username]);

    protected async Task CancelAllAsync()
    {
        await using var context = await DbContextFactory.CreateDbContextAsync();
        await StartCancelJobAsync(await context.InstagramRelationships
            .Where(r => r.RelationshipType == RelationshipType.PendingRequests && !r.IsCancelled)
            .Select(r => r.Username)
            .ToListAsync());
    }

    /// <summary>Cancels through a background job, like the People page, so both follow the same daily limit.</summary>
    private async Task StartCancelJobAsync(IReadOnlyList<string> usernames)
    {
        if (usernames.Count == 0)
        {
            MessageService.Info("There are no requests to cancel.");
            return;
        }

        if (!await DialogService.ConfirmAsync(
                $"Cancel {usernames.Count:N0} requests?",
                "This changes your Instagram account and cannot be undone from here. The job does up to your daily limit, then continues by itself the next day while the app is open.",
                "Start", "Back"))
            return;

        try
        {
            await AutomationService.EnqueuePeopleJobAsync(AutomationType.CancelPendingRequests, usernames);
            SelectedRows = [];
        }
        catch (InvalidOperationException ex)
        {
            MessageService.Warning(ex.Message);
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Could not start the job.", ex);
        }
    }

    protected string GetTagColor(RelationshipType type)
    {
        return type switch
        {
            RelationshipType.Followers => "blue",
            RelationshipType.Following => "green",
            RelationshipType.PendingRequests => "orange",
            RelationshipType.Blocked => "red",
            RelationshipType.RecentFollowRequests => "purple",
            RelationshipType.RemovedSuggestions => "default",
            RelationshipType.RecentlyUnfollowed => "volcano",
            RelationshipType.CloseFriends => "cyan",
            RelationshipType.Favorites => "gold",
            _ => "default"
        };
    }

    protected async Task ExportCsvAsync()
    {
        await using var context = await DbContextFactory.CreateDbContextAsync();

        var query = context.InstagramRelationships
            .AsNoTracking()
            .Where(r => r.RelationshipType == SelectedType);

        if (!string.IsNullOrWhiteSpace(SearchTerm))
        {
            var term = SearchTerm.Trim().ToLowerInvariant();
            query = query.Where(r =>
                r.Username.ToLower().Contains(term) ||
                (r.FullName != null && r.FullName.ToLower().Contains(term)));
        }

        var exportItems = await query
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        var builder = new StringBuilder();
        var headers = new List<string>();

        if (ShowUsername) headers.Add("Username");
        if (ShowFullName) headers.Add("Full Name");
        if (ShowProfileUrl) headers.Add("Profile URL");
        if (ShowType) headers.Add("Type");
        if (ShowImportedAt) headers.Add("Imported At");

        builder.AppendLine(string.Join(",", headers.Select(EscapeCsv)));

        foreach (var item in exportItems)
        {
            var fields = new List<string>();

            if (ShowUsername) fields.Add(EscapeCsv(item.Username));
            if (ShowFullName) fields.Add(EscapeCsv(item.FullName ?? string.Empty));
            if (ShowProfileUrl) fields.Add(EscapeCsv(item.ProfileUrl ?? string.Empty));
            if (ShowType) fields.Add(EscapeCsv(item.RelationshipType.ToString()));
            if (ShowImportedAt) fields.Add(EscapeCsv(item.CreatedAt.ToString("yyyy-MM-dd HH:mm")));

            builder.AppendLine(string.Join(",", fields));
        }

        var csv = builder.ToString();
        var fileName = $"insgram-data-explorer-{DateTime.UtcNow:yyyyMMddHHmmss}.csv";
        await DownloadCsvAsync(fileName, csv);
    }

    private async Task DownloadCsvAsync(string fileName, string csvContent)
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csvContent)).ToArray();
        var base64 = Convert.ToBase64String(bytes);
        await JSRuntime.InvokeVoidAsync("downloadFileFromStream", fileName, $"data:text/csv;charset=utf-8;base64,{base64}");
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }
}
