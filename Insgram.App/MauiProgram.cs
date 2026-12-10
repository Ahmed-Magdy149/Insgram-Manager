namespace InsgramApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

#if ANDROID
        Microsoft.Maui.Handlers.WebViewHandler.Mapper.AppendToMapping("TrustedComputer", (handler, _) =>
            handler.PlatformView.SetWebViewClient(new TrustedComputerClient((Microsoft.Maui.Handlers.WebViewHandler)handler)));
#endif

        return builder.Build();
    }
}
