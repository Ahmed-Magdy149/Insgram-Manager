using Insgram_Manager.Interfaces;

namespace InsgramApp;

public sealed class PhonePlatform : IAppPlatform
{
    public bool UsesInstagramApp => true;

    // Google Drive belongs to the automatic backup, which only the computer has.
    public string DriveRedirectUri => string.Empty;

    public Task OpenDriveConsentAsync(string url) => Task.CompletedTask;

    /// <summary>A phone has no simple download, so the user chooses where the file goes.</summary>
    public async Task SaveFileAsync(string fileName, string contentType, byte[] content)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, fileName);
        await File.WriteAllBytesAsync(path, content);
        await MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareFileRequest(fileName, new ShareFile(path, contentType))));
    }
}
