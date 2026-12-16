using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace InsgramApp;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// Share or Open with › Insgram Manager, from Google Drive, OneDrive, WhatsApp or the file manager.
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault],
    DataMimeTypes = ["application/zip", "application/x-zip-compressed", "application/x-zip", "application/octet-stream", "text/html"])]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataMimeTypes = ["application/zip", "application/x-zip-compressed", "application/x-zip"])]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SharedExport.Receive(this, Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        SharedExport.Receive(this, intent);
    }

    /// <summary>The app is on the screen. Instagram must never open while the user does something else.</summary>
    public static bool IsOnScreen { get; private set; }

    protected override void OnResume()
    {
        base.OnResume();
        IsOnScreen = true;
    }

    protected override void OnPause()
    {
        IsOnScreen = false;
        base.OnPause();
    }
}
