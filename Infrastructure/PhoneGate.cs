using System.Net;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Infrastructure;

/// <summary>
/// Stands in front of every page, file and live connection. The computer itself passes.
/// Anything else on the network must be a phone that was connected with a code.
/// </summary>
public sealed class PhoneGate(RequestDelegate next, IPhoneAccess phones)
{
    private const string CookieName = "insgram-phone";
    private const string ConnectPath = "/connect";

    public async Task InvokeAsync(HttpContext http)
    {
        if (http.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address))
        {
            // A website could point its own name at this computer. Only the computer's own names are answered.
            if (http.Request.Host.Host is "localhost" || (IPAddress.TryParse(http.Request.Host.Host, out var host) && IPAddress.IsLoopback(host)))
                await next(http);
            else
                http.Response.StatusCode = StatusCodes.Status400BadRequest;

            return;
        }

        if (!phones.IsEnabled)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (phones.Find(http.Request.Cookies[CookieName]) is { } device)
        {
            // A removed phone loses its open pages at once, not only the next one.
            await using var removal = phones.GetRemovalToken(device.Id).Register(http.Abort);
            await next(http);
            return;
        }

        if (http.Request.Path == ConnectPath)
            await ConnectAsync(http);
        else if (HttpMethods.IsGet(http.Request.Method) && http.Request.Headers.Accept.ToString().Contains("text/html"))
            http.Response.Redirect(ConnectPath);
        else
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
    }

    private async Task ConnectAsync(HttpContext http)
    {
        var isWrong = false;
        if (HttpMethods.IsPost(http.Request.Method) && http.Request.HasFormContentType)
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (await phones.ConnectAsync(form["code"].ToString().Trim(), GetName(http)) is { } key)
            {
                http.Response.Cookies.Append(CookieName, key, new()
                {
                    HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(365)
                });
                http.Response.Redirect("/");
                return;
            }

            isWrong = true;
        }

        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentType = "text/html; charset=utf-8";
        await http.Response.WriteAsync(PhoneConnectPage.Create(isWrong));
    }

    /// <summary>The model is in the browser's description, such as "(Linux; Android 14; HONOR X9b)".</summary>
    private static string GetName(HttpContext http)
    {
        var agent = http.Request.Headers.UserAgent.ToString();
        var start = agent.IndexOf("Android", StringComparison.Ordinal);
        if (start < 0)
            return agent.Contains("iPhone", StringComparison.Ordinal) ? "iPhone" : "Other device";

        var end = agent.IndexOfAny([')'], start);
        var parts = agent[start..(end < 0 ? agent.Length : end)].Split(';', StringSplitOptions.TrimEntries);
        var model = parts.Length > 1 ? parts[1].Split(" Build/")[0] : string.Empty;
        return model.Length is 0 or > 40 ? "Android phone" : model;
    }
}

public static class PhoneListener
{
    /// <summary>Adds the encrypted door for phones next to the normal local address. Runs before the app starts.</summary>
    public static void Open(WebApplication app)
    {
        var phones = app.Services.GetRequiredService<IPhoneAccess>();
        if (!phones.IsEnabled)
            return;

        var options = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        // Kestrel ignores the configured addresses as soon as one is added in code, so they are added again here.
        foreach (var url in (app.Configuration["urls"] ?? "http://localhost:5000").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var address = BindingAddress.Parse(url);
            options.ListenLocalhost(address.Port, listen =>
            {
                if (address.Scheme == Uri.UriSchemeHttps)
                    listen.UseHttps();
            });
        }

        var certificate = phones.StartListening();
        options.ListenAnyIP(PhoneAccess.Port, listen => listen.UseHttps(certificate));
    }
}
