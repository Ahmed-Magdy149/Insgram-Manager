using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Shared;

/// <summary>Base for everything that shows jobs. The list refreshes by itself while jobs run.</summary>
public abstract class JobsComponentBase : BaseComponent
{
    [Inject] protected IAutomationService AutomationService { get; set; } = default!;
    [Inject] private IAutomationProgressService ProgressService { get; set; } = default!;

    protected IReadOnlyList<PeopleJobDto> Jobs { get; private set; } = [];

    protected IEnumerable<PeopleJobDto> ActiveJobs => Jobs.Where(j => j.IsActive);

    protected override async Task OnInitializedAsync()
    {
        ProgressService.JobsChanged += OnJobsChanged;
        await LoadJobsAsync();
    }

    protected virtual async Task LoadJobsAsync()
    {
        try
        {
            Jobs = await AutomationService.GetPeopleJobsAsync(50);
        }
        catch (Exception ex)
        {
            await HandleErrorAsync("Could not load the jobs.", ex);
        }
    }

    private async void OnJobsChanged()
    {
        try
        {
            await InvokeAsync(async () =>
            {
                await LoadJobsAsync();
                StateHasChanged();
            });
        }
        catch (ObjectDisposedException)
        {
            // The page was closed while a job was running.
        }
    }

    protected override void Dispose(bool disposing)
    {
        ProgressService.JobsChanged -= OnJobsChanged;
        base.Dispose(disposing);
    }
}
