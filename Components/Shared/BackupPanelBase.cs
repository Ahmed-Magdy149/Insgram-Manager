using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;

namespace Insgram_Manager.Components.Shared;

/// <summary>
/// Code-behind for the backup panel: one window with every export choice, and the progress of recent backups.
/// </summary>
public class BackupPanelBase : BaseComponent, IAsyncDisposable
{
    [Inject] private IBackupService BackupService { get; set; } = default!;
    [Inject] private IGoogleDriveService GoogleDriveService { get; set; } = default!;
    [Inject] private IInstagramLoginService LoginService { get; set; } = default!;
    [Inject] private IPendingActionService PendingActionService { get; set; } = default!;

    protected static readonly (BackupDateRange Range, string Label)[] DateRanges =
    [
        .. new[]
        {
            BackupDateRange.AllTime, BackupDateRange.LastWeek, BackupDateRange.LastMonth, BackupDateRange.LastThreeMonths,
            BackupDateRange.LastSixMonths, BackupDateRange.LastYear, BackupDateRange.LastThreeYears
        }.Select(r => (r, InstagramExportActions.GetLabel(r)))
    ];

    private HubConnection? _hubConnection;

    protected IReadOnlyList<BackupRequest> Requests { get; private set; } = [];
    protected IReadOnlyList<InstagramAuthSessionDto> Accounts { get; private set; } = [];
    protected BackupOptions Options { get; private set; } = new();

    protected bool ShowDialog { get; private set; }
    protected bool IsStarting { get; private set; }
    protected bool IsDriveConfigured { get; private set; }
    protected bool IsDriveConnected { get; private set; }
    protected bool ShowDriveSetup { get; set; }
    protected string ClientId { get; set; } = string.Empty;
    protected string ClientSecret { get; set; } = string.Empty;

    /// <summary>The address to register in Google Cloud. It must match exactly.</summary>
    protected string RedirectUri => NavigationManager.ToAbsoluteUri("google-drive/callback").ToString();

    protected bool IsOnComputer => new Uri(NavigationManager.Uri).IsLoopback;

    protected bool CanStart =>
        !IsStarting && Options.AccountKey.Length > 0 && (Options.Destination == BackupDestination.Device || IsDriveConnected);

    protected override async Task OnInitializedAsync()
    {
        Requests = await BackupService.GetRecentAsync();
        await LoadAccountsAsync();
        await ConnectAsync();

        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(NavigationManager.Uri).Query);
        if (query.TryGetValue("drive", out var drive))
        {
            // Back from Google's permission page: continue where the user left.
            await OpenAsync();
            Options.Destination = BackupDestination.GoogleDrive;

            if (drive != "connected")
                MessageService.Error("Google Drive was not connected. Try again and allow access to see your Drive files.");
        }
        else if (query.ContainsKey("backup") && Accounts.Count > 0)
        {
            await OpenAsync();
        }
    }

    /// <summary>Opens the choices, or the login page first. Login brings the user back here with the choices open.</summary>
    protected async Task BeginAsync()
    {
        await LoadAccountsAsync();
        if (Accounts.Count > 0)
        {
            await OpenAsync();
            return;
        }

        PendingActionService.Queue(new PendingAction { ActionName = "Backup", ReturnUrl = "/import?backup=open" });
        NavigationManager.NavigateTo("login");
    }

    private async Task LoadAccountsAsync() =>
        Accounts = [.. (await LoginService.GetSessionsAsync()).Where(a => a.IsLoggedIn)];

    protected async Task OpenAsync()
    {
        try
        {
            await LoadAccountsAsync();
            Options = new BackupOptions { AccountKey = Accounts.Count > 0 ? Accounts[0].AccountKey : string.Empty };
            await ReloadDriveAsync();
            ShowDialog = true;
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Could not open the backup window.", ex);
        }
    }

    protected void Close() => ShowDialog = false;

    protected async Task StartAsync()
    {
        IsStarting = true;
        try
        {
            await BackupService.StartAsync(Options);
            ShowDialog = false;
            Requests = await BackupService.GetRecentAsync();
        }
        catch (InvalidOperationException ex)
        {
            MessageService.Warning(ex.Message);
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Could not start the backup.", ex);
        }
        finally
        {
            IsStarting = false;
        }
    }

    protected Task ContinueAsync(BackupRequest request) => ChangeAsync(BackupService.ContinueAsync(request.Id));

    protected Task MarkRequestedAsync(BackupRequest request) => ChangeAsync(BackupService.MarkRequestedAsync(request.Id));

    protected Task CancelAsync(BackupRequest request) => ChangeAsync(BackupService.CancelAsync(request.Id));

    private async Task ChangeAsync(Task change)
    {
        await change;
        Requests = await BackupService.GetRecentAsync();
    }

    protected async Task SaveDriveClientAsync()
    {
        try
        {
            await GoogleDriveService.SaveClientAsync(ClientId, ClientSecret);
            ClientSecret = string.Empty;
            ShowDriveSetup = false;
            await ReloadDriveAsync();
        }
        catch (ArgumentException ex)
        {
            MessageService.Warning(ex.Message);
        }
    }

    protected async Task ConnectDriveAsync() =>
        NavigationManager.NavigateTo(await GoogleDriveService.CreateConsentUrlAsync(RedirectUri), forceLoad: true);

    protected async Task DisconnectDriveAsync()
    {
        await GoogleDriveService.DisconnectAsync();
        await ReloadDriveAsync();
    }

    private async Task ReloadDriveAsync()
    {
        IsDriveConfigured = await GoogleDriveService.IsConfiguredAsync();
        IsDriveConnected = IsDriveConfigured && await GoogleDriveService.IsConnectedAsync();
    }

    protected static string GetRangeLabel(BackupDateRange range) => InstagramExportActions.GetLabel(range);

    protected static string GetStatusLabel(BackupStatus status) => status switch
    {
        BackupStatus.Queued => "Starting",
        BackupStatus.Requesting => "Asking Instagram",
        BackupStatus.Waiting => "Being prepared",
        BackupStatus.Importing => "Importing",
        BackupStatus.NeedsAttention => "Needs you",
        _ => status.ToString()
    };

    protected static string GetStatusColor(BackupStatus status) => status switch
    {
        BackupStatus.Done => "green",
        BackupStatus.NeedsAttention => "orange",
        BackupStatus.Cancelled => "default",
        _ => "blue"
    };

    private async Task ConnectAsync()
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(LocalAddress.Hub)
            .WithAutomaticReconnect()
            .Build();

        _hubConnection.On<object>("BackupChanged", _ => InvokeAsync(async () =>
        {
            Requests = await BackupService.GetRecentAsync();
            StateHasChanged();
        }));

        try
        {
            await _hubConnection.StartAsync();
        }
        catch (Exception ex)
        {
            LogService.LogWarning("Live backup progress is unavailable: {Message}", ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_hubConnection is not null)
            await _hubConnection.DisposeAsync();

        Dispose();
    }
}
