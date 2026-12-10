namespace InsgramApp;

public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new MainPage()) { Title = "Insgram Manager", MinimumWidth = 380, MinimumHeight = 600 };
}
