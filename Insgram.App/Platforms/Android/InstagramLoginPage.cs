using Android.Webkit;
using WebView = Microsoft.Maui.Controls.WebView;

namespace InsgramApp;

/// <summary>
/// Instagram's own login page, shown once inside the app. Instagram handles the password, codes and checks itself,
/// and the app only keeps the login that the page leaves behind. The page closes by itself after the login.
/// </summary>
public sealed class InstagramLoginPage : ContentPage
{
    private readonly TaskCompletionSource<bool> _done = new();
    private bool _closing;

    private InstagramLoginPage()
    {
        SafeAreaEdges = SafeAreaEdges.All;
        BackgroundColor = Colors.White;

        var close = new Button { Text = "Cancel", BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#7A3DB0"), HorizontalOptions = LayoutOptions.End };
        close.Clicked += async (_, _) => await FinishAsync();

        var browser = new WebView { Source = InstagramWeb.Site + "/accounts/login/" };

        // "Continue with Facebook" stays on the web pages here. Links that would open the Facebook or Instagram app are left alone,
        // because the login must end in this page.
        browser.Navigating += (_, e) =>
        {
            if (!e.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                e.Cancel = true;
        };
        browser.HandlerChanged += (_, _) =>
        {
            if (browser.Handler?.PlatformView is Android.Webkit.WebView view)
            {
                view.Settings.JavaScriptEnabled = true;
                view.Settings.DomStorageEnabled = true;
                CookieManager.Instance!.SetAcceptCookie(true);
            }
        };

        Content = new Grid
        {
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)],
            Children =
            {
                new Grid
                {
                    Padding = new Thickness(16, 4),
                    Children =
                    {
                        new Label
                        {
                            Text = "Log in to Instagram", FontSize = 18, FontAttributes = FontAttributes.Bold,
                            TextColor = Color.FromArgb("#211A29"), VerticalOptions = LayoutOptions.Center
                        },
                        close
                    }
                },
                SetRow(new Label
                {
                    Text = "Once. This is Instagram's own page, also for \"Continue with Facebook\". The app never sees your password, and the page closes by itself.",
                    FontSize = 13, TextColor = Color.FromArgb("#665C72"), Padding = new Thickness(16, 0, 16, 8)
                }, 1),
                SetRow(browser, 2)
            }
        };

        Dispatcher.StartTimer(TimeSpan.FromSeconds(1), () =>
        {
            if (_closing)
                return false;
            if (!InstagramWeb.IsLoggedIn)
                return true;

            _ = FinishAsync();
            return false;
        });
    }

    /// <summary>Shows the page and returns whether the user is logged in when it closes.</summary>
    public static Task<bool> ShowAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        if (Application.Current?.Windows.FirstOrDefault()?.Page is not { } main)
            return false;

        var page = new InstagramLoginPage();
        await main.Navigation.PushModalAsync(page);
        return await page._done.Task;
    });

    protected override bool OnBackButtonPressed()
    {
        _ = FinishAsync();
        return true;
    }

    private async Task FinishAsync()
    {
        if (_closing)
            return;

        _closing = true;
        CookieManager.Instance!.Flush();
        await Navigation.PopModalAsync();
        _done.TrySetResult(InstagramWeb.IsLoggedIn);
    }

    private static View SetRow(View view, int row)
    {
        Grid.SetRow(view, row);
        return view;
    }
}
