using Insgram_Manager.Components.Shared;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Pages;

/// <summary>Code-behind for "Use on my phone": turns phones on, shows the address and the code, and lists the connected phones.</summary>
public class PhonePageBase : BaseComponent
{
    [Inject]
    protected IPhoneAccess Phones { get; set; } = default!;

    protected IReadOnlyList<string> Addresses { get; private set; } = [];

    protected static int Port => PhoneAccess.Port;

    protected override void OnInitialized()
    {
        Phones.Changed += Refresh;
        Addresses = Phones.GetAddresses();
    }

    protected Task SetEnabledAsync(bool isEnabled) => Phones.SetEnabledAsync(isEnabled);

    private void Refresh() => InvokeAsync(StateHasChanged);

    protected override void Dispose(bool disposing)
    {
        Phones.Changed -= Refresh;
        base.Dispose(disposing);
    }
}
