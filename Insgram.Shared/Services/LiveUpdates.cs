using System.Collections.Concurrent;
using System.Text.Json;

namespace Insgram_Manager.Services;

/// <summary>
/// Tells the open pages about imports, jobs and backups while they run.
/// It works inside the app, so it needs no server and is the same on the website, the computer and the phone.
/// </summary>
public sealed class LiveUpdates(ILogger<LiveUpdates> logger)
{
    private readonly ConcurrentDictionary<Guid, (string Name, Func<JsonElement, Task> Handle)> _listeners = new();

    /// <summary>Calls <paramref name="handle"/> for every update with this name until the result is disposed.</summary>
    public IDisposable On(string name, Func<JsonElement, Task> handle)
    {
        var id = Guid.NewGuid();
        _listeners[id] = (name, handle);
        return new Listener(() => _listeners.TryRemove(id, out _));
    }

    public Task SendAsync(string name, object payload)
    {
        var data = JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web);
        foreach (var listener in _listeners.Values.Where(l => l.Name == name))
            _ = DeliverAsync(listener.Handle, data);

        return Task.CompletedTask;
    }

    // A slow or broken page must not hold up the job that reports its progress.
    private async Task DeliverAsync(Func<JsonElement, Task> handle, JsonElement data)
    {
        try
        {
            await handle(data);
        }
        catch (ObjectDisposedException)
        {
            // The page closed in the meantime.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "A page could not show an update");
        }
    }

    private sealed class Listener(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }
}
