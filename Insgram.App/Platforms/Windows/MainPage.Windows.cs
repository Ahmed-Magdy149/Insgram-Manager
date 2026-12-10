namespace InsgramApp;

public sealed partial class MainPage
{
    private const string UnreachableMessage = "The app stopped. Press Open to start it again.";

    private partial Task PrepareAsync() => ConnectAsync();

    private partial async Task ConnectAsync()
    {
        ShowBusy("Starting...");

        if (await DesktopServer.StartAsync() is { } problem)
            ShowProblem(problem);
        else
            _pages.Source = DesktopServer.Address + "/?t=" + Environment.TickCount64;
    }
}
