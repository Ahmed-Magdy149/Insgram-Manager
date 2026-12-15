using System.Globalization;
using Insgram_Manager.Data;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;

namespace Insgram_Manager.Components.Shared;

/// <summary>
/// How to ask the Instagram app on this phone for the file, in English or Arabic,
/// and the permission that lets the app find the downloaded file by itself.
/// After the user went to Instagram it shows that the file is on its way, also when Android restarted the app meanwhile.
/// </summary>
public class PhoneExportGuideBase : BaseComponent
{
    private Timer? _timer;
    private DateTime? _lastImport;

    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    [Inject]
    private IDbContextFactory<ApplicationDbContext> ContextFactory { get; set; } = default!;

    protected IInstagramApp? Instagram { get; private set; }

    protected bool IsArabic { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

    protected bool ShowSteps { get; set; }

    protected bool CanFindFile => Instagram?.CanReadDownloads == true;

    protected DateTime? OpenedAt => Newer(Instagram?.ExportOpenedAt);

    /// <summary>The user went to Instagram for a file that the app does not have yet.</summary>
    protected bool IsWaiting => !ShowSteps && OpenedAt is not null;

    protected override async Task OnInitializedAsync()
    {
        Instagram = Services.GetService<IInstagramApp>();
        await LoadLastImportAsync();

        // The permission is given in the phone's settings and the file arrives by itself, so the page looks again now and then.
        _timer = new Timer(_ => InvokeAsync(async () =>
        {
            await LoadLastImportAsync();
            StateHasChanged();
        }), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    protected Task OpenAsync() => Instagram?.OpenExportPageAsync() ?? Task.CompletedTask;

    protected void AllowDownloads() => Instagram?.AllowDownloads();

    protected void SetArabic(bool isArabic) => IsArabic = isArabic;

    protected void StartOver()
    {
        Instagram?.ForgetExport();
        ShowSteps = true;
    }

    protected string Time(DateTime utc) => utc.ToLocalTime().ToString("d MMM, h:mm tt", CultureInfo.InvariantCulture);

    private async Task LoadLastImportAsync()
    {
        await using var context = await ContextFactory.CreateDbContextAsync();
        _lastImport = await context.ImportRecords.MaxAsync(r => (DateTime?)r.StartedAt);
    }

    // A file that was added after the visit to Instagram ends the waiting.
    private DateTime? Newer(DateTime? time) => time > (_lastImport ?? DateTime.MinValue) ? time : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer?.Dispose();

        base.Dispose(disposing);
    }
}
