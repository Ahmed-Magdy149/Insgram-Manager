using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Insgram_Manager.Interfaces;
using Uri = Android.Net.Uri;

namespace InsgramApp;

/// <inheritdoc cref="IInstagramApp"/>
public sealed class InstagramApp : IInstagramApp
{
    public const string Package = "com.instagram.android";

    private const string ExportPage = "https://accountscenter.instagram.com/info_and_permissions/dyi/";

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

    public bool IsAllowed => InstagramHelper.Current is not null;

    public void OpenPermission() => Open(new Intent(Settings.ActionAccessibilitySettings));

    public void OpenAppDetails() =>
        Open(new Intent(Settings.ActionApplicationDetailsSettings, Uri.FromParts("package", Context.PackageName, null)));

    /// <summary>
    /// Opens the page inside the Instagram app, where the user is already logged in, never in a browser.
    /// When Instagram cannot open this address itself, it opens on its home screen and the guide shows the way.
    /// </summary>
    public Task OpenExportPageAsync()
    {
        InstagramHelper.WatchExportRequest();

        var page = new Intent(Intent.ActionView, Uri.Parse(ExportPage)).SetPackage(Package);
        if (Context.PackageManager!.ResolveActivity(page, (PackageInfoFlags)0) is not null)
            Open(page);
        else if (Context.PackageManager.GetLaunchIntentForPackage(Package) is { } instagram)
            Open(instagram);

        return Task.CompletedTask;
    }

    public bool CanReadDownloads => Android.OS.Environment.IsExternalStorageManager;

    public void AllowDownloads() =>
        Open(new Intent(Settings.ActionManageAppAllFilesAccessPermission, Uri.FromParts("package", Context.PackageName, null)));

    private static void Open(Intent intent) => Context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));
}
