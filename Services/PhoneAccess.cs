using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Insgram_Manager.Infrastructure;
using Insgram_Manager.Interfaces;

namespace Insgram_Manager.Services;

/// <inheritdoc cref="IPhoneAccess"/>
public sealed class PhoneAccess(ISettingsService settings, ILogger<PhoneAccess> logger) : IPhoneAccess
{
    public const int Port = 5195;

    private const string SettingKey = "Phone.Access";
    private const int MaxWrongCodes = 5;

    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    private sealed record State(bool IsEnabled, List<PhoneDevice> Devices);

    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _open = new();
    private volatile State _state = new(false, []);
    private string? _code;
    private DateTime _codeExpiresAt;
    private int _wrongCodes;

    public event Action? Changed;

    public bool IsEnabled => _state.IsEnabled;

    public bool IsListening { get; private set; }

    public IReadOnlyList<PhoneDevice> Devices => _state.Devices;

    public string? Code => DateTime.UtcNow < _codeExpiresAt ? _code : null;

    public async Task LoadAsync()
    {
        if (await settings.GetAsync<State>(SettingKey) is { Success: true, Data: { } saved })
            _state = saved;
    }

    public async Task SetEnabledAsync(bool isEnabled)
    {
        _code = null;
        await SaveAsync(_state with { IsEnabled = isEnabled });

        if (!isEnabled)
            _state.Devices.ForEach(d => Disconnect(d.Id));
    }

    public void CreateCode()
    {
        lock (_gate)
        {
            _code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
            _codeExpiresAt = DateTime.UtcNow + CodeLifetime;
            _wrongCodes = 0;
        }

        Changed?.Invoke();
    }

    public async Task<string?> ConnectAsync(string code, string name)
    {
        lock (_gate)
        {
            if (!IsEnabled || Code is not { } expected)
                return null;

            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(expected)))
            {
                // Six digits are easy to guess with many tries, so a few wrong ones end the code.
                if (++_wrongCodes >= MaxWrongCodes)
                    _code = null;

                return null;
            }

            // One code connects one phone.
            _code = null;
        }

        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = new PhoneDevice(Guid.NewGuid().ToString("N"), name, Hash(key), DateTime.UtcNow);
        await SaveAsync(_state with { Devices = [.. _state.Devices, device] });

        logger.LogInformation("A phone was connected");
        return key;
    }

    public PhoneDevice? Find(string? key)
    {
        if (!IsEnabled || string.IsNullOrEmpty(key))
            return null;

        var hash = Hash(key);
        return _state.Devices.FirstOrDefault(d => d.KeyHash == hash);
    }

    public CancellationToken GetRemovalToken(string deviceId) => _open.GetOrAdd(deviceId, _ => new()).Token;

    public async Task RemoveAsync(string deviceId)
    {
        await SaveAsync(_state with { Devices = [.. _state.Devices.Where(d => d.Id != deviceId)] });
        Disconnect(deviceId);
    }

    public IReadOnlyList<string> GetAddresses() =>
    [
        .. NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Select(n => n.GetIPProperties())
            .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(p => p.UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Select(a => a.Address.ToString())
            .Distinct()
    ];

    public X509Certificate2 StartListening()
    {
        IsListening = true;

        var path = Path.Combine(AppDataFolder.Root, "phone.pfx");
        if (File.Exists(path))
            return X509CertificateLoader.LoadPkcs12FromFile(path, null);

        // The phone app remembers this certificate the first time, so the password cannot be read on the Wi-Fi.
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Insgram Manager", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        var bytes = created.Export(X509ContentType.Pkcs12);
        Directory.CreateDirectory(AppDataFolder.Root);
        File.WriteAllBytes(path, bytes);
        return X509CertificateLoader.LoadPkcs12(bytes, null);
    }

    private async Task SaveAsync(State state)
    {
        _state = state;
        await settings.SetAsync(SettingKey, state);
        Changed?.Invoke();
    }

    private void Disconnect(string deviceId)
    {
        if (_open.TryRemove(deviceId, out var source))
            source.Cancel();
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
