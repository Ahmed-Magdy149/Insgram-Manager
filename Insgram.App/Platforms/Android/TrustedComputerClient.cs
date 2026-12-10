using System.Security.Cryptography;
using Android.Net.Http;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace InsgramApp;

/// <summary>
/// The computer uses its own certificate, which no authority signed. The first one is remembered,
/// and from then on only that computer is accepted, so nobody else on the Wi-Fi can take its place.
/// </summary>
public sealed class TrustedComputerClient(WebViewHandler handler) : MauiWebViewClient(handler)
{
    public const int Port = 5195;

    private const string CertificateKey = "Certificate";
    private const string AddressKey = "Address";

    public static void Forget() => Preferences.Remove(CertificateKey);

    public override void OnReceivedSslError(Android.Webkit.WebView? view, Android.Webkit.SslErrorHandler? sslHandler, SslError? error)
    {
        if (IsTrusted(error))
            sslHandler?.Proceed();
        else
            sslHandler?.Cancel();
    }

    private static bool IsTrusted(SslError? error)
    {
        if (error?.Certificate?.X509Certificate?.GetEncoded() is not { } certificate ||
            !Uri.TryCreate(error.Url, UriKind.Absolute, out var url) ||
            url.Host != Preferences.Get(AddressKey, string.Empty) || url.Port != Port)
            return false;

        var current = Convert.ToHexString(SHA256.HashData(certificate));
        var known = Preferences.Get(CertificateKey, string.Empty);
        if (known.Length == 0)
            Preferences.Set(CertificateKey, current);

        return known.Length == 0 || known == current;
    }
}
