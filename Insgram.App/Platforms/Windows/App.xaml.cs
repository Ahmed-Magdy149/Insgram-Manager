namespace InsgramApp.WinUI;

public partial class App : MauiWinUIApplication
{
    public App()
    {
        // The default place is next to the program, where writing may not be allowed.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InsgramManager", "window"));

        InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
