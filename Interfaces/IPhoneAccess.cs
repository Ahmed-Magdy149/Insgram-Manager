using System.Security.Cryptography.X509Certificates;

namespace Insgram_Manager.Interfaces;

/// <summary>A phone that was connected with a code. Only a hash of its key is stored.</summary>
public sealed record PhoneDevice(string Id, string Name, string KeyHash, DateTime AddedAt);

/// <summary>
/// Lets phones on the same Wi-Fi open this app. Off until the user turns it on, and every phone needs a code once.
/// The computer itself never needs a code.
/// </summary>
public interface IPhoneAccess
{
    event Action? Changed;

    bool IsEnabled { get; }

    /// <summary>The app opens its door for phones only while it starts, so turning this on needs a restart.</summary>
    bool IsListening { get; }

    IReadOnlyList<PhoneDevice> Devices { get; }

    /// <summary>The code that connects one phone, or null when there is none or it expired.</summary>
    string? Code { get; }

    Task LoadAsync();

    Task SetEnabledAsync(bool isEnabled);

    void CreateCode();

    /// <summary>Returns the key of the new phone, or null when the code is wrong.</summary>
    Task<string?> ConnectAsync(string code, string name);

    PhoneDevice? Find(string? key);

    /// <summary>Cancelled when the phone is removed or the phones are turned off.</summary>
    CancellationToken GetRemovalToken(string deviceId);

    Task RemoveAsync(string deviceId);

    /// <summary>Addresses of this computer that a phone on the same Wi-Fi can open.</summary>
    IReadOnlyList<string> GetAddresses();

    X509Certificate2 StartListening();
}
