using Android.App;
using Android.Content.PM;

namespace InsgramApp;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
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
