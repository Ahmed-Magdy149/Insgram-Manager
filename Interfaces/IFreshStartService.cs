namespace Insgram_Manager.Interfaces;

/// <summary>
/// Empties the app for a new login, so nothing from the previous login is mixed with the new backup.
/// The old data is moved to a folder on this computer, not destroyed.
/// </summary>
public interface IFreshStartService
{
    Task StartFreshAsync(CancellationToken cancellationToken = default);
}
