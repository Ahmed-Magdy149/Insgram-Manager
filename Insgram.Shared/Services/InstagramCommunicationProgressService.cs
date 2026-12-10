using Insgram_Manager.Interfaces;

namespace Insgram_Manager.Services;

/// <summary>
/// Live updates for Instagram communication updates.
/// </summary>
public sealed class InstagramCommunicationProgressService : IInstagramCommunicationProgressService
{
    private readonly LiveUpdates _updates;

    public InstagramCommunicationProgressService(LiveUpdates updates)
    {
        _updates = updates;
    }

    public Task NotifyCommunicationChangedAsync(string accountKey, string reason)
    {
        return _updates.SendAsync("InstagramCommunicationChanged", new
        {
            accountKey,
            reason,
            timestamp = DateTime.UtcNow
        });
    }
}
