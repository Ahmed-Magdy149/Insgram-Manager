namespace InsgramApp;

public sealed class App(IServiceProvider services) : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(services.GetRequiredService<MainPage>()) { Title = "Insgram Manager", MinimumWidth = 380, MinimumHeight = 600 };

#if WINDOWS
        // On Android the window can close and open again while the app goes on.
        window.Destroying += (_, _) => Task.Run(services.GetRequiredService<AppWork>().StopAsync).Wait(TimeSpan.FromSeconds(8));
#endif

        return window;
    }
}
