using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.Extensions.Configuration;

namespace InsgramApp;

public static partial class MauiProgram
{
    // Android lets the app look into the Download folder only after the user allowed access to files.
    // Until then the folder cannot be read, and the user adds the file.
    static partial void AddPlatformSettings(ConfigurationManager configuration) =>
        configuration["Import:WatchFolder"] = Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryDownloads)!.AbsolutePath;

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
