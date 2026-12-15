using System.Text.Json;
using Android.Views;
using Android.Webkit;
using WebView = Android.Webkit.WebView;

namespace InsgramApp;

/// <summary>
/// A real browser behind the app's own screen. It opens instagram.com pages in the login of <see cref="InstagramLoginPage"/>
/// and runs small scripts in them, like the computer does with Chrome. The user never sees it, and it loads no pictures.
/// </summary>
public sealed class InstagramWeb : IAsyncDisposable
{
    public const string Site = "https://www.instagram.com";

    private readonly WebView _view;
    private readonly PageWatcher _watcher = new();

    private InstagramWeb(WebView view)
    {
        _view = view;
        _view.SetWebViewClient(_watcher);
    }

    public static bool IsLoggedIn => Cookie("sessionid") is { Length: > 0 };

    public static void LogOut()
    {
        CookieManager.Instance!.RemoveAllCookies(null);
        CookieManager.Instance.Flush();
    }

    /// <summary>The address that the page ended on.</summary>
    public string Url => _watcher.Url;

    /// <summary>The answer code of the page itself. 429 means that Instagram is limiting.</summary>
    public int Status => _watcher.Status;

    /// <summary>Puts the browser behind the app's pages. It needs the app's screen, so the app must be open.</summary>
    public static Task<InstagramWeb?> OpenAsync() => MainThread.InvokeOnMainThreadAsync(() =>
    {
        if (Platform.CurrentActivity?.FindViewById<ViewGroup>(Android.Resource.Id.Content) is not { } content)
            return (InstagramWeb?)null;

        var view = new WebView(content.Context!);
        var settings = view.Settings;
        settings.JavaScriptEnabled = true;
        settings.DomStorageEnabled = true;
        settings.BlockNetworkImage = true;
        settings.LoadsImagesAutomatically = false;
        settings.MediaPlaybackRequiresUserGesture = true;

        // The same layout and words as on the computer, like "Request desktop site" in Chrome.
        var chrome = System.Text.RegularExpressions.Regex.Match(settings.UserAgentString ?? string.Empty, @"Chrome/[\d.]+").Value;
        settings.UserAgentString = $"Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) {(chrome.Length > 0 ? chrome : "Chrome/131.0.0.0")} Safari/537.36";

        CookieManager.Instance!.SetAcceptCookie(true);
        view.Focusable = false;
        view.ImportantForAccessibility = ImportantForAccessibility.NoHideDescendants;

        // Behind the app's own page, which covers it completely and gets every touch.
        content.AddView(view, 0, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        return new InstagramWeb(view);
    });

    public Task GoAsync(string url) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        _watcher.Reset(url);
        _view.LoadUrl(url);
    });

    /// <summary>Runs a script in the page and returns the text it gives back.</summary>
    public async Task<string?> RunAsync(string script)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await MainThread.InvokeOnMainThreadAsync(() => _view.EvaluateJavascript(script, new Answer(answer)));

        var json = await answer.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return json is null or "null" ? null : JsonSerializer.Deserialize<string>(json);
    }

    public async ValueTask DisposeAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            (_view.Parent as ViewGroup)?.RemoveView(_view);
            _view.StopLoading();
            _view.Destroy();
        });
        CookieManager.Instance!.Flush();
    }

    private static string? Cookie(string name) =>
        (CookieManager.Instance!.GetCookie(Site) ?? string.Empty)
        .Split(';', StringSplitOptions.TrimEntries)
        .Select(c => c.Split('=', 2))
        .FirstOrDefault(c => c.Length == 2 && c[0] == name)?[1];

    private sealed class Answer(TaskCompletionSource<string?> answer) : Java.Lang.Object, IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) => answer.TrySetResult(value?.ToString());
    }

    /// <summary>Remembers where the page went and how Instagram answered, and keeps links that would open other apps out.</summary>
    private sealed class PageWatcher : WebViewClient
    {
        public string Url { get; private set; } = string.Empty;

        public int Status { get; private set; }

        public void Reset(string url)
        {
            Url = url;
            Status = 0;
        }

        public override void OnPageStarted(WebView? view, string? url, Android.Graphics.Bitmap? favicon)
        {
            Url = url ?? Url;
            base.OnPageStarted(view, url, favicon);
        }

        public override void DoUpdateVisitedHistory(WebView? view, string? url, bool isReload)
        {
            // Instagram changes the address without loading a new page, for example to the login page.
            Url = url ?? Url;
            base.DoUpdateVisitedHistory(view, url, isReload);
        }

        public override void OnReceivedHttpError(WebView? view, IWebResourceRequest? request, WebResourceResponse? errorResponse)
        {
            if (request?.IsForMainFrame == true)
                Status = errorResponse?.StatusCode ?? Status;
            base.OnReceivedHttpError(view, request, errorResponse);
        }

        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request) =>
            request?.Url?.Scheme is not ("http" or "https");
    }
}
