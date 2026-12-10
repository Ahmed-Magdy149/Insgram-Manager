using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Shared;

/// <summary>
/// Base for everything that shows imported data. Loads the shared overview and refreshes it
/// by itself after every import or job, so all pages and the menu change together.
/// </summary>
public abstract class DataOverviewComponentBase : BaseComponent
{
    [Inject]
    private IDataOverviewService OverviewService { get; set; } = default!;

    protected DataOverview? Overview { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        OverviewService.Changed += OnOverviewChanged;
        await LoadOverviewAsync();
    }

    /// <summary>Runs after the overview was loaded or changed.</summary>
    protected virtual Task OnOverviewLoadedAsync() => Task.CompletedTask;

    protected int Count(PeopleSegment segment) => Overview?.People.GetValueOrDefault(segment) ?? 0;

    private async Task LoadOverviewAsync()
    {
        try
        {
            Overview = await OverviewService.GetAsync();
            await OnOverviewLoadedAsync();
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Could not load your data.", ex);
        }
    }

    private async void OnOverviewChanged()
    {
        try
        {
            await InvokeAsync(async () =>
            {
                await LoadOverviewAsync();
                StateHasChanged();
            });
        }
        catch (ObjectDisposedException)
        {
            // The page was closed while the data was changing.
        }
    }

    protected override void Dispose(bool disposing)
    {
        OverviewService.Changed -= OnOverviewChanged;
        base.Dispose(disposing);
    }
}
