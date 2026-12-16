using Android.Content;
using Android.Provider;
using Android.Widget;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Import.Services;
using Insgram_Manager.Interfaces;

namespace InsgramApp;

/// <summary>
/// Adds an Instagram export that another app hands over: Share or Open with › Insgram Manager
/// from Google Drive, OneDrive, WhatsApp, the browser's downloads or the file manager.
/// The file does not have to be on the phone where the app looks by itself.
/// </summary>
public static class SharedExport
{
    public static void Receive(Context context, Intent? intent)
    {
        var uris = Read(intent);
        if (uris.Count == 0)
            return;

        // The same intent comes back when Android recreates the screen. Add the file only once.
        intent!.SetAction(null);
        Toast.MakeText(context, "Adding your Instagram file...", ToastLength.Long)?.Show();
        _ = Task.Run(() => ImportAsync(context.ApplicationContext!, uris));
    }

    private static List<Android.Net.Uri> Read(Intent? intent)
    {
        var list = new List<Android.Net.Uri>();
        switch (intent?.Action)
        {
            case Intent.ActionView when intent.Data is { } data:
                list.Add(data);
                break;
            case Intent.ActionSend when intent.GetParcelableExtra(Intent.ExtraStream) is Android.Net.Uri one:
                list.Add(one);
                break;
            case Intent.ActionSendMultiple when intent.GetParcelableArrayListExtra(Intent.ExtraStream) is { } many:
                list.AddRange(many.OfType<Android.Net.Uri>());
                break;
        }

        return list;
    }

    private static async Task ImportAsync(Context context, List<Android.Net.Uri> uris)
    {
        var copies = new List<(string Name, string Path)>();
        string message;
        try
        {
            foreach (var uri in uris)
                copies.Add(await CopyAsync(context, uri));

            // Files from inside an opened export go into one ZIP, like the ones Instagram makes.
            var loose = copies.Where(c => !c.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
            if (loose.Count > 0 && await ExportPacker.PackFilesAsync(loose.Select(c => (c.Name, (Stream)File.OpenRead(c.Path)))) is { } packed)
                copies.Add(($"instagram-files-{DateTime.Now:yyyy-MM-dd-HHmm}.zip", packed));

            var main = copies.FindIndex(c => c.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && ExportPacker.HasLists(c.Path));
            if (main < 0)
            {
                message = "This file has no followers or following. Share the Instagram ZIP file (or the part with the folder \"connections\").";
            }
            else
            {
                await using var scope = IPlatformApplication.Current!.Services.CreateAsyncScope();
                await using var stream = File.OpenRead(copies[main].Path);
                var result = await scope.ServiceProvider.GetRequiredService<IImportService>().ImportAsync(new ImportRequest
                {
                    FileName = copies[main].Name,
                    FileStream = stream,
                    Format = ImportFormat.Html,
                    OtherParts = [.. copies.Where((c, i) => i != main && c.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).Select(c => c.Path)]
                });

                message = result.Success ? "Your Instagram file was added." : $"The file could not be added: {string.Join(" ", result.Errors)}";
            }
        }
        catch (Exception ex)
        {
            message = $"The file could not be added: {ex.Message}";
        }
        finally
        {
            foreach (var copy in copies)
                File.Delete(copy.Path);
        }

        MainThread.BeginInvokeOnMainThread(() => Toast.MakeText(context, message, ToastLength.Long)?.Show());
    }

    private static async Task<(string Name, string Path)> CopyAsync(Context context, Android.Net.Uri uri)
    {
        var name = NameOf(context, uri) ?? $"instagram-shared-{DateTime.Now:yyyy-MM-dd-HHmm}.zip";
        var path = Path.Combine(context.CacheDir!.AbsolutePath, $"shared_{Guid.NewGuid():N}");

        await using var source = context.ContentResolver!.OpenInputStream(uri) ?? throw new IOException("The other app did not give the file.");
        await using var target = File.Create(path);
        await source.CopyToAsync(target);
        return (name, path);
    }

    private static string? NameOf(Context context, Android.Net.Uri uri)
    {
        using var cursor = context.ContentResolver!.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
        return cursor is not null && cursor.MoveToFirst() ? cursor.GetString(0) : uri.LastPathSegment;
    }
}
