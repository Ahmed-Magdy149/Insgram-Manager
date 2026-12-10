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

    public Task OpenExportPageAsync()
    {
        Open(new Intent(Intent.ActionView, Uri.Parse(ExportPage)));
        return Task.CompletedTask;
    }

    private static void Open(Intent intent) => Context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));
}
