using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Vdm.Core.Tests;

public sealed class PhoneTests : IDisposable
{
    private sealed class FakePc : IPhoneHost
    {
        public readonly List<string> Pressed = new();
        public TimeSpan Slow;
        public readonly System.Collections.Concurrent.ConcurrentQueue<PhoneInput> Inputs = new();
        public void Input(PhoneInput i) => Inputs.Enqueue(i);
        public object PadForPhone() => new { pages = new[] { new { name = "Home", keys = new[] { new { id = "k1", name = "Editor" } } } } };
        public async Task<(bool Ok, string Message)> PressAsync(string id)
        {
            await Task.Delay(Slow);
            lock (Pressed) Pressed.Add(id);
            return id == "k1" ? (true, "") : (false, "This key is no longer there");
        }
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("vdm-phone-").FullName;
    private readonly FakePc _pc = new();
    private readonly PhonePairing _pairing = new() { Approve = _ => Task.FromResult(true) };
    private readonly PhoneServer _server;
    private string Origin => "http://" + _server.Address;

    public PhoneTests() => _server = new PhoneServer(new IPEndPoint(IPAddress.Loopback, 0), _pc, _pairing);

    public void Dispose() { _server.Dispose(); Directory.Delete(_dir, true); }

    private async Task<ClientWebSocket> OpenAsync(string? origin = null)
    {
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", origin ?? Origin);
        using var limit = new CancellationTokenSource(5000);
        await ws.ConnectAsync(new Uri($"ws://{_server.Address}/ws"), limit.Token);
        return ws;
    }

    private static Task SendAsync(ClientWebSocket ws, object m) =>
        ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(m), WebSocketMessageType.Text, true, default);

    /// <summary>The next message, or null when the server closed the connection.</summary>
    private static async Task<JsonElement?> NextAsync(ClientWebSocket ws)
    {
        var buffer = new byte[64 * 1024];
        using var limit = new CancellationTokenSource(5000);
        try
        {
            var r = await ws.ReceiveAsync(buffer, limit.Token);
            return r.MessageType == WebSocketMessageType.Text ? JsonDocument.Parse(buffer.AsMemory(0, r.Count)).RootElement.Clone() : null;
        }
        catch (WebSocketException) { return null; }
    }

    private static string Kind(JsonElement? m) => m?.GetProperty("t").GetString() ?? "closed";

    private async Task<(ClientWebSocket Ws, string Key)> PairAsync()
    {
        var ws = await OpenAsync();
        await SendAsync(ws, new { t = "pair", code = _pairing.BeginCode(), name = "iPhone" });
        var m = await NextAsync(ws);
        Assert.Equal("paired", Kind(m));
        Assert.Equal("pad", Kind(await NextAsync(ws)));
        return (ws, m!.Value.GetProperty("key").GetString()!);
    }

    private async Task<string> RawAsync(string request)
    {
        using var c = new TcpClient();
        await c.ConnectAsync(_server.Address);
        await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request));
        using var r = new StreamReader(c.GetStream());
        return await r.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("/", "text/html")]
    [InlineData("/app.js", "text/javascript")]
    [InlineData("/input.js", "text/javascript")]
    [InlineData("/app.css", "text/css")]
    [InlineData("/icon.png", "image/png")]
    public async Task ServesThePhonePage(string path, string type)
    {
        using var http = new HttpClient();
        using var r = await http.GetAsync(Origin + path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(type, r.Content.Headers.ContentType!.MediaType);
        Assert.Contains("default-src 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.NotEmpty(await r.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task RefusesOtherAddressesNamesAndMethods()
    {
        var a = _server.Address;
        Assert.StartsWith("HTTP/1.1 404", await RawAsync($"GET /../settings.json HTTP/1.1\r\nHost: {a}\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400", await RawAsync("GET / HTTP/1.1\r\nHost: evil.example\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 405", await RawAsync($"POST / HTTP/1.1\r\nHost: {a}\r\n\r\n"));
        await Assert.ThrowsAsync<WebSocketException>(() => OpenAsync("http://evil.example"));
    }

    [Fact]
    public async Task MouseAndKeyboardArriveInOrderFromThePairedPhoneOnly()
    {
        using (var stranger = await OpenAsync())
        {
            await SendAsync(stranger, new { t = "text", s = "hello" });
            Assert.Equal("closed", Kind(await NextAsync(stranger)));
        }
        Assert.Empty(_pc.Inputs);

        var (ws, _) = await PairAsync();
        for (int i = 0; i < 50; i++) await SendAsync(ws, new { t = "move", x = i, y = 0 });
        await SendAsync(ws, new { t = "button", b = "left", down = true });
        await SendAsync(ws, new { t = "ping" });
        Assert.Equal("pong", Kind(await NextAsync(ws)));
        Assert.Equal(51, _pc.Inputs.Count);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => (double)i), _pc.Inputs.Take(50).Select(i => i.X));
        Assert.Equal(InputKind.Button, _pc.Inputs.Last().Kind);

        await SendAsync(ws, new { t = "key", k = "made-up" });
        Assert.Equal("closed", Kind(await NextAsync(ws)));
        Assert.Equal(51, _pc.Inputs.Count);
    }

    [Fact]
    public async Task APhoneThatIsntPairedCanOpenNothing()
    {
        using var ws = await OpenAsync();
        await SendAsync(ws, new { t = "hello", key = "made-up" });
        Assert.Equal("unknown", Kind(await NextAsync(ws)));
        await SendAsync(ws, new { t = "press", id = "k1" });
        Assert.Equal("closed", Kind(await NextAsync(ws)));
        Assert.Empty(_pc.Pressed);
        Assert.False(_server.PhoneConnected);
    }

    [Fact]
    public async Task PairedPhoneOpensAKeyAndComesBackWithItsKey()
    {
        var (first, key) = await PairAsync();
        first.Dispose();
        using var ws = await OpenAsync();
        await SendAsync(ws, new { t = "hello", key });
        Assert.Equal("pad", Kind(await NextAsync(ws)));
        Assert.True(_server.PhoneConnected);
        await SendAsync(ws, new { t = "press", id = "k1" });
        var done = await NextAsync(ws);
        Assert.Equal("done", Kind(done));
        Assert.True(done!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { "k1" }, _pc.Pressed);
    }

    [Fact]
    public async Task PingsAreAnsweredWhileThePcIsAskingOrOpening()
    {
        var answer = new TaskCompletionSource<bool>();
        _pairing.Approve = _ => answer.Task;
        using var ws = await OpenAsync();
        await SendAsync(ws, new { t = "pair", code = _pairing.BeginCode(), name = "iPhone" });
        await SendAsync(ws, new { t = "ping" });
        Assert.Equal("pong", Kind(await NextAsync(ws)));
        answer.SetResult(true);
        Assert.Equal("paired", Kind(await NextAsync(ws)));
        Assert.Equal("pad", Kind(await NextAsync(ws)));
        _pc.Slow = TimeSpan.FromMilliseconds(400);
        await SendAsync(ws, new { t = "press", id = "k1" });
        await SendAsync(ws, new { t = "ping" });
        Assert.Equal("pong", Kind(await NextAsync(ws)));
        Assert.Equal("done", Kind(await NextAsync(ws)));
    }

    [Fact]
    public async Task APhoneThatReconnectsWhileThePcAsksStillGetsIn()
    {
        var answer = new TaskCompletionSource<bool>();
        int asked = 0;
        _pairing.Approve = _ => { asked++; return answer.Task; };
        var code = _pairing.BeginCode();
        var first = await OpenAsync();
        await SendAsync(first, new { t = "pair", code, name = "iPhone" });
        await SendAsync(first, new { t = "ping" });
        Assert.Equal("pong", Kind(await NextAsync(first)));
        while (Volatile.Read(ref asked) == 0) await Task.Delay(10);
        first.Dispose();
        using var other = await OpenAsync();
        await SendAsync(other, new { t = "pair", code = "SOMEONE2", name = "Other" });
        Assert.Equal("refused", Kind(await NextAsync(other)));
        using var again = await OpenAsync();
        await SendAsync(again, new { t = "pair", code, name = "iPhone" });
        await SendAsync(again, new { t = "ping" });
        Assert.Equal("pong", Kind(await NextAsync(again)));
        await Task.Delay(100);
        answer.SetResult(true);
        var m = await NextAsync(again);
        Assert.Equal("paired", Kind(m));
        Assert.Equal("pad", Kind(await NextAsync(again)));
        Assert.True(_pairing.IsKnown(m!.Value.GetProperty("key").GetString()));
        Assert.Equal(1, asked);
        Assert.Null((await _pairing.TryPairAsync(code, "iPhone")).Key); // used up now
    }

    [Fact]
    public async Task NotAllowedOnThePcMeansNoKey()
    {
        _pairing.Approve = _ => Task.FromResult(false);
        using var ws = await OpenAsync();
        await SendAsync(ws, new { t = "pair", code = _pairing.BeginCode(), name = "iPhone" });
        Assert.Equal("refused", Kind(await NextAsync(ws)));
        Assert.False(_pairing.HasPhone);
    }

    [Fact]
    public async Task TheCodeWorksOnceAndStopsAfterWrongTries()
    {
        var code = _pairing.BeginCode();
        Assert.NotNull((await _pairing.TryPairAsync(code.ToLowerInvariant(), "iPhone")).Key);
        Assert.Null((await _pairing.TryPairAsync(code, "iPhone")).Key);
        code = _pairing.BeginCode();
        for (int i = 0; i < PhonePairing.MaxWrongCodes; i++) Assert.Null((await _pairing.TryPairAsync("WRONG", "x")).Key);
        Assert.Null((await _pairing.TryPairAsync(code, "iPhone")).Key);
        _pairing.BeginCode();
        _pairing.EndCode();
        Assert.Null((await _pairing.TryPairAsync("", "x")).Key);
        var old = new PhonePairing(codeLife: TimeSpan.FromMilliseconds(-1)) { Approve = _ => Task.FromResult(true) };
        Assert.Null((await old.TryPairAsync(old.BeginCode(), "x")).Key);
    }

    [Fact]
    public async Task ASecondPhoneReplacesTheFirstAndForgetLetsNobodyIn()
    {
        string? saved = null;
        _pairing.Changed += (hash, _) => saved = hash;
        var (ws1, key1) = await PairAsync();
        var (ws2, key2) = await PairAsync();
        Assert.Equal("closed", Kind(await NextAsync(ws1)));
        Assert.False(_pairing.IsKnown(key1));
        Assert.True(new PhonePairing(saved).IsKnown(key2)); // still paired after a restart
        Assert.DoesNotContain(key2, saved);
        _pairing.Forget();
        _server.DropPhone();
        Assert.Equal("closed", Kind(await NextAsync(ws2)));
        Assert.False(_pairing.IsKnown(key2));
        Assert.Null(saved);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"t":"run","path":"C:\\Windows\\System32\\calc.exe"}""")]
    [InlineData("""[1,2]""")]
    public async Task StrangeMessagesEndTheConnection(string text)
    {
        var (ws, _) = await PairAsync();
        await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);
        Assert.Equal("closed", Kind(await NextAsync(ws)));
        Assert.Empty(_pc.Pressed);
        (await PairAsync()).Ws.Dispose(); // the server goes on
    }

    [Fact]
    public async Task ASilentPhoneCountsAsGone()
    {
        using var server = new PhoneServer(new IPEndPoint(IPAddress.Loopback, 0), _pc, _pairing, TimeSpan.FromMilliseconds(300));
        var gone = new TaskCompletionSource();
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", "http://" + server.Address);
        await ws.ConnectAsync(new Uri($"ws://{server.Address}/ws"), default);
        await SendAsync(ws, new { t = "pair", code = _pairing.BeginCode(), name = "iPhone" });
        await NextAsync(ws);
        await NextAsync(ws);
        server.ConnectionChanged += () => { if (!server.PhoneConnected) gone.TrySetResult(); };
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void PadIsSavedAndCleaned()
    {
        var path = Path.Combine(_dir, "devpad.json");
        var pad = new PadLayout(path);
        Assert.Equal("Home", Assert.Single(pad.Pages).Name);
        int changes = 0;
        pad.Changed += () => changes++;
        pad.Update(p => p[0].Keys.AddRange(new[]
        {
            new PadKey { Id = "same", Name = "  Site  ", Kind = PadKinds.Web, Target = "https://example.com" },
            new PadKey { Id = "same", Name = "", Kind = PadKinds.App, Target = "Some.App", Program = @"C:\a.exe" },
            new PadKey { Name = "Bad address", Kind = PadKinds.Web, Target = "javascript:alert(1)" },
            new PadKey { Name = "Bad kind", Kind = "command", Target = "format c:" },
            new PadKey { Name = "Bad path", Kind = PadKinds.File, Target = "calc.exe" },
        }));
        Assert.Equal(1, changes);
        var keys = Assert.Single(new PadLayout(path).Pages).Keys;
        Assert.Equal(new[] { "Site", "Key" }, keys.Select(k => k.Name));
        Assert.NotEqual(keys[0].Id, keys[1].Id);
        Assert.Equal(@"C:\a.exe", new PadLayout(path).Find(keys[1].Id)!.Program);
        Assert.Null(pad.Find("nothing"));
        pad.Pages[0].Keys.Clear(); // a copy: the pad itself stays
        Assert.Equal(2, pad.Pages[0].Keys.Count);
    }

    [Fact]
    public void ADamagedPadFileIsKept()
    {
        var path = Path.Combine(_dir, "devpad.json");
        File.WriteAllText(path, "{ broken");
        var pad = new PadLayout(path);
        Assert.Empty(Assert.Single(pad.Pages).Keys);
        Assert.Equal("{ broken", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "*.damaged-*"))));
    }
}
