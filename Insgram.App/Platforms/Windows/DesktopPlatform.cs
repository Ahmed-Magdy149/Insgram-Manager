using System.Net;
using System.Text;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace InsgramApp;

/// <summary>
/// The desktop app. Google does not allow its permission page inside an app, so it opens in the normal browser,
/// and the answer comes back to a small address on this computer.
/// </summary>
public sealed class DesktopPlatform(IJSRuntime js, NavigationManager navigation, IGoogleDriveService drive) : BrowserPlatform(js, navigation)
{
    private const string Address = "http://localhost:5194/google-drive/callback";

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

    public override string DriveRedirectUri => Address;

    public override async Task OpenDriveConsentAsync(string url)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add(Address + "/");
        listener.Start();

        await Launcher.Default.OpenAsync(url);

        using var timeout = new CancellationTokenSource(Patience);
        await using var stop = timeout.Token.Register(listener.Stop);
        var isConnected = false;
        try
        {
            var answer = await listener.GetContextAsync();
            isConnected = await drive.CompleteConsentAsync(answer.Request.QueryString["state"], answer.Request.QueryString["code"], timeout.Token);

            answer.Response.ContentType = "text/html; charset=utf-8";
            await answer.Response.OutputStream.WriteAsync(
                Encoding.UTF8.GetBytes("<h2 style='font-family:sans-serif'>You can close this page and go back to Insgram Manager.</h2>"), timeout.Token);
            answer.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or OperationCanceledException)
        {
            // Nobody answered in time.
        }

        Navigation.NavigateTo(isConnected ? "/import?drive=connected" : "/import?drive=failed");
    }
}
