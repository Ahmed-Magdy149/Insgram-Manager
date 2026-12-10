using Insgram_Manager.Extensions;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.Extensions.Configuration;

namespace InsgramApp;

public static partial class MauiProgram
{
    static partial void AddPlatformSettings(ConfigurationManager configuration) => configuration.AddEnvironmentVariables();

    static partial void AddPlatformServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddInstagramBrowser(configuration);
        services.AddScoped<IAppPlatform, DesktopPlatform>();
        services.AddSingleton<IClosing, BrowserClosing>();
    }

    private sealed class BrowserClosing(IInstagramBrowserService browser) : IClosing
    {
        public async Task RunAsync() => await browser.DisposeAsync();
    }
}
