using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

namespace Vdm.App;

/// <summary>
/// The PC's own small Wi-Fi (Wi-Fi Direct in "legacy" mode, which phones join like any other Wi-Fi). It runs next to
/// the normal Wi-Fi connection. Windows gives the phone its address.
/// </summary>
internal sealed class DirectWifi : IDisposable
{
    private readonly WiFiDirectAdvertisementPublisher _publisher = new();
    private readonly WiFiDirectConnectionListener _listener = new();
    private readonly ConcurrentDictionary<string, WiFiDirectDevice> _devices = new(); // a phone is dropped when its object is collected
    private readonly TaskCompletionSource<string> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _disposed;

    /// <summary>Completes with the reason when Windows stops the Wi-Fi.</summary>
    public Task<string> Ended => _ended.Task;

    public DirectWifi(string ssid, string password)
    {
        _listener.ConnectionRequested += OnConnectionRequested;
        _publisher.StatusChanged += (_, e) =>
        {
            if (e.Status == WiFiDirectAdvertisementPublisherStatus.Aborted)
                _ended.TrySetResult(e.Error switch
                {
                    WiFiDirectError.RadioNotAvailable => "Wi-Fi is turned off on this PC.",
                    WiFiDirectError.ResourceInUse => "Another program is using the Wi-Fi (is Mobile hotspot on?).",
                    _ => "Windows stopped the Wi-Fi.",
                });
            else if (e.Status == WiFiDirectAdvertisementPublisherStatus.Stopped) _ended.TrySetResult("The Wi-Fi stopped.");
        };
        _publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;
        var legacy = _publisher.Advertisement.LegacySettings;
        legacy.IsEnabled = true;
        legacy.Ssid = ssid;
        legacy.Passphrase = new PasswordCredential { Password = password };
        _publisher.Start();
    }

    private async void OnConnectionRequested(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs e)
    {
        try
        {
            var id = e.GetConnectionRequest().DeviceInformation.Id;
            var device = await WiFiDirectDevice.FromIdAsync(id);
            if (device == null) return;
            if (_disposed) { device.Dispose(); return; }
            _devices[id] = device;
            device.ConnectionStatusChanged += (d, _) =>
            {
                if (d.ConnectionStatus == WiFiDirectConnectionStatus.Disconnected) _devices.TryRemove(id, out var _);
            };
        }
        catch (Exception ex) { WindowsIntegration.Log(ex, "Phone Wi-Fi"); }
    }

    /// <summary>The PC's address on its own Wi-Fi, once Windows has set it up. Null when that takes too long.</summary>
    public async Task<IPAddress?> AddressAsync(CancellationToken ct)
    {
        for (int i = 0; i < 80 && !Ended.IsCompleted; i++)
        {
            var found = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.Description.Contains("Wi-Fi Direct Virtual Adapter") && n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."));
            if (found != null) return found;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _listener.ConnectionRequested -= OnConnectionRequested;
        foreach (var d in _devices.Values) try { d.Dispose(); } catch (Exception) { }
        _devices.Clear();
        try { _publisher.Stop(); } catch (Exception) { }
    }
}
