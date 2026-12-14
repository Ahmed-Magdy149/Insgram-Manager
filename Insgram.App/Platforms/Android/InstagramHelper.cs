using Android;
using Android.AccessibilityServices;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views.Accessibility;
using Rect = Android.Graphics.Rect;
using Uri = Android.Net.Uri;

namespace InsgramApp;

/// <summary>
/// Android's way to let one app press buttons in another. The user turns it on once in the phone's settings.
/// It can only see Instagram, and does nothing by itself: <see cref="PhoneInstagramDriver"/> uses it while a job runs.
/// </summary>
[Service(Exported = true, Label = "Insgram Manager", Permission = Manifest.Permission.BindAccessibilityService)]
[IntentFilter(["android.accessibilityservice.AccessibilityService"])]
[MetaData("android.accessibilityservice", Resource = "@xml/instagram_helper")]
public sealed class InstagramHelper : AccessibilityService
{
    public static InstagramHelper? Current { get; private set; }

    protected override void OnServiceConnected()
    {
        base.OnServiceConnected();
        Current = this;
    }

    public override bool OnUnbind(Intent? intent)
    {
        Current = null;
        return base.OnUnbind(intent);
    }

    public override void OnDestroy()
    {
        Current = null;
        base.OnDestroy();
    }

    private static DateTime _watchExportUntil;
    private static bool? _wasPreparing;
    private DateTime _lastLook;

    /// <summary>
    /// For a while, the app comes back by itself once Instagram says that it prepares a new file.
    /// An older request can be on that page already, so only a new one counts.
    /// </summary>
    public static void WatchExportRequest()
    {
        _watchExportUntil = DateTime.UtcNow.AddMinutes(20);
        _wasPreparing = null;
    }

    public override void OnAccessibilityEvent(AccessibilityEvent? e)
    {
        if (DateTime.UtcNow > _watchExportUntil || DateTime.UtcNow - _lastLook < TimeSpan.FromMilliseconds(700))
            return;

        _lastLook = DateTime.UtcNow;
        if (Read() is not { } items)
            return;

        var preparing = InstagramScreen.IsExportPreparing(items);
        if (preparing && _wasPreparing == false)
        {
            _watchExportUntil = default;
            OpenThisApp();
        }

        _wasPreparing = preparing;
    }

    public override void OnInterrupt()
    {
    }

    public bool IsScreenOn => ((PowerManager)GetSystemService(PowerService)!).IsInteractive;

    public void OpenProfile(string username) =>
        StartActivity(new Intent(Intent.ActionView, Uri.Parse($"https://www.instagram.com/{Uri.Encode(username)}/"))
            .SetPackage(InstagramApp.Package)
            .AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop));

    public void OpenThisApp() =>
        StartActivity(PackageManager!.GetLaunchIntentForPackage(PackageName!)!.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop));

    /// <summary>Everything that Instagram shows now, or null when something else is on the screen.</summary>
    public IReadOnlyList<ScreenItem>? Read()
    {
        var root = RootInActiveWindow;
        if (root?.PackageName != InstagramApp.Package)
            return null;

        var items = new List<ScreenItem>();
        var waiting = new Stack<AccessibilityNodeInfo>([root]);
        while (items.Count < 1500 && waiting.TryPop(out var node))
        {
            for (var i = node.ChildCount - 1; i >= 0; i--)
            {
                if (node.GetChild(i) is { } child)
                    waiting.Push(child);
            }

            if (!node.VisibleToUser)
                continue;

            var bounds = new Rect();
            node.GetBoundsInScreen(bounds);
            items.Add(new ScreenItem(
                node.ViewIdResourceName?.Split('/')[^1] ?? string.Empty,
                node.Text?.Trim() ?? string.Empty,
                node.ContentDescription?.Trim() ?? string.Empty,
                node.ClassName?.EndsWith("Button", StringComparison.Ordinal) == true,
                bounds.Top,
                () => Press(node)));
        }

        return items;
    }

    /// <summary>Presses the item, or the closest thing around it that can be pressed.</summary>
    private static bool Press(AccessibilityNodeInfo item)
    {
        for (var node = item; node is not null; node = node.Parent)
        {
            if (node.Clickable)
                return node.PerformAction(Android.Views.Accessibility.Action.Click);
        }

        return false;
    }
}
