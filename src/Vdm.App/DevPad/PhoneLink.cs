using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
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
/// The connection to the phone: the PC's own Wi-Fi, the small web server on it, and the pairing. Runs while a tool
/// that needs the phone is on, and starts again by itself after sleep or a Wi-Fi problem.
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
    private PhoneServer? _server;

    /// <summary>Tells whether a tool is on. The phone sees and can use only those.</summary>
    public Func<string, bool> IsOn { get; set; } = _ => false;
    public PadLayout Pad { get; }
    public PhonePairing Pairing { get; }
    public LinkState State { get; private set; } = LinkState.Off;
    public string Message { get; private set; } = "";
    public string? PhoneName => _saved.PhoneName;
    public string Ssid => _saved.Ssid;
    public string Password { get; }
    /// <summary>The address of the phone page, or null while the link isn't running.</summary>
    public string? Url { get { lock (_gate) return _server == null ? null : $"http://{_server.Address}/"; } }

    /// <summary>Raised on any thread when the state, the phone or the message changed.</summary>
    public event Action? Changed;

    public PhoneLink()
    {
        Pad = new PadLayout(Path.Combine(WindowsIntegration.DataDir, "devpad.json"));
        (_saved, Password) = LoadSaved();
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
            string problem;
            LinkState state = LinkState.Problem;
            try
            {
                // Without the rule Windows would show its own question and block the program when it's closed.
                if (!FirewallRule.IsAllowed())
                {
                    state = LinkState.NeedsPermission;
                    problem = "Windows Firewall must let your phone reach Saathi. This is asked once.";
                }
                else problem = await RunOnceAsync(wake.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { failed = 0; continue; } // turned off, or "try again now"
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

    /// <summary>Runs until the Wi-Fi ends. Returns what went wrong.</summary>
    private async Task<string> RunOnceAsync(CancellationToken ct)
    {
        Set(LinkState.Starting, "Starting the Wi-Fi…");
        if (_newWifi) { Save(); _newWifi = false; } // the phone remembers this Wi-Fi: keep its name and password
        using var wifi = new DirectWifi(Ssid, Password);
        var ip = await wifi.AddressAsync(ct).ConfigureAwait(false);
        if (ip == null) return wifi.Ended.IsCompleted ? await wifi.Ended.ConfigureAwait(false) : "This PC's Wi-Fi can't make its own network.";
        using var server = new PhoneServer(new IPEndPoint(ip, Port), this, Pairing);
        void Show()
        {
            _input.ReleaseAll(); // whatever the last connection held down
            Set(server.PhoneConnected ? LinkState.Connected : LinkState.Waiting, "");
        }
        server.ConnectionChanged += Show;
        lock (_gate) _server = server;
        try
        {
            Show();
            return await wifi.Ended.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            server.ConnectionChanged -= Show;
            _input.ReleaseAll();
            lock (_gate) _server = null;
        }
    }

    // ------------------------------------------------------------------ what the phone asks for

    public object PadForPhone() => new
    {
        tools = ToolCatalog.All.Where(t => IsOn(t.Id)).Select(t => t.Id),
        pages = !IsOn(ToolCatalog.DevPad) ? Array.Empty<object>() : Pad.Pages.Select(p => new { name = p.Name, keys = p.Keys.Select(k => new { id = k.Id, name = k.Name, icon = IconOf(k) }) }).ToArray<object>(),
    };

    public void Input(PhoneInput input) { if (IsOn(ToolCatalog.MouseKeyboard)) _input.Do(input); }

    public Task<(bool Ok, string Message)> PressAsync(string keyId)
    {
        var key = IsOn(ToolCatalog.DevPad) ? Pad.Find(keyId) : null;
        if (key == null) return Task.FromResult((false, "This key is no longer there"));
        var now = DateTime.UtcNow;
        if (_lastPress.TryGetValue(key.Id, out var last) && now - last < TimeSpan.FromMilliseconds(600)) return Task.FromResult((true, ""));
        _lastPress[key.Id] = now;
        return KeyLauncher.OpenAsync(key);
    }

    /// <summary>The key's icon as base64 PNG, or null (the phone then draws the first letter).</summary>
    public string? IconOf(PadKey key)
    {
        if (_icons.TryGetValue(key.Id, out var known) && known.Target == key.Target) return known.Png;
        var png = ShellIcons.Png(key) is { } bytes ? Convert.ToBase64String(bytes) : null;
        _icons[key.Id] = (key.Target, png);
        return png;
    }

    // ------------------------------------------------------------------ saved: Wi-Fi name and password, paired phone

    private sealed class Saved
    {
        public string Ssid { get; set; } = "";
        /// <summary>Encrypted for this Windows user.</summary>
        public string Password { get; set; } = "";
        public string? KeyHash { get; set; }
        public string? PhoneName { get; set; }
    }

    private (Saved, string) LoadSaved()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path)) is { Ssid.Length: > 0 } s)
                return (s, Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.Password), null, DataProtectionScope.CurrentUser)));
        }
        catch (Exception ex) { WindowsIntegration.Log(ex, "phone.json"); } // damaged, or from another PC: make a new Wi-Fi
        const string letters = "abcdefghjkmnpqrstuvwxyz23456789";
        var password = RandomNumberGenerator.GetString(letters, 14);
        var fresh = new Saved
        {
            Ssid = "Saathi-" + RandomNumberGenerator.GetString(letters, 4),
            Password = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser)),
        };
        _newWifi = true;
        return (fresh, password);
    }

    private readonly object _saveGate = new();
    private bool _newWifi;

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
