using System.Globalization;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Shared;

/// <summary>
/// How to ask the Instagram app on this phone for the file, in English or Arabic,
/// and the permission that lets the app find the downloaded file by itself.
/// </summary>
public class PhoneExportGuideBase : BaseComponent
{
    private Timer? _timer;

    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    protected IInstagramApp? Instagram { get; private set; }

    protected bool IsArabic { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

    protected bool CanFindFile => Instagram?.CanReadDownloads == true;

    protected override void OnInitialized()
    {
        Instagram = Services.GetService<IInstagramApp>();

        // The permission is given in the phone's settings, so the page looks again when the user comes back.
        _timer = new Timer(_ => InvokeAsync(StateHasChanged), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    protected Task OpenAsync() => Instagram?.OpenExportPageAsync() ?? Task.CompletedTask;

    protected void AllowDownloads() => Instagram?.AllowDownloads();

    protected void SetArabic(bool isArabic) => IsArabic = isArabic;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer?.Dispose();

        base.Dispose(disposing);
    }
}
