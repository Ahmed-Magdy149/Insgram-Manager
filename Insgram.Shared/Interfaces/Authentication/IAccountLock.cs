namespace Insgram_Manager.Interfaces.Authentication;

/// <summary>
/// After the user logs out, every page except the login page stays closed until someone logs in again.
/// The next login then starts with an empty app. Someone who never logged in can still use an imported file.
/// </summary>
public interface IAccountLock
{
    event Action? Changed;

    Task<bool> IsLockedAsync();

    Task SetAsync(bool isLocked);
}
