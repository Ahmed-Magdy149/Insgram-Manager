using Insgram_Manager.Components;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components.WebView.Maui;

namespace InsgramApp;

/// <summary>A small start screen while the database opens, and then the same pages as the website.</summary>
public sealed class MainPage : ContentPage
{
    private static readonly Color Brand = Color.FromArgb("#7A3DB0");

    private readonly AppWork _work;
    private readonly IExportLibrary _library;
    private readonly Label _message = new() { FontSize = 15, TextColor = Color.FromArgb("#665C72") };
    private readonly ActivityIndicator _busy = new() { Color = Brand, HorizontalOptions = LayoutOptions.Start };
    private readonly Button _retry = new()
    {
        Text = "Try again", BackgroundColor = Brand, TextColor = Colors.White, FontAttributes = FontAttributes.Bold, CornerRadius = 12, HeightRequest = 52
    };

    public MainPage(AppWork work, IExportLibrary library)
    {
        _work = work;
        _library = library;
        _retry.Clicked += async (_, _) => await OpenAsync();

        // Keeps the pages clear of the clock, the camera and the keyboard.
        SafeAreaEdges = SafeAreaEdges.All;
        BackgroundColor = Color.FromArgb("#43196B");
        Content = new Grid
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
                    Content = new VerticalStackLayout
                    {
                        Spacing = 14,
                        Children =
                        {
                            new Label { Text = "Insgram Manager", FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#211A29") },
                            _message, _busy, _retry
                        }
                    }
                }
            }
        };

        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        Loaded -= OnLoaded;
        await OpenAsync();
    }

    private async Task OpenAsync()
    {
        Show("Starting...", isBusy: true);
        if (await _work.StartAsync() is { } problem)
        {
            Show(problem, isBusy: false);
            return;
        }

        var pages = new BlazorWebView { HostPage = "wwwroot/index.html", BackgroundColor = BackgroundColor };
        pages.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Routes) });
        pages.WebResourceRequested += ShowMedia;
        Content = pages;
    }

    private void Show(string message, bool isBusy)
    {
        _message.Text = message;
        _busy.IsVisible = _busy.IsRunning = isBusy;
        _retry.IsVisible = !isBusy;
    }

    /// <summary>Photos and videos of the imported export. On the website the server answers these addresses.</summary>
    private void ShowMedia(object? sender, WebViewWebResourceRequestedEventArgs e)
    {
        const string prefix = "/export-media/";
        if (!e.Uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
            return;

        e.Handled = true;
        if (_library.FindMedia(Uri.UnescapeDataString(e.Uri.AbsolutePath[prefix.Length..])) is { } file)
            e.SetResponse(200, "OK", ExportCatalog.GetMediaType(file) ?? "application/octet-stream", File.OpenRead(file));
        else
            e.SetResponse(404, "Not Found");
    }
}
