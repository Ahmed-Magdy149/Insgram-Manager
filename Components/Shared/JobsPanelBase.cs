using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Shared;

/// <summary>Code-behind for the jobs that are not finished, and the daily limit they follow.</summary>
public class JobsPanelBase : JobsComponentBase
{
    [Inject] private IDailyLimitService Limits { get; set; } = default!;
    [Inject] private IApplicationSessionService Session { get; set; } = default!;

    protected int Limit { get; private set; }
    protected int NewLimit { get; set; }
    protected int? DoneToday { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        NewLimit = Limit;
    }

    protected override async Task LoadJobsAsync()
    {
        await base.LoadJobsAsync();

        Limit = await Limits.GetRemovalLimitAsync();
        DoneToday = await Session.GetCurrentAccountKeyAsync() is { } account
            ? (await Limits.GetUsageAsync(account, AutomationType.Unfollow)).Done
            : null;
    }

    protected async Task SaveLimitAsync()
    {
        try
        {
            await AutomationService.SetRemovalLimitAsync(NewLimit);
            await LoadJobsAsync();
            MessageService.Success($"The daily limit is now {NewLimit:N0}.");
        }
        catch (ArgumentOutOfRangeException)
        {
            MessageService.Warning($"Choose a number from 1 to {Services.DailyLimitService.MaxRemovalLimit:N0}.");
        }
    }

    protected Task PauseAsync(string jobId) => ChangeAsync(AutomationService.PauseJobAsync(jobId));

    protected Task ResumeAsync(string jobId) => ChangeAsync(AutomationService.ResumeJobAsync(jobId));

    protected async Task StopAsync(PeopleJobDto job)
    {
        var left = job.Count(JobItemStatus.Pending);
        if (await DialogService.ConfirmAsync("Stop this job?", $"{left:N0} people are left and will not be processed. You cannot resume it later.", "Stop job", "Keep it"))
            await ChangeAsync(AutomationService.CancelJobAsync(job.Job.JobId));
    }

    private async Task ChangeAsync(Task<bool> change)
    {
        if (!await change)
            MessageService.Warning("The job had already changed, so the list was refreshed.");

        await LoadJobsAsync();
    }
}
