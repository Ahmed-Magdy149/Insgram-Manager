using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;

namespace Insgram_Manager.Services.Authentication;

/// <inheritdoc cref="IAccountLock"/>
public sealed class AccountLock(ISettingsService settings) : IAccountLock
{
    private const string SettingKey = "Account.IsLoggedOut";

    private bool? _isLocked;

    public event Action? Changed;

    public async Task<bool> IsLockedAsync() =>
        _isLocked ??= await settings.GetAsync<bool>(SettingKey) is { Success: true, Data: true };

    public async Task SetAsync(bool isLocked)
    {
        if (await IsLockedAsync() == isLocked)
            return;

        await settings.SetAsync(SettingKey, isLocked);
        _isLocked = isLocked;
        Changed?.Invoke();
    }
}
