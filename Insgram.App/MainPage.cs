namespace InsgramApp;

/// <summary>Shows the pages of the app, and a small start screen while they cannot be reached.</summary>
public sealed partial class MainPage : ContentPage
{
    private static readonly Color Brand = Color.FromArgb("#7A3DB0");

    private readonly WebView _pages = new() { IsVisible = false };
    private readonly Label _message = new() { FontSize = 15, TextColor = Color.FromArgb("#665C72") };
    private readonly ActivityIndicator _busy = new() { Color = Brand, IsVisible = false, HorizontalOptions = LayoutOptions.Start };
    private readonly Button _start = new()
    {
        Text = "Open", BackgroundColor = Brand, TextColor = Colors.White, FontAttributes = FontAttributes.Bold, CornerRadius = 12, HeightRequest = 52
    };

    private readonly VerticalStackLayout _form;
    private readonly Grid _startScreen;

    public MainPage()
    {
        _form = new VerticalStackLayout
        {
            Spacing = 14,
            Children =
            {
                new Label { Text = "Insgram Manager", FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#211A29") },
                _message, _busy, _start
            }
        };

        _startScreen = new Grid
        {
            Padding = 20,
            Background = new LinearGradientBrush(
                [new GradientStop(Color.FromArgb("#B52A86"), 0), new GradientStop(Color.FromArgb("#43196B"), 1)], new Point(0, 0), new Point(1, 1)),
            Children =
            {
                new Border
                {
                    BackgroundColor = Colors.White, StrokeThickness = 0, Padding = 26, MaximumWidthRequest = 420, VerticalOptions = LayoutOptions.Center,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 22 },
                    Content = _form
                }
            }
        };

        // Keeps the pages clear of the clock, the camera and the keyboard.
        Content = new Grid { SafeAreaEdges = SafeAreaEdges.All, Children = { _pages, _startScreen } };
        BackgroundColor = Color.FromArgb("#43196B");

        _pages.Navigated += OnNavigated;
        _start.Clicked += async (_, _) => await ConnectAsync();
        Loaded += async (_, _) => await PrepareAsync();
    }

    /// <summary>Finds the address of the app on this kind of device, then opens it.</summary>
    private partial Task PrepareAsync();

    private partial Task ConnectAsync();

    private void ShowBusy(string message)
    {
        _message.Text = message;
        _busy.IsVisible = _busy.IsRunning = true;
        _start.IsVisible = false;
    }

    private void ShowProblem(string message)
    {
        _message.Text = message;
        _busy.IsVisible = _busy.IsRunning = false;
        _start.IsVisible = true;
        _pages.IsVisible = false;
        _startScreen.IsVisible = true;
    }

    private void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result == WebNavigationResult.Success)
        {
            _pages.IsVisible = true;
            _startScreen.IsVisible = false;
        }
        else if (e.Result != WebNavigationResult.Cancel)
        {
            ShowProblem(UnreachableMessage);
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_pages.IsVisible || !_pages.CanGoBack)
            return base.OnBackButtonPressed();

        _pages.GoBack();
        return true;
    }
}
