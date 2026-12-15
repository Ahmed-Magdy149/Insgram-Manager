using Insgram_Manager.Components.Shared;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for the phone's login page. The phone logs in once on Instagram's own page inside the app,
/// and jobs then run inside the app without opening Instagram.
/// </summary>
public class InstagramAppPageBase : BaseComponent
{
    private IInstagramApp? _instagram;

    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    [Inject]
    private IInstagramLoginService LoginService { get; set; } = default!;

    protected bool IsLoggedIn { get; private set; }

    protected bool IsBusy { get; private set; }

    /// <summary>The Instagram name of the account, when Instagram told it.</summary>
    protected string? Username { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        _instagram = Services.GetService<IInstagramApp>();
        if (_instagram is null)
        {
            NavigationManager.NavigateTo("login");
            return;
        }

        await ReadAsync();
    }

    protected async Task LogInAsync()
    {
        IsBusy = true;
        try
        {
            if (await _instagram!.LogInAsync())
                MessageService.Success("You are logged in. Jobs now run inside the app.");
        }
        finally
        {
            IsBusy = false;
            await ReadAsync();
        }
    }

    protected async Task LogOutAsync()
    {
        IsBusy = true;
        try
        {
            await _instagram!.LogOutAsync();
        }
        finally
        {
            IsBusy = false;
            await ReadAsync();
        }
    }

    private async Task ReadAsync()
    {
        IsLoggedIn = _instagram!.IsLoggedIn;
        var name = (await LoginService.GetSessionsAsync()).FirstOrDefault()?.Username;
        Username = IsLoggedIn && name is { Length: > 0 } && name != "phone" ? name : null;
    }
}
