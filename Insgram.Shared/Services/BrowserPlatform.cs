using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Insgram_Manager.Services;

/// <summary>The website in a normal browser.</summary>
public class BrowserPlatform(IJSRuntime js, NavigationManager navigation) : IAppPlatform
{
    protected NavigationManager Navigation => navigation;

    public bool UsesInstagramApp => false;

    public virtual string DriveRedirectUri => navigation.ToAbsoluteUri("google-drive/callback").ToString();

    public virtual Task OpenDriveConsentAsync(string url)
    {
        navigation.NavigateTo(url, forceLoad: true);
        return Task.CompletedTask;
    }

    public Task SaveFileAsync(string fileName, string contentType, byte[] content) =>
        js.InvokeVoidAsync("downloadFileFromStream", fileName, $"data:{contentType};base64,{Convert.ToBase64String(content)}").AsTask();
}
