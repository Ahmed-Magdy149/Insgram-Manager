using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Insgram_Manager.Infrastructure;

/// <summary>
/// The address of the app on this computer. The pages run here even when a phone shows them,
/// so their live updates must not go through the phone's address.
/// </summary>
public sealed class LocalAddress(IServer server)
{
    public Uri Hub => new(Root, "/hubs/notifications");

    private Uri Root => server.Features.Get<IServerAddressesFeature>()!.Addresses
        .Select(a => new Uri(a.Replace("//+", "//localhost").Replace("//*", "//localhost")))
        .Where(u => u.IsLoopback)
        .OrderByDescending(u => u.Scheme == Uri.UriSchemeHttps)
        .First();
}
