using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace Glar;

/// <summary>Wi‑Fi networks and Bluetooth: radios, scanning, joining, paired devices.</summary>
internal sealed class Wireless
{
    public sealed record WifiNet(string Ssid, int Bars, bool Secure, WiFiAvailableNetwork Raw);
    public sealed record BtDevice(string Id, string Name, bool Connected);

    public int Version { get; private set; }
    private void Changed() => Version++;

    // ---------------------------------------------------------------- radios

    private Radio? _wifiRadio, _btRadio;
    public bool HasWifi => _wifiRadio is not null;
    public bool HasBluetooth => _btRadio is not null;
    public bool WifiOn => _wifiRadio?.State == RadioState.On;
    public bool BluetoothOn => _btRadio?.State == RadioState.On;

    public async Task InitAsync()
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return;
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind == RadioKind.WiFi) _wifiRadio ??= r;
                else if (r.Kind == RadioKind.Bluetooth) _btRadio ??= r;
            }
            if (_wifiRadio is not null) _wifiRadio.StateChanged += (_, _) => Changed();
            if (_btRadio is not null) _btRadio.StateChanged += (_, _) => { Changed(); _ = RefreshBluetoothAsync(); };
            Changed();
        }
        catch (Exception ex)
        {
            Log.Write($"Radios: {ex.Message}");
        }
    }

    public async Task SetWifiAsync(bool on)
    {
        if (_wifiRadio is null) return;
        try { await _wifiRadio.SetStateAsync(on ? RadioState.On : RadioState.Off); }
        catch (Exception ex) { Log.Write($"Wi‑Fi radio: {ex.Message}"); }
        Changed();
    }

    public async Task SetBluetoothAsync(bool on)
    {
        if (_btRadio is null) return;
        try { await _btRadio.SetStateAsync(on ? RadioState.On : RadioState.Off); }
        catch (Exception ex) { Log.Write($"Bluetooth radio: {ex.Message}"); }
        Changed();
    }

    // ---------------------------------------------------------------- Wi‑Fi

    private WiFiAdapter? _adapter;
    public List<WifiNet> Networks { get; private set; } = new();
    public bool Scanning { get; private set; }
    /// <summary>Windows keeps the network list from apps that may not see the location.</summary>
    public bool NeedsLocation { get; private set; }
    public string? Joining { get; private set; }
    public string? JoinFailed { get; private set; }

    public async Task ScanAsync()
    {
        if (Scanning) return;
        Scanning = true;
        Changed();
        try
        {
            if (_adapter is null)
            {
                if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed) { NeedsLocation = true; return; }
                var all = await WiFiAdapter.FindAllAdaptersAsync();
                _adapter = all.Count > 0 ? all[0] : null;
                if (_adapter is null) return;
            }
            await _adapter.ScanAsync();
            var best = new Dictionary<string, WiFiAvailableNetwork>();
            foreach (var n in _adapter.NetworkReport.AvailableNetworks)
            {
                if (string.IsNullOrEmpty(n.Ssid)) continue;
                if (!best.TryGetValue(n.Ssid, out var b) || n.NetworkRssiInDecibelMilliwatts > b.NetworkRssiInDecibelMilliwatts) best[n.Ssid] = n;
            }
            Networks = best.Values
                .OrderByDescending(n => n.Ssid == App.Status.Ssid)
                .ThenByDescending(n => n.SignalBars)
                .Select(n => new WifiNet(n.Ssid, n.SignalBars,
                    n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None), n))
                .Take(12)
                .ToList();
            NeedsLocation = Networks.Count == 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Wi‑Fi scan: {ex.Message}");
            NeedsLocation = ex is UnauthorizedAccessException;
        }
        finally
        {
            Scanning = false;
            Changed();
        }
    }

    /// <summary>Joins a network: saved and open ones directly, others with the password given.</summary>
    public async Task<bool> JoinAsync(WifiNet net, string? password = null)
    {
        if (_adapter is null) return false;
        Joining = net.Ssid;
        JoinFailed = null;
        Changed();
        try
        {
            var result = password is null
                ? await _adapter.ConnectAsync(net.Raw, WiFiReconnectionKind.Automatic)
                : await _adapter.ConnectAsync(net.Raw, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            bool ok = result.ConnectionStatus == WiFiConnectionStatus.Success;
            // The first try at a secured network is to see if Windows knows it; asking for the password isn't a failure.
            if (!ok && (password is not null || !net.Secure)) JoinFailed = net.Ssid;
            return ok;
        }
        catch (Exception ex)
        {
            Log.Write($"Wi‑Fi join: {ex.Message}");
            JoinFailed = net.Ssid;
            return false;
        }
        finally
        {
            Joining = null;
            Changed();
        }
    }

    public void Disconnect()
    {
        try { _adapter?.Disconnect(); }
        catch (Exception ex) { Log.Write($"Wi‑Fi disconnect: {ex.Message}"); }
        Changed();
    }

    // ---------------------------------------------------------------- Bluetooth

    public List<BtDevice> Devices { get; private set; } = new();

    public async Task RefreshBluetoothAsync()
    {
        try
        {
            var props = new[] { "System.Devices.Aep.IsConnected" };
            var list = new List<BtDevice>();
            var seen = new HashSet<string>();
            foreach (var selector in new[] { BluetoothDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
            {
                foreach (var d in await DeviceInformation.FindAllAsync(selector, props, DeviceInformationKind.AssociationEndpoint))
                {
                    if (string.IsNullOrWhiteSpace(d.Name) || !seen.Add(d.Name)) continue;
                    bool connected = d.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var c) && c is bool b && b;
                    list.Add(new BtDevice(d.Id, d.Name, connected));
                }
            }
            Devices = list.OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Take(8).ToList();
            Changed();
        }
        catch (Exception ex)
        {
            Log.Write($"Bluetooth devices: {ex.Message}");
        }
    }
}
