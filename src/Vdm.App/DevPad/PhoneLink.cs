using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Vdm.Core;

namespace Vdm.App;

internal enum LinkState { Off, NeedsPermission, Starting, Waiting, Connected, Problem }

/// <summary>
/// The connection to the phone over the Wi-Fi both are on: the small web server and the pairing. Runs while a tool
/// that needs the phone is on, and goes on by itself when the PC changes to another network.
/// </summary>
internal sealed class PhoneLink : IPhoneHost, IDisposable
{
    public static int Port => AppInfo.TestDir == null ? 47800 : 47801;

    private readonly string _path = Path.Combine(WindowsIntegration.DataDir, "phone.json");
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, (string Target, string? Png)> _icons = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastPress = new();
    private readonly Saved _saved;
    private readonly InputSender _input = new();
    private CancellationTokenSource? _run;
    private CancellationTokenSource? _wake;
    private volatile PhoneServer? _server;

    /// <summary>Tells whether a tool is on. The phone sees and can use only those.</summary>
    public Func<string, bool> IsOn { get; set; } = _ => false;
    public PadLayout Pad { get; }
    public KeyRunner Runner { get; }
    /// <summary>For the PC page.</summary>
    public DownloadManager? Downloads { get; set; }
    private readonly PcStatus _pc = new();
    private volatile bool _watching;
    private volatile string _shownOpen = "";
    public PhonePairing Pairing { get; }
    public LinkState State { get; private set; } = LinkState.Off;
    public string Message { get; private set; } = "";
    public string? PhoneName => _saved.PhoneName;
    /// <summary>The fixed address of the phone page, the same on every network. Null while the link isn't running.</summary>
    public string? Link => _server?.Link;
    /// <summary>Where a new phone starts, on the network of this moment. Null when there is no network.</summary>
    public string? StartUrl => _server is { } s && NetworkAddress() is { } ip ? $"http://{ip}:{s.Port}/" : null;

    /// <summary>Raised on any thread when the state, the phone or the message changed.</summary>
    public event Action? Changed;

    public PhoneLink()
    {
        Pad = new PadLayout(Path.Combine(WindowsIntegration.DataDir, "devpad.json"));
        Runner = new KeyRunner(Pad, _input);
        Runner.Failed += text => _server?.Send(() => new { t = "note", text });
        _saved = LoadSaved();
        Pairing = new PhonePairing(_saved.KeyHash);
        Pairing.Changed += (hash, name) =>
        {
            _saved.KeyHash = hash;
            _saved.PhoneName = name;
            Save();
            Changed?.Invoke();
        };
        Pad.Changed += () => _server?.SendPad();
        SystemEvents.PowerModeChanged += OnPower;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_run != null) return;
            _run = new CancellationTokenSource();
            var ct = _run.Token;
            _ = Task.Run(() => RunAsync(ct));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? run;
        lock (_gate) { run = _run; _run = null; }
        if (run == null) return;
        run.Cancel();
        Set(LinkState.Off, "");
    }

    /// <summary>A tool was turned on or off while the link keeps running for another one.</summary>
    public void ToolsChanged()
    {
        if (!IsOn(ToolCatalog.MouseKeyboard)) _input.ReleaseAll();
        _server?.SendPad();
        Changed?.Invoke();
    }

    /// <summary>Tries again now, for example after the firewall rule was added.</summary>
    public void Retry() { lock (_gate) try { _wake?.Cancel(); } catch (ObjectDisposedException) { /* between two tries */ } }

    public void Forget()
    {
        Pairing.Forget();
        _server?.DropPhone();
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPower;
        Stop();
        _input.Dispose();
    }

    private void OnPower(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Retry(); }

    private void Set(LinkState state, string message)
    {
        State = state;
        Message = message;
        Changed?.Invoke();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        int failed = 0;
        while (!ct.IsCancellationRequested)
        {
            using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_gate) _wake = wake;
            var began = DateTime.UtcNow;
            string problem = "";
            LinkState state = LinkState.Problem;
            try
            {
                // Without the rule Windows would show its own question and block the program when it's closed.
                if (!FirewallRule.IsAllowed())
                {
                    state = LinkState.NeedsPermission;
                    problem = "Windows Firewall must let your phone reach Saathi. This is asked once.";
                }
                else await RunOnceAsync(wake.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { failed = 0; continue; } // turned off, or "try again now"
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse) { problem = $"Another program uses port {Port}."; }
            catch (Exception ex)
            {
                WindowsIntegration.Log(ex, "Phone link");
                problem = "The phone link stopped: " + ex.Message;
            }
            if (ct.IsCancellationRequested) return;
            Set(state, problem);
            failed = DateTime.UtcNow - began > TimeSpan.FromMinutes(1) ? 1 : failed + 1;
            var wait = state == LinkState.NeedsPermission ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(Math.Min(60, 5 * failed));
            try { await Task.Delay(wait, wake.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { failed = 0; }
        }
    }

    /// <summary>Runs until it is cancelled.</summary>
    private async Task RunOnceAsync(CancellationToken ct)
    {
        Set(LinkState.Starting, "One moment…");
        using var certificate = Certificate();
        // On every network the PC is on, now and later. The firewall rule lets in only devices on the same network.
        using var server = new PhoneServer(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, Port, certificate, this, Pairing);
        void Show()
        {
            if (server.PhoneConnected) Set(LinkState.Connected, "");
            else if (NetworkAddress() == null) Set(LinkState.Problem, "This PC isn't connected to a Wi-Fi or network.");
            else Set(LinkState.Waiting, "");
        }
        void PhoneChanged()
        {
            _input.ReleaseAll(); // whatever the last connection held down
            _watching = false;
            _shownOpen = "";
            Show();
        }
        void NetworkChanged(object? sender, EventArgs e) => Show();
        server.ConnectionChanged += PhoneChanged;
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        _server = server;
        try
        {
            Show();
            while (true)
            {
                await Task.Delay(_watching ? 1500 : 2500, ct).ConfigureAwait(false);
                if (!server.PhoneConnected || !IsOn(ToolCatalog.DevPad)) continue;
                try { Report(server); }
                catch (Exception ex) when (ex is not OperationCanceledException) { WindowsIntegration.Log(ex, "Phone status"); }
            }
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= NetworkChanged;
            server.ConnectionChanged -= PhoneChanged;
            _server = null;
            _input.ReleaseAll();
        }
    }

    /// <summary>This PC's address on the network it reaches the router through; Wi-Fi first, because the phone is there.</summary>
    private static IPAddress? NetworkAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp))
                .Where(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."));
        }
        catch (NetworkInformationException) { return null; } // the network is changing right now
    }

    /// <summary>The saved certificate, or a new one when the PC has another name now or the old one runs out.</summary>
    private PhoneCertificate Certificate()
    {
        var name = Dns.GetHostName().ToLowerInvariant() + ".local";
        if (_saved.Certificate is { Length: > 0 } text)
        {
            try
            {
                var old = PhoneCertificate.Load(ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser));
                if (old.IsGoodFor(name, DateTimeOffset.Now)) return old;
                old.Dispose();
            }
            catch (Exception ex) { WindowsIntegration.Log(ex, "Phone certificate"); } // damaged, or from another PC
        }
        var made = PhoneCertificate.Create(name, DateTimeOffset.Now);
        _saved.Certificate = Convert.ToBase64String(ProtectedData.Protect(made.Save(), null, DataProtectionScope.CurrentUser));
        if (Pairing.HasPhone) Pairing.Forget(); // the phone must be set up again for it (this saves too)
        else Save();
        return made;
    }

    // ------------------------------------------------------------------ what the phone asks for

    public object PadForPhone() => new
    {
        tools = ToolCatalog.All.Where(t => t.OnPhone && IsOn(t.Id)).Select(t => t.Id),
        pages = !IsOn(ToolCatalog.DevPad) ? Array.Empty<object>() : Pad.Pages.Select(p => new { name = p.Name, keys = p.Keys.Select(k => new { id = k.Id, name = k.Name, icon = IconOf(k), emoji = PadLooks.Emoji(k), color = k.Color, windows = KeyLauncher.HasWindows(k), ask = k.Kind == PadKinds.Action && PcActions.Find(k.Target)?.Ask == true }) }).ToArray<object>(),
    };

    public void Input(PhoneInput input) { if (IsOn(ToolCatalog.MouseKeyboard)) _input.Do(input); }

    /// <summary>Tells the phone which apps are open, and the numbers of its PC page while that is shown.</summary>
    private void Report(PhoneServer server)
    {
        var open = KeyLauncher.OpenKeys(Pad.Pages.SelectMany(p => p.Keys));
        var text = string.Join(' ', open);
        if (text != _shownOpen)
        {
            _shownOpen = text;
            server.Send(() => new { t = "open", ids = open });
        }
        if (_watching) SendPc(server);
    }

    private void SendPc(PhoneServer server)
    {
        object pc;
        lock (_pc) pc = _pc.Read();
        var items = Downloads?.Items.Where(d => d.Status != DownloadStatus.Completed).ToList() ?? new();
        server.Send(() => new
        {
            t = "pc", pc,
            downloads = items.OrderByDescending(d => d.Status.IsActive()).Take(5).Select(d => new { name = d.FileName, percent = Math.Round(d.Progress), status = d.Status.IsActive() ? d.SpeedText : d.StatusText }),
            more = Math.Max(0, items.Count - 5),
            running = items.Any(d => d.Status.IsActive()),
        });
    }

    public void Watch(bool on)
    {
        _watching = on && IsOn(ToolCatalog.DevPad);
        if (_watching && _server is { } s) _ = Task.Run(() => SendPc(s));
    }

    public void Pc(string action, int value)
    {
        if (!IsOn(ToolCatalog.DevPad)) return;
        switch (action)
        {
            case "volume": PcStatus.SetVolume(value); return;
            case "pause": Downloads?.PauseAll(); break;
            case "resume": Downloads?.ResumeAll(); break;
            default: Runner.DoAction(action); break;
        }
        if (_server is { } s) _ = Task.Delay(250).ContinueWith(_ => SendPc(s));
    }

    public Task<(bool Ok, string Message)> PressAsync(string keyId, string how)
    {
        var key = IsOn(ToolCatalog.DevPad) ? Pad.Find(keyId) : null;
        if (key == null) return Task.FromResult((false, "This key is no longer there"));
        var now = DateTime.UtcNow;
        if (_lastPress.TryGetValue(key.Id, out var last) && now - last < TimeSpan.FromMilliseconds(600)) return Task.FromResult((true, ""));
        _lastPress[key.Id] = now;
        return Runner.RunAsync(key, how);
    }

    /// <summary>The key's icon as base64 PNG, or null (the phone then draws the first letter).</summary>
    public string? IconOf(PadKey key)
    {
        if (_icons.TryGetValue(key.Id, out var known) && known.Target == key.Target) return known.Png;
        var png = ShellIcons.Png(key) is { } bytes ? Convert.ToBase64String(bytes) : null;
        _icons[key.Id] = (key.Target, png);
        return png;
    }

    // ------------------------------------------------------------------ saved: certificate and paired phone

    private sealed class Saved
    {
        /// <summary>With its private key, encrypted for this Windows user.</summary>
        public string? Certificate { get; set; }
        public string? KeyHash { get; set; }
        public string? PhoneName { get; set; }
    }

    private Saved LoadSaved()
    {
        try { if (File.Exists(_path) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path)) is { } s) return s; }
        catch (Exception ex) { WindowsIntegration.Log(ex, "phone.json"); } // damaged: the phone is connected again
        return new Saved();
    }

    private readonly object _saveGate = new();

    private void Save()
    {
        lock (_saveGate)
        {
            Directory.CreateDirectory(WindowsIntegration.DataDir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_saved, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, true);
        }
    }

}
