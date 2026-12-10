namespace Insgram_Manager.Infrastructure;

/// <summary>
/// Makes sure that one copy of the app works at a time. The website and the desktop app use the same database
/// and the same Instagram account, so two copies would do the same work twice.
/// </summary>
public static class AppInstance
{
    public const string AlreadyOpen = "The app is already open, as the website or as the desktop app. Close that one first.";

    private static FileStream? _hold;

    /// <summary>Waits a moment for a copy that is closing. Returns false when another copy stays open.</summary>
    public static async Task<bool> TryTakeAsync()
    {
        Directory.CreateDirectory(AppDataFolder.Root);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                // Windows lets go of the file by itself when the app ends, also after a crash.
                _hold = new FileStream(Path.Combine(AppDataFolder.Root, "app.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException)
            {
                await Task.Delay(250);
            }
        }

        return false;
    }

    public static void Release() => _hold?.Dispose();
}
