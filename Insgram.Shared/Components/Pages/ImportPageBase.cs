using System.Text.Json;
using Insgram_Manager.Components.Shared;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Import.Services;
using Insgram_Manager.Infrastructure;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for "Get my data": adds a file, follows every running import (also the automatic ones),
/// and shows what the newest file brought.
/// </summary>
public class ImportPageBase : DataOverviewComponentBase
{
    private const long MaxUploadSizeBytes = 4L * 1024L * 1024L * 1024L;

    // Copying the file to the app takes the first part of the bar; reading it takes the rest.
    private const int UploadShare = 60;

    // An opened export has a few hundred files. Only the lists are needed.
    private const int MaxPickedFiles = 2000;

    [Inject]
    private IImportService ImportService { get; set; } = default!;

    protected bool IsImporting { get; private set; }
    protected bool AllowLargeRemovals { get; set; }
    protected string? FileName { get; private set; }
    protected string? ErrorMessage { get; private set; }
    protected int ProgressPercent { get; private set; }
    protected string ProgressText { get; private set; } = string.Empty;

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        ListenForUpdates();
    }

    protected async Task HandleFileChange(InputFileChangeEventArgs e)
    {
        if (IsImporting)
            return;

        ErrorMessage = null;
        var files = e.GetMultipleFiles(MaxPickedFiles);
        if (files.Any(f => f.Size > MaxUploadSizeBytes))
        {
            ErrorMessage = "The file is larger than 4 GB. Put it in your Downloads folder and the app will add it by itself.";
            return;
        }

        var zips = files.Where(f => IsZip(f.Name)).ToList();
        var temp = new List<string>();
        Show(files.Count == 1 ? files[0].Name : $"{files.Count} files", "Copying the file...", 0);
        try
        {
            if (zips.Count == 1 && files.Count == 1)
            {
                var file = zips[0];
                await using var source = file.OpenReadStream(MaxUploadSizeBytes);
                await using var stream = new ProgressStream(source, read => _ = InvokeAsync(() => ShowUpload(read, file.Size)));
                await ImportAsync(file.Name, stream);
                return;
            }

            // Instagram splits a large export into several ZIP files. Only one of them has the lists.
            if (zips.Count > 1)
            {
                foreach (var zip in zips)
                {
                    var path = Path.Combine(Path.GetTempPath(), $"InsgramManager_Part_{Guid.NewGuid():N}.zip");
                    await using (var target = File.Create(path))
                    await using (var source = zip.OpenReadStream(MaxUploadSizeBytes))
                        await source.CopyToAsync(target);
                    temp.Add(path);
                }

                var main = temp.FindIndex(ExportPacker.HasLists);
                if (main < 0)
                {
                    ErrorMessage = "None of these ZIP files has your followers or following. Add the part that has the folder \"connections\".";
                    return;
                }

                await using var stream = File.OpenRead(temp[main]);
                await ImportAsync(zips[main].Name, stream, [.. temp.Where((_, i) => i != main)]);
                return;
            }

            // The user opened the export and picked the files inside it.
            var packed = await ExportPacker.PackFilesAsync(Open(files.Where(f => !IsZip(f.Name))));
            if (packed is null)
            {
                ErrorMessage = "None of these files is a list of followers or following. Pick the files from the folder " +
                               "\"connections\" › \"followers_and_following\", or add the whole ZIP file.";
                return;
            }

            temp.Add(packed);
            await using (var stream = File.OpenRead(packed))
                await ImportAsync($"instagram-files-{DateTime.Now:yyyy-MM-dd-HHmm}.zip", stream);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"The file could not be added: {ex.Message}";
            LogService.LogError("Import failed", ex);
        }
        finally
        {
            IsImporting = false;
            foreach (var path in temp)
                File.Delete(path);
        }
    }

    private async Task ImportAsync(string fileName, Stream stream, IReadOnlyList<string>? otherParts = null)
    {
        var result = await ImportService.ImportAsync(new ImportRequest
        {
            FileName = fileName,
            FileStream = stream,
            Format = ImportFormat.Html,
            AllowLargeRemovals = AllowLargeRemovals,
            OtherParts = otherParts ?? []
        });

        // Warnings of a finished import are shown with its summary.
        if (!result.Success && Overview?.LastImport?.FileName != fileName)
            ErrorMessage = string.Join(" ", result.Errors);
    }

    private static IEnumerable<(string, Stream)> Open(IEnumerable<IBrowserFile> files)
    {
        foreach (var file in files)
            yield return (file.Name, file.OpenReadStream(MaxUploadSizeBytes));
    }

    private static bool IsZip(string name) =>
        string.Equals(Path.GetExtension(name), ".zip", StringComparison.OrdinalIgnoreCase);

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

    private void ListenForUpdates()
    {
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
    }

    private void On(string name, Action<JsonElement> handle) =>
        Listen(name, data => InvokeAsync(() =>
        {
            handle(data);
            StateHasChanged();
        }));

    private static string? Read(JsonElement data, string property) =>
        data.TryGetProperty(property, out var value) ? value.ToString() : null;
}
