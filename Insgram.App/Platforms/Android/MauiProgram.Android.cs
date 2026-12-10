using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.Extensions.Configuration;

namespace InsgramApp;

public static partial class MauiProgram
{
    // Android does not let an app look into the Downloads folder, so the user adds the file.
    static partial void AddPlatformSettings(ConfigurationManager configuration) => configuration["Import:AutoImportEnabled"] = "false";

    static partial void AddPlatformServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IInstagramApp, InstagramApp>();
        services.AddSingleton<IInstagramDriver, PhoneInstagramDriver>();
        services.AddSingleton<IAppPlatform, PhonePlatform>();
        services.AddSingleton<PhoneLoginService>();
        services.AddSingleton<IInstagramLoginService>(sp => sp.GetRequiredService<PhoneLoginService>());
        services.AddSingleton<IPreparation>(sp => sp.GetRequiredService<PhoneLoginService>());
    }
}
