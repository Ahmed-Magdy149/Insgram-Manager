using Insgram_Manager.Components.Shared;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Pages;

/// <summary>Code-behind for the phone's setup page: the permission that lets the app work in the Instagram app.</summary>
public class InstagramAppPageBase : BaseComponent
{
    private readonly CancellationTokenSource _closed = new();
    private IInstagramApp? _instagram;

    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    protected bool IsInstalled { get; private set; }

    protected bool IsAllowed { get; private set; }

    protected override void OnInitialized()
    {
        _instagram = Services.GetService<IInstagramApp>();
        if (_instagram is null)
        {
            NavigationManager.NavigateTo("login");
            return;
        }

        Read();
        _ = WatchAsync(_closed.Token);
    }

    protected void OpenPermission() => _instagram?.OpenPermission();

    protected void OpenAppDetails() => _instagram?.OpenAppDetails();

    // The user changes the permission outside the app, and Android sends no message about it.
    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var before = (IsInstalled, IsAllowed);
                Read();
                if (before != (IsInstalled, IsAllowed))
                    await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Read()
    {
        IsInstalled = _instagram!.IsInstalled;
        IsAllowed = _instagram.IsAllowed;
    }

    protected override void Dispose(bool disposing)
    {
        _closed.Cancel();
        base.Dispose(disposing);
    }
}
