using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Vdm.Core.Tests;

/// <summary>Small local HTTP server for tests: optional Range support, throttling, failures, chunked replies.</summary>
public sealed class TestServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, byte[]> _files = new();
    private int _failuresLeft;

    public string BaseUrl { get; }
    /// <summary>The same server under another host name, to test that cookies stay with their own site.</summary>
    public string OtherHostUrl { get; }
    /// <summary>When set, files are only served if the request has this cookie (name=value).</summary>
    public string? RequireCookie { get; set; }
    /// <summary>Answer a range from byte 0 with the whole file (200) and Accept-Ranges, like some CDNs.</summary>
    public bool WholeFileForRangeFromZero { get; set; }
    public ConcurrentQueue<(string Host, string? Cookie)> CookiesSeen { get; } = new();
    private readonly Dictionary<string, string> _redirects = new();
    public bool SupportRange { get; set; } = true;
    public bool Chunked { get; set; }
    /// <summary>Bytes per second per connection; 0 = full speed.</summary>
    public int ThrottleBytesPerSecond { get; set; }
    public string? ContentDisposition { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public int StatusOverride { get; set; }
    public ConcurrentQueue<string?> RangeHeaders { get; } = new();
    public int Requests;
    public int ConcurrentNow;
    public int MaxConcurrent;
    public long BytesServed;

    public TestServer()
    {
        int port;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        BaseUrl = $"http://127.0.0.1:{port}/";
        OtherHostUrl = $"http://localhost:{port}/";
        _listener.Prefixes.Add(BaseUrl);
        _listener.Prefixes.Add(OtherHostUrl);
        _listener.Start();
        _ = Task.Run(LoopAsync);
    }

    public string AddFile(string path, byte[] data)
    {
        lock (_files) _files["/" + path] = data;
        return BaseUrl + path;
    }

    public void AddRedirect(string path, string target) { lock (_files) _redirects["/" + path] = target; }

    public void FailNext(int count) => Interlocked.Exchange(ref _failuresLeft, count);

    public static byte[] RandomBytes(int n, int seed = 42)
    {
        var b = new byte[n];
        new Random(seed).NextBytes(b);
        return b;
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        Interlocked.Increment(ref Requests);
        int now = Interlocked.Increment(ref ConcurrentNow);
        int seen;
        while (now > (seen = MaxConcurrent) && Interlocked.CompareExchange(ref MaxConcurrent, now, seen) != seen) { }
        var resp = ctx.Response;
        try
        {
            if (Interlocked.Decrement(ref _failuresLeft) >= 0)
            {
                resp.StatusCode = 503;
                resp.Close();
                return;
            }
            if (StatusOverride != 0)
            {
                resp.StatusCode = StatusOverride;
                resp.Close();
                return;
            }
            CookiesSeen.Enqueue((ctx.Request.Url!.Host, ctx.Request.Headers["Cookie"]));
            string? redirect;
            lock (_files) _redirects.TryGetValue(ctx.Request.Url!.AbsolutePath, out redirect);
            if (redirect != null)
            {
                resp.StatusCode = 302;
                resp.RedirectLocation = redirect;
                resp.Close();
                return;
            }
            if (RequireCookie != null && !(ctx.Request.Headers["Cookie"] ?? "").Split(';').Select(c => c.Trim()).Contains(RequireCookie))
            {
                resp.StatusCode = 403;
                resp.Close();
                return;
            }
            byte[]? data;
            lock (_files) _files.TryGetValue(ctx.Request.Url!.AbsolutePath, out data);
            if (data == null)
            {
                resp.StatusCode = 404;
                resp.Close();
                return;
            }
            var range = ctx.Request.Headers["Range"];
            RangeHeaders.Enqueue(range);
            long start = 0, end = data.Length - 1;
            if (ContentDisposition != null) resp.AddHeader("Content-Disposition", ContentDisposition);
            if (ETag != null) resp.AddHeader("ETag", ETag);
            if (LastModified != null) resp.AddHeader("Last-Modified", LastModified);
            resp.ContentType = "application/octet-stream";
            if (WholeFileForRangeFromZero && range != null && range.StartsWith("bytes=0-"))
            {
                resp.StatusCode = 200;
                resp.AddHeader("Accept-Ranges", "bytes");
            }
            else if (SupportRange && range != null && range.StartsWith("bytes="))
            {
                var parts = range[6..].Split('-');
                start = long.Parse(parts[0]);
                if (parts.Length > 1 && parts[1] != "") end = Math.Min(long.Parse(parts[1]), data.Length - 1);
                if (start >= data.Length)
                {
                    resp.StatusCode = 416;
                    resp.AddHeader("Content-Range", $"bytes */{data.Length}");
                    resp.Close();
                    return;
                }
                resp.StatusCode = 206;
                resp.AddHeader("Content-Range", $"bytes {start}-{end}/{data.Length}");
                resp.AddHeader("Accept-Ranges", "bytes");
            }
            else
            {
                resp.StatusCode = 200;
            }
            long count = end - start + 1;
            if (Chunked) resp.SendChunked = true;
            else resp.ContentLength64 = count;

            var output = resp.OutputStream;
            int chunk = 16 * 1024;
            long pos = start;
            while (pos <= end)
            {
                int n = (int)Math.Min(chunk, end - pos + 1);
                await output.WriteAsync(data.AsMemory((int)pos, n), _cts.Token);
                Interlocked.Add(ref BytesServed, n);
                pos += n;
                // No delay after the last chunk: the client is already done, so waiting here would
                // count a finished request as still running.
                if (ThrottleBytesPerSecond > 0 && pos <= end)
                    await Task.Delay(Math.Max(1, n * 1000 / ThrottleBytesPerSecond), _cts.Token);
            }
            resp.Close();
        }
        catch
        {
            try { resp.Abort(); } catch { }
        }
        finally
        {
            Interlocked.Decrement(ref ConcurrentNow);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
