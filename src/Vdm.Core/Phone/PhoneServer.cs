using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vdm.Core;

/// <summary>What the phone page needs from the app.</summary>
public interface IPhoneHost
{
    /// <summary>The pages and keys to draw, as an object that is sent as JSON.</summary>
    object PadForPhone();

    /// <summary>Opens the key with this id. Returns a short message for the phone.</summary>
    /// <param name="how">"" = as usual, "new" = another window, "close" = close its window.</param>
    Task<(bool Ok, string Message)> PressAsync(string keyId, string how);

    /// <summary>Something from the PC page; only what <see cref="PcActions.OnPcPage"/> allows gets here.</summary>
    /// <param name="value">The volume, 0 to 100.</param>
    void Pc(string action, int value);

    /// <summary>The phone shows its PC page now, or no longer.</summary>
    void Watch(bool on);

    /// <summary>A movement, click or key from the phone. Called one by one, in order: must be quick.</summary>
    void Input(PhoneInput input);
}

/// <summary>
/// The small web server behind the phone page, for every network the PC is on. The page itself is open to anyone on that
/// network; everything else goes over one encrypted WebSocket that must first show the paired key. Without HTTPS it
/// gives only the start page, which helps a new phone to trust the certificate.
/// </summary>
public sealed class PhoneServer : IDisposable
{
    private const int MaxHeader = 16 * 1024, MaxMessage = 8 * 1024, MaxConnections = 16;
    private readonly IPhoneHost _host;
    private readonly PhonePairing _pairing;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly TimeSpan _silence;
    private readonly SslServerAuthenticationOptions _tls;
    private readonly byte[] _root;
    private readonly string _name;
    private Session? _phone;
    private int _connections;

    public int Port { get; }
    /// <summary>The fixed address of the phone page. It stays the same on every network.</summary>
    public string Link => $"https://{_name}/";
    public bool PhoneConnected { get { lock (_gate) return _phone != null; } }

    /// <summary>Raised on a background thread when the paired phone connects or goes away.</summary>
    public event Action? ConnectionChanged;

    /// <param name="silence">A phone that says nothing for this long is gone (the page pings every few seconds).</param>
    public PhoneServer(IPAddress address, int port, PhoneCertificate certificate, IPhoneHost host, PhonePairing pairing, TimeSpan? silence = null)
    {
        _host = host;
        _pairing = pairing;
        _silence = silence ?? TimeSpan.FromSeconds(15);
        _root = certificate.Root;
        _tls = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = SslStreamCertificateContext.Create(certificate.Server, null, offline: true),
            ApplicationProtocols = new() { SslApplicationProtocol.Http11 },
        };
        _listener = new TcpListener(address, port);
        if (address.Equals(IPAddress.IPv6Any)) _listener.Server.DualMode = true; // IPv4 too
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _name = certificate.Host + ":" + Port;
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>Sends the current keys to the phone, after a change on the PC.</summary>
    public void SendPad() => Send(PadMessage);

    /// <summary>Sends something to the phone, when there is one.</summary>
    public void Send(Func<object> message)
    {
        Session? s;
        lock (_gate) s = _phone;
        if (s != null) _ = Task.Run(() => s.SendAsync(message()));
    }

    /// <summary>Disconnects the phone, after it was forgotten on the PC.</summary>
    public void DropPhone()
    {
        Session? s;
        lock (_gate) s = _phone;
        s?.Close();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        DropPhone();
    }

    private object PadMessage() => new { t = "pad", pad = _host.PadForPhone() };

    private async Task AcceptAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (SocketException) when (!_cts.IsCancellationRequested) { continue; }
            catch (Exception) { return; }
            if (Interlocked.Increment(ref _connections) > MaxConnections) { Interlocked.Decrement(ref _connections); client.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { using (client) await HandleAsync(client).ConfigureAwait(false); }
                catch (Exception) { /* the phone went away, or sent something that isn't ours */ }
                finally { Interlocked.Decrement(ref _connections); }
            });
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        client.NoDelay = true;
        Stream stream = client.GetStream();
        string? head;
        bool secure;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var one = new byte[1];
            if (await client.Client.ReceiveAsync(one, SocketFlags.Peek, limit.Token).ConfigureAwait(false) == 0) return;
            secure = one[0] == 0x16; // how every HTTPS connection starts
            if (secure)
            {
                var tls = new SslStream(stream);
                await tls.AuthenticateAsServerAsync(_tls, limit.Token).ConfigureAwait(false);
                stream = tls;
            }
            head = await ReadHeadAsync(stream, limit.Token).ConfigureAwait(false);
        }
        if (head == null) return;
        var lines = head.Split("\r\n");
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int i = line.IndexOf(':');
            if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        string Header(string n) => headers.TryGetValue(n, out var v) ? v : "";

        // A web page on another site must not reach this server through a made-up name (DNS rebinding).
        if (first.Length != 3 || secure && !Header("Host").Equals(_name, StringComparison.OrdinalIgnoreCase)) { await SendAsync(stream, "400 Bad Request", "text/plain", "Bad request"u8.ToArray()).ConfigureAwait(false); return; }
        if (first[0] != "GET") { await SendAsync(stream, "405 Method Not Allowed", "text/plain", "Not allowed"u8.ToArray()).ConfigureAwait(false); return; }

        var path = first[1].Split('?')[0];
        if (!secure) { await StartPageAsync(stream, path).ConfigureAwait(false); return; }
        if (path == "/ws")
        {
            var key = Header("Sec-WebSocket-Key");
            if (key.Length == 0 || !Header("Origin").Equals("https://" + _name, StringComparison.OrdinalIgnoreCase)) { await SendAsync(stream, "403 Forbidden", "text/plain", "Forbidden"u8.ToArray()).ConfigureAwait(false); return; }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"), _cts.Token).ConfigureAwait(false);
            using var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
            await TalkAsync(new Session(ws, client)).ConfigureAwait(false);
            return;
        }
        var (file, type) = path switch
        {
            "/" => ("index.html", "text/html; charset=utf-8"),
            "/app.js" => ("app.js", "text/javascript; charset=utf-8"),
            "/input.js" => ("input.js", "text/javascript; charset=utf-8"),
            "/pc.js" => ("pc.js", "text/javascript; charset=utf-8"),
            "/app.css" => ("app.css", "text/css; charset=utf-8"),
            "/icon.png" => ("icon.png", "image/png"),
            _ => ("", ""),
        };
        if (file.Length == 0) await SendAsync(stream, "404 Not Found", "text/plain", "Not found"u8.ToArray()).ConfigureAwait(false);
        else await SendAsync(stream, "200 OK", type, WebFile(file)).ConfigureAwait(false);
    }

    private Task StartPageAsync(Stream s, string path) => path switch
    {
        "/" => SendAsync(s, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(WebFile("start.html")).Replace("{{LINK}}", Link))),
        "/start.js" => SendAsync(s, "200 OK", "text/javascript; charset=utf-8", WebFile("start.js")),
        "/app.css" => SendAsync(s, "200 OK", "text/css; charset=utf-8", WebFile("app.css")),
        "/icon.png" => SendAsync(s, "200 OK", "image/png", WebFile("icon.png")),
        "/saathi.cer" => SendAsync(s, "200 OK", "application/x-x509-ca-cert", _root),
        _ => SendAsync(s, "404 Not Found", "text/plain", "Not found"u8.ToArray()),
    };

    private static async Task<string?> ReadHeadAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeader];
        int n = 0;
        while (n < buffer.Length)
        {
            int got = await stream.ReadAsync(buffer.AsMemory(n), ct).ConfigureAwait(false);
            if (got == 0) return null;
            n += got;
            int end = buffer.AsSpan(0, n).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.ASCII.GetString(buffer, 0, end);
        }
        return null;
    }

    private async Task SendAsync(Stream s, string status, string type, byte[] body)
    {
        var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-cache\r\nConnection: close\r\n" +
                   "X-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\n" +
                   $"Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src https://{_name} wss://{_name}; base-uri 'none'; form-action 'none'\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token).ConfigureAwait(false);
        await s.WriteAsync(body, _cts.Token).ConfigureAwait(false);
        await s.FlushAsync(_cts.Token).ConfigureAwait(false);
    }

    internal static byte[] WebFile(string name)
    {
        using var s = typeof(PhoneServer).Assembly.GetManifestResourceStream("phone/" + name) ?? throw new FileNotFoundException(name);
        var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    // ------------------------------------------------------------------ the conversation

    private async Task TalkAsync(Session s)
    {
        var buffer = new byte[MaxMessage];
        try
        {
            while (true)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                limit.CancelAfter(_silence);
                int n = 0;
                while (true)
                {
                    var r = await s.Ws.ReceiveAsync(buffer.AsMemory(n), limit.Token).ConfigureAwait(false);
                    if (r.MessageType != WebSocketMessageType.Text) return;
                    n += r.Count;
                    if (r.EndOfMessage) break;
                    if (n == buffer.Length) return; // nothing the page sends is this long
                }
                using var doc = JsonDocument.Parse(buffer.AsMemory(0, n));
                var m = doc.RootElement;
                string Text(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                switch (Text("t"))
                {
                    case "hello":
                        if (s.Known) break;
                        if (_pairing.IsKnown(Text("key"))) { s.Known = true; await WelcomeAsync(s).ConfigureAwait(false); }
                        else await s.SendAsync(new { t = "unknown" }).ConfigureAwait(false);
                        break;
                    case "pair":
                        if (s.Known) break;
                        // The PC now asks "allow this phone?", which takes a while: keep answering the pings.
                        var (code, name) = (Text("code"), Text("name"));
                        _ = Task.Run(() => PairAsync(s, code, name));
                        break;
                    case "press":
                        if (!s.Known) return;
                        var (id, how) = (Text("id"), Text("how"));
                        if (how is not ("" or "new" or "close")) return;
                        // Opening can wait for Windows (an admin question): don't hold up the pings.
                        _ = Task.Run(async () =>
                        {
                            var (ok, message) = await _host.PressAsync(id, how).ConfigureAwait(false);
                            await s.SendAsync(new { t = "done", id, ok, message }).ConfigureAwait(false);
                        });
                        break;
                    case "pc":
                        if (!s.Known || !PcActions.OnPcPage(Text("a"))) return;
                        int value = m.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? (int)Math.Clamp(d, 0, 100) : -1;
                        if (Text("a") == "volume" && value < 0) return;
                        _host.Pc(Text("a"), value);
                        break;
                    case "watch":
                        if (!s.Known) return;
                        _host.Watch(m.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True);
                        break;
                    case "ping":
                        await s.SendAsync(new { t = "pong" }).ConfigureAwait(false);
                        break;
                    default:
                        // Before pairing, or not one of ours: end the conversation.
                        if (!s.Known || PhoneInput.Read(m) is not { } input) return;
                        bool current;
                        lock (_gate) current = _phone == s; // not one that was just forgotten or replaced
                        if (current) _host.Input(input);
                        break;
                }
            }
        }
        finally
        {
            bool was;
            lock (_gate) { s.Closed = true; was = _phone == s; if (was) _phone = null; }
            s.Close();
            if (was) ConnectionChanged?.Invoke();
        }
    }

    private async Task PairAsync(Session s, string code, string name)
    {
        var (key, why) = await _pairing.TryPairAsync(code, name).ConfigureAwait(false);
        if (key == null) { await s.SendAsync(new { t = "refused", why }).ConfigureAwait(false); return; }
        s.Known = true;
        await s.SendAsync(new { t = "paired", key }).ConfigureAwait(false);
        await WelcomeAsync(s).ConfigureAwait(false);
    }

    private async Task WelcomeAsync(Session s)
    {
        Session? old;
        lock (_gate)
        {
            if (s.Closed) return;
            old = _phone;
            _phone = s;
        }
        old?.Close(); // the same phone again (Safari and the Home Screen), or one that was replaced
        ConnectionChanged?.Invoke();
        await s.SendAsync(PadMessage()).ConfigureAwait(false);
    }

    private sealed class Session
    {
        private readonly SemaphoreSlim _sending = new(1, 1);
        private readonly TcpClient _client;
        public WebSocket Ws { get; }
        public volatile bool Known;
        public bool Closed; // under the server's _gate
        public Session(WebSocket ws, TcpClient client) { Ws = ws; _client = client; }

        public async Task SendAsync(object message)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            await _sending.WaitAsync().ConfigureAwait(false);
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await Ws.SendAsync(bytes, WebSocketMessageType.Text, true, limit.Token).ConfigureAwait(false);
            }
            catch (Exception) { Close(); }
            finally { _sending.Release(); }
        }

        public void Close()
        {
            try { _client.Close(); } catch (Exception) { }
        }
    }
}
