using System.Diagnostics;
using System.Net.NetworkInformation;

namespace InsgramApp;

/// <summary>
/// Runs the website that comes with the desktop app. A copy that already runs, for example from Visual Studio, is used instead,
/// because two copies would work on the same Instagram account at the same time.
/// </summary>
public static class DesktopServer
{
    public const string Address = "http://localhost:5194";

    private const string AppName = "Insgram Manager";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>Returns null when the app is ready, otherwise what to tell the user.</summary>
    public static async Task<string?> StartAsync()
    {
        switch (await GetRunningAppAsync())
        {
            case AppName:
                return null;
            case not null:
                return "An older copy of the app, or another program, is using the same address. Close it, then press Open.";
        }

        var folder = Path.Combine(AppContext.BaseDirectory, "server");
        var program = Path.Combine(folder, "Insgram_Manager.exe");
        if (!File.Exists(program))
            return "The \"server\" folder is missing next to this app. Copy the whole folder, not only the program.";

        // The server watches this process and closes with it, also after a crash.
        using var server = Process.Start(new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            CreateNoWindow = true,
            UseShellExecute = false,
            ArgumentList = { "--urls", Address, "--parent", Environment.ProcessId.ToString() }
        })!;

        for (var waited = Stopwatch.StartNew(); waited.Elapsed < TimeSpan.FromSeconds(90);)
        {
            if (await GetRunningAppAsync() == AppName)
                return null;

            if (server.HasExited)
                return "The app could not start. The reason is in the \"server\\logs\" folder.";

            await Task.Delay(300);
        }

        // Otherwise the next try would start a second copy next to this one.
        server.Kill(entireProcessTree: true);
        return "The app takes too long to start. Press Open to try again.";
    }

    /// <summary>The name of what answers at the address, or null when nothing does.</summary>
    private static async Task<string?> GetRunningAppAsync()
    {
        // Windows takes seconds to refuse a connection to a closed port, so the list of open ports is checked first.
        if (!IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == new Uri(Address).Port))
            return null;

        try
        {
            using var response = await Http.GetAsync(Address + "/app-info");
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : string.Empty;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return string.Empty;
        }
    }
}
