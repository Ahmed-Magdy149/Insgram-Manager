using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Insgram_Manager.Interfaces;
using Uri = Android.Net.Uri;

namespace InsgramApp;

/// <inheritdoc cref="IInstagramApp"/>
public sealed class InstagramApp(PhoneLoginService login) : IInstagramApp
{
    public const string Package = "com.instagram.android";

    private const string ExportPage = "https://accountscenter.instagram.com/info_and_permissions/dyi/";

    private const string OpenedKey = "export-opened";

    private static Context Context => Android.App.Application.Context;

    public bool IsInstalled
    {
        get
        {
            try
            {
                return Context.PackageManager!.GetPackageInfo(Package, (PackageInfoFlags)0) is not null;
            }
            catch (PackageManager.NameNotFoundException)
            {
                return false;
            }
        }
    }

    public bool IsLoggedIn => InstagramWeb.IsLoggedIn;

    public async Task<bool> LogInAsync()
    {
        var isLoggedIn = await InstagramLoginPage.ShowAsync();
        await login.RefreshAsync(CancellationToken.None);
        return isLoggedIn;
    }

    public Task LogOutAsync() => login.LogoutAsync(PhoneLoginService.AccountKey);

    /// <summary>
    /// Opens the page inside the Instagram app, where the user is already logged in, never in a browser.
    /// When Instagram cannot open this address itself, it opens on its home screen and the guide shows the way.
    /// </summary>
    public Task OpenExportPageAsync()
    {
        Preferences.Default.Set(OpenedKey, DateTime.UtcNow);

        var page = new Intent(Intent.ActionView, Uri.Parse(ExportPage)).SetPackage(Package);
        if (Context.PackageManager!.ResolveActivity(page, (PackageInfoFlags)0) is not null)
            Open(page);
        else if (Context.PackageManager.GetLaunchIntentForPackage(Package) is { } instagram)
            Open(instagram);

        return Task.CompletedTask;
    }

    public DateTime? ExportOpenedAt =>
        Preferences.Default.ContainsKey(OpenedKey) ? DateTime.SpecifyKind(Preferences.Default.Get(OpenedKey, DateTime.MinValue), DateTimeKind.Utc) : null;

    public void ForgetExport() => Preferences.Default.Remove(OpenedKey);

    public bool CanReadDownloads => Android.OS.Environment.IsExternalStorageManager;

    public void AllowDownloads() =>
        Open(new Intent(Settings.ActionManageAppAllFilesAccessPermission, Uri.FromParts("package", Context.PackageName, null)));

    private static void Open(Intent intent) => Context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));
}
