using System.Text.Json;
using Insgram_Manager.Components.Shared;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Infrastructure;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.SignalR.Client;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for "Get my data": adds a file, follows every running import (also the automatic ones),
/// and shows what the newest file brought.
/// </summary>
public class ImportPageBase : DataOverviewComponentBase, IAsyncDisposable
{
    private const long MaxUploadSizeBytes = 4L * 1024L * 1024L * 1024L;

    // Copying the file to the app takes the first part of the bar; reading it takes the rest.
    private const int UploadShare = 60;

    [Inject]
    private IImportService ImportService { get; set; } = default!;

    protected bool IsImporting { get; private set; }
    protected bool AllowLargeRemovals { get; set; }
    protected string? FileName { get; private set; }
    protected string? ErrorMessage { get; private set; }
    protected int ProgressPercent { get; private set; }
    protected string ProgressText { get; private set; } = string.Empty;

    private HubConnection? _hubConnection;

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        await ConnectAsync();
    }

    protected async Task HandleFileChange(InputFileChangeEventArgs e)
    {
        if (IsImporting)
            return;

        ErrorMessage = null;
        var file = e.File;
        if (!string.Equals(Path.GetExtension(file.Name), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "This is not a ZIP file. Add the file exactly as Instagram gave it to you, without opening it first.";
            return;
        }

        if (file.Size > MaxUploadSizeBytes)
        {
            ErrorMessage = "The file is larger than 4 GB. Put it in your Downloads folder and the app will add it by itself.";
            return;
        }

        Show(file.Name, "Copying the file...", 0);
        try
        {
            await using var source = file.OpenReadStream(MaxUploadSizeBytes);
            await using var stream = new ProgressStream(source, read => _ = InvokeAsync(() => ShowUpload(read, file.Size)));

            var result = await ImportService.ImportAsync(new ImportRequest
            {
                FileName = file.Name,
                FileStream = stream,
                Format = ImportFormat.Html,
                AllowLargeRemovals = AllowLargeRemovals
            });

            // Warnings of a finished import are shown with its summary.
            if (!result.Success && Overview?.LastImport?.FileName != file.Name)
                ErrorMessage = string.Join(" ", result.Errors);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"The file could not be added: {ex.Message}";
            LogService.LogError("Import failed", ex);
        }
        finally
        {
            IsImporting = false;
        }
    }

    private void Show(string? fileName, string text, int percent)
    {
        IsImporting = true;
        FileName = fileName ?? FileName;
        ProgressText = text;
        ProgressPercent = percent;
    }

    private void ShowUpload(long read, long total)
    {
        var percent = (int)(read * UploadShare / Math.Max(1, total));
        if (!IsImporting || percent <= ProgressPercent)
            return;

        ProgressPercent = percent;
        StateHasChanged();
    }

    private async Task ConnectAsync()
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(NavigationManager.ToAbsoluteUri("/hubs/notifications"))
            .WithAutomaticReconnect()
            .Build();

        On("ImportStarted", data =>
        {
            if (!IsImporting)
                Show(Read(data, "fileName"), "Copying the file...", 0);
        });
        On("ImportProgress", data =>
        {
            if (Read(data, "status") == nameof(ImportSessionStatus.BuildingLibrary))
                Show(null, "Reading your media and history...", UploadShare + 5);
            else
                Show(null, "Reading your lists...", Math.Clamp(ProgressPercent + 3, UploadShare + 10, 95));
        });
        On("ImportCompleted", _ => IsImporting = false);
        On("ImportFailed", data =>
        {
            IsImporting = false;
            ErrorMessage = $"The file could not be added: {Read(data, "error")}";
        });

        try
        {
            await _hubConnection.StartAsync();
        }
        catch (Exception ex)
        {
            LogService.LogWarning("Live import progress is unavailable: {Message}", ex.Message);
        }
    }

    private void On(string name, Action<JsonElement> handle) =>
        _hubConnection!.On<JsonElement>(name, data => InvokeAsync(() =>
        {
            handle(data);
            StateHasChanged();
        }));

    private static string? Read(JsonElement data, string property) =>
        data.TryGetProperty(property, out var value) ? value.ToString() : null;

    public async ValueTask DisposeAsync()
    {
        if (_hubConnection is not null)
            await _hubConnection.DisposeAsync();

        Dispose();
    }
}
