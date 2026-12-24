using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;

namespace Vdm.Core;

/// <summary>What a quick look at a URL tells us before downloading.</summary>
public sealed record ProbeResult(long TotalSize, bool SupportsRange, string FileName, Uri FinalUrl, string? ContentType)
{
    /// <summary>The server's version tag for the file, as sent (may be weak: W/"...").</summary>
    public string? ETag { get; init; }
    public DateTimeOffset? LastModified { get; init; }
}

/// <summary>An HTTP status that retrying won't fix (404, 403, 410...).</summary>
public sealed class FatalDownloadException : Exception
{
    public FatalDownloadException(string message) : base(message) { }
}

/// <summary>The server stopped honouring Range requests part-way; the download has to restart as one stream.</summary>
internal sealed class RangeNotSupportedException : Exception
{
    public RangeNotSupportedException() : base("Server ignored the byte range request") { }
}

/// <summary>
/// Runs a single download: probes the URL, splits it into parts that download in parallel with HTTP
/// Range requests (splitting the biggest remaining part again whenever a connection frees up, like IDM),
/// writes each part straight to its place in a temp file, retries network errors, and falls back to one
/// stream when the server doesn't support ranges.
/// </summary>
public sealed partial class DownloadEngine
{
    public const int BufferSize = 128 * 1024;
    public const string TempExtension = ".vdmpart";
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 VDM/1.1";

    private readonly HttpClient _http;
    private readonly Func<AppSettings> _settings;
    private readonly SpeedLimiter _limiter;

    /// <summary>How long a connection may sit without receiving data before it's retried.</summary>
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>First retry delay; doubles each attempt up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Video pages (YouTube and others), downloaded with yt-dlp.</summary>
    public VideoSites Sites { get; set; } = new();

    /// <summary>Raised whenever the segment layout changes (e.g. a part was split) so state can be saved.</summary>
    public event Action<DownloadItem>? StateChanged;

    public DownloadEngine(HttpClient http, Func<AppSettings> settings, SpeedLimiter limiter)
    {
        _http = http;
        _settings = settings;
        _limiter = limiter;
    }

    public static HttpClient CreateHttpClient(CookieContainer? cookies = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None, // byte ranges must match the raw file
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 20,
            MaxConnectionsPerServer = 64,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // With browser cookies the container sends each one only to its own site, also across redirects.
            UseCookies = cookies != null,
            CookieContainer = cookies ?? new CookieContainer(),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Turns the browser's cookies into a container that applies the browser's domain and path rules.</summary>
    public static CookieContainer? BuildCookies(IReadOnlyCollection<BrowserCookie>? list)
    {
        if (list == null || list.Count == 0) return null;
        var container = new CookieContainer();
        int added = 0;
        foreach (var b in list)
        {
            var domain = (b.Domain ?? "").Trim().TrimStart('.');
            if (domain.Length == 0 || string.IsNullOrEmpty(b.Name)) continue;
            try
            {
                var cookie = new Cookie(b.Name, b.Value ?? "", string.IsNullOrEmpty(b.Path) ? "/" : b.Path) { Secure = b.Secure };
                if (b.HostOnly) container.Add(new Uri((b.Secure ? "https://" : "http://") + domain + "/"), cookie);
                else { cookie.Domain = "." + domain; container.Add(cookie); }
                added++;
            }
            catch (Exception ex) when (ex is CookieException or UriFormatException or ArgumentException) { /* a cookie .NET can't hold */ }
        }
        return added > 0 ? container : null;
    }

    public static string TempPathFor(DownloadItem item, string folder) =>
        Path.Combine(folder, $"{item.FileName}.{item.Id[..8]}{TempExtension}");

    // ------------------------------------------------------------------ probe

    public async Task<ProbeResult> ProbeAsync(string url, string? referrer, string? userAgent, CancellationToken ct,
        IReadOnlyCollection<BrowserCookie>? cookies = null)
    {
        var jar = BuildCookies(cookies);
        var http = jar == null ? _http : CreateHttpClient(jar);
        try
        {
            var (result, _) = await OpenAsync(http, url, referrer, userAgent, keepBody: false, ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            if (!ReferenceEquals(http, _http)) http.Dispose();
        }
    }

    /// <summary>
    /// Asks the server about the file. With <paramref name="keepBody"/> it asks for the whole file
    /// (bytes=0-) and hands back the open response when it starts at byte 0, so the first part can
    /// download on that connection straight away instead of opening a new one.
    /// </summary>
    private async Task<(ProbeResult Result, HttpResponseMessage? Body)> OpenAsync(HttpClient http, string url, string? referrer,
        string? userAgent, bool keepBody, CancellationToken ct)
    {
        using var req = NewRequest(url, referrer, userAgent);
        req.Headers.Range = new RangeHeaderValue(0, keepBody ? null : 0);
        var resp = await SendAsync(http, req, ct).ConfigureAwait(false);
        bool keep = false;
        try
        {
            var (result, startsAtZero) = Describe(resp, url);
            keep = keepBody && startsAtZero;
            return (result, keep ? resp : null);
        }
        finally
        {
            if (!keep) resp.Dispose();
        }
    }

    private static (ProbeResult Result, bool StartsAtZero) Describe(HttpResponseMessage resp, string url)
    {
        var finalUrl = resp.RequestMessage?.RequestUri ?? new Uri(url);
        var contentType = resp.Content.Headers.ContentType?.MediaType;
        var name = FileNameHelper.Resolve(resp.Content.Headers.ContentDisposition, finalUrl, contentType);
        var etag = resp.Headers.ETag?.ToString();
        var lastModified = resp.Content.Headers.LastModified;

        if (resp.StatusCode == HttpStatusCode.PartialContent)
        {
            var cr = resp.Content.Headers.ContentRange;
            bool fromZero = cr?.From is null or 0;
            if (cr?.Length is long total && total > 0)
                return (new ProbeResult(total, true, name, finalUrl, contentType) { ETag = etag, LastModified = lastModified }, fromZero);
            return (new ProbeResult(-1, false, name, finalUrl, contentType), fromZero);
        }
        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // Empty file, or a server that dislikes the range. Treat as unknown size, single stream.
            return (new ProbeResult(-1, false, name, finalUrl, contentType), false);
        }
        long len = resp.Content.Headers.ContentLength ?? -1;
        // Some servers answer bytes=0- with the whole file (200) but say they accept ranges.
        bool acceptsRanges = len > 0 && resp.Headers.AcceptRanges.Contains("bytes");
        return (new ProbeResult(len, acceptsRanges, name, finalUrl, contentType) { ETag = etag, LastModified = lastModified }, true);
    }

    private async Task<(ProbeResult Result, HttpResponseMessage? Body)> ProbeWithRetryAsync(DownloadItem item, HttpClient http,
        bool keepBody, CancellationToken ct)
    {
        int attempt = 0;
        while (true)
        {
            try
            {
                var r = await OpenAsync(http, item.Url, item.Referrer, item.UserAgent, keepBody, ct).ConfigureAwait(false);
                item.RetryNote = "";
                return r;
            }
            catch (Exception ex) when (IsTransient(ex, ct) && attempt < _settings().MaxRetries)
            {
                attempt++;
                await BackoffAsync(item, attempt, ex, ct).ConfigureAwait(false);
            }
        }
    }

    // ------------------------------------------------------------------ run

    public async Task RunAsync(DownloadItem item, CancellationToken ct)
    {
        var settings = _settings();
        item.Error = null;
        item.RetryNote = "";
        item.Status = DownloadStatus.Connecting;

        if (item.Kind == MediaKinds.Site)
        {
            await Sites.RunAsync(item, settings, i => StateChanged?.Invoke(i), ct).ConfigureAwait(false);
            return;
        }

        var jar = BuildCookies(item.Cookies);
        var http = jar == null ? _http : CreateHttpClient(jar);
        var first = new FirstResponse();
        try
        {
            if (item.Kind == MediaKinds.Hls) await RunHlsAsync(item, http, settings, ct).ConfigureAwait(false);
            else await RunCoreAsync(item, http, first, settings, ct).ConfigureAwait(false);
        }
        finally
        {
            first.Take()?.Dispose();
            if (!ReferenceEquals(http, _http)) http.Dispose();
        }
    }

    /// <summary>The open response of the first request, used by whichever part starts at byte 0.</summary>
    private sealed class FirstResponse
    {
        private HttpResponseMessage? _resp;
        public void Set(HttpResponseMessage? r) => _resp = r;
        public HttpResponseMessage? Take() => Interlocked.Exchange(ref _resp, null);
    }

    private async Task RunCoreAsync(DownloadItem item, HttpClient http, FirstResponse first, AppSettings settings, CancellationToken ct)
    {
        // A new download asks for the whole file and keeps that connection; a resumed one only asks about it.
        var (probe, body) = await ProbeWithRetryAsync(item, http, keepBody: !item.Probed, ct).ConfigureAwait(false);
        first.Set(body);

        bool fresh = !item.Probed;
        if (item.Probed)
        {
            // Resuming: make sure the file on the server is still the same one.
            bool changed = item.TotalSize != probe.TotalSize || (item.SupportsRange && !probe.SupportsRange)
                           || IsDifferentVersion(item, probe);
            if (changed) fresh = true;
        }

        if (fresh)
        {
            DeleteTemp(item); // first, while the name and folder still point to the old partial file
            if (!item.FileNameFixed || string.IsNullOrWhiteSpace(item.FileName)) item.FileName = probe.FileName;
            item.TotalSize = probe.TotalSize;
            item.SupportsRange = probe.SupportsRange && probe.TotalSize > 0;
            item.TargetFolder = ResolveFolder(item, settings);
            item.ETag = probe.ETag;
            item.LastModified = probe.LastModified;
            BuildSegments(item, settings);
            item.Probed = true;
            StateChanged?.Invoke(item);
        }
        else if (!item.SupportsRange)
        {
            // Single stream without range support can't continue; start over.
            DeleteTemp(item);
            BuildSegments(item, settings);
        }

        item.TargetFolder ??= ResolveFolder(item, settings);
        Directory.CreateDirectory(item.TargetFolder);
        var tempPath = TempPathFor(item, item.TargetFolder);

        item.Status = DownloadStatus.Downloading;
        try
        {
            await DownloadBodyAsync(item, http, first, tempPath, settings, ct).ConfigureAwait(false);
        }
        catch (RangeNotSupportedException)
        {
            // Server changed its mind about ranges: restart as a single stream.
            item.SupportsRange = false;
            DeleteTemp(item);
            BuildSegments(item, settings);
            StateChanged?.Invoke(item);
            first.Take()?.Dispose();
            await DownloadBodyAsync(item, http, first, tempPath, settings, ct).ConfigureAwait(false);
        }

        // Finished: move the temp file to its final, unique name.
        var finalPath = FileNameHelper.UniquePath(item.TargetFolder, item.FileName);
        File.Move(tempPath, finalPath);
        item.FilePath = finalPath;
        item.FileName = Path.GetFileName(finalPath);
        item.CompletedAt = DateTime.Now;
        item.RetryNote = "";
        item.Status = DownloadStatus.Completed;
    }

    /// <summary>
    /// True when the server says the file is not the one we started on, even if its size is the same.
    /// Strong ETags decide when both sides have one; otherwise the Last-Modified dates do. When neither
    /// can be compared (including lists saved by older versions), the file counts as unchanged.
    /// </summary>
    private static bool IsDifferentVersion(DownloadItem item, ProbeResult probe)
    {
        if (IsStrongETag(item.ETag) && IsStrongETag(probe.ETag))
            return !string.Equals(item.ETag, probe.ETag, StringComparison.Ordinal);
        return item.LastModified is { } before && probe.LastModified is { } now && before != now;
    }

    private static bool IsStrongETag(string? etag) =>
        !string.IsNullOrEmpty(etag) && !etag.StartsWith("W/", StringComparison.Ordinal);

    private async Task DownloadBodyAsync(DownloadItem item, HttpClient http, FirstResponse first, string tempPath,
        AppSettings settings, CancellationToken ct)
    {
        using (var handle = File.OpenHandle(tempPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                   FileShare.Read | FileShare.Delete, FileOptions.Asynchronous))
        {
            if (item.SupportsRange && item.TotalSize > 0)
            {
                if (RandomAccess.GetLength(handle) != item.TotalSize) RandomAccess.SetLength(handle, item.TotalSize);
                await RunSegmentedAsync(item, http, first, handle, settings, ct).ConfigureAwait(false);
            }
            else
            {
                RandomAccess.SetLength(handle, 0);
                await RunSingleAsync(item, http, first.Take(), handle, settings, ct).ConfigureAwait(false);
                if (item.TotalSize < 0) item.TotalSize = item.Downloaded;
            }
        }
    }

    public static string ResolveFolder(DownloadItem item, AppSettings settings)
    {
        var baseFolder = string.IsNullOrWhiteSpace(item.SaveFolder) ? settings.SaveFolder : item.SaveFolder;
        if (string.IsNullOrWhiteSpace(baseFolder))
            baseFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return settings.UseCategoryFolders && !item.FolderFixed
            ? Path.Combine(baseFolder, Categories.For(item.FileName))
            : baseFolder;
    }

    public static void DeleteTemp(DownloadItem item)
    {
        if (item.TargetFolder == null) return;
        try
        {
            if (item.Kind == MediaKinds.Site)
            {
                var dir = VideoSites.TempDirFor(item, item.TargetFolder);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                return;
            }
            var p = TempPathFor(item, item.TargetFolder);
            if (File.Exists(p)) File.Delete(p);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void BuildSegments(DownloadItem item, AppSettings settings)
    {
        lock (item.SyncRoot)
        {
            item.Segments.Clear();
            if (item.SupportsRange && item.TotalSize > 0)
            {
                long minSeg = MinSegmentBytes(settings);
                int parts = (int)Math.Clamp(item.TotalSize / minSeg, 1, settings.ConnectionsPerDownload);
                long size = item.TotalSize / parts;
                long start = 0;
                for (int i = 0; i < parts; i++)
                {
                    long end = i == parts - 1 ? item.TotalSize - 1 : start + size - 1;
                    item.Segments.Add(new Segment { Start = start, End = end });
                    start = end + 1;
                }
            }
            else
            {
                item.Segments.Add(new Segment { Start = 0, End = item.TotalSize > 0 ? item.TotalSize - 1 : -1 });
            }
        }
        item.RecalculateDownloaded();
    }

    // The split logic relies on a part never being split closer than two buffers ahead of the
    // position its connection is writing at, so the minimum part size must be at least 2 buffers.
    private static long MinSegmentBytes(AppSettings s) => Math.Max(2L * BufferSize, s.MinSegmentKB * 1024L);

    // ------------------------------------------------------------------ segmented

    private async Task RunSegmentedAsync(DownloadItem item, HttpClient http, FirstResponse first, SafeFileHandle handle,
        AppSettings settings, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = linked.Token;
        var running = new Dictionary<Task, Segment>();
        int maxConn = Math.Max(1, settings.ConnectionsPerDownload);
        long minSeg = MinSegmentBytes(settings);

        void StartWorker(Segment s)
        {
            var open = s.Start == 0 && s.Downloaded == 0 ? first.Take() : null;
            running[RunSegmentWorkerAsync(item, s, http, open, handle, settings, token)] = s;
            item.ActiveConnections = running.Count;
        }

        try
        {
            while (true)
            {
                // Fill free connection slots: unfinished parts first, then split the largest running part.
                while (running.Count < maxConn)
                {
                    Segment? next;
                    lock (item.SyncRoot)
                        next = item.Segments.FirstOrDefault(s => !s.IsDone && !running.ContainsValue(s));
                    next ??= TrySplit(item, running.Values, minSeg);
                    if (next == null) break;
                    StartWorker(next);
                }

                if (running.Count == 0) break;

                var finished = await Task.WhenAny(running.Keys).ConfigureAwait(false);
                running.Remove(finished);
                item.ActiveConnections = running.Count;
                await finished.ConfigureAwait(false); // rethrows the first real error
            }
        }
        catch
        {
            linked.Cancel();
            try { await Task.WhenAll(running.Keys).ConfigureAwait(false); } catch { /* already failing */ }
            item.ActiveConnections = 0;
            throw;
        }

        lock (item.SyncRoot)
        {
            if (item.Segments.Any(s => !s.IsDone))
                throw new IOException("Download ended with missing parts");
        }
    }

    private Segment? TrySplit(DownloadItem item, IEnumerable<Segment> runningSegments, long minSeg)
    {
        lock (item.SyncRoot)
        {
            var victim = runningSegments.Where(s => !s.IsDone).OrderByDescending(s => s.Remaining).FirstOrDefault();
            if (victim == null || victim.Remaining < 2 * minSeg) return null;
            long mid = victim.Position + victim.Remaining / 2;
            var created = new Segment { Start = mid, End = victim.End };
            victim.End = mid - 1;
            item.Segments.Add(created);
            item.Segments.Sort((a, b) => a.Start.CompareTo(b.Start));
            StateChanged?.Invoke(item);
            return created;
        }
    }

    private async Task RunSegmentWorkerAsync(DownloadItem item, Segment seg, HttpClient http, HttpResponseMessage? open,
        SafeFileHandle handle, AppSettings settings, CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            await SegmentLoopAsync(item, seg, http, open, handle, settings, ct).ConfigureAwait(false);
        }
        finally
        {
            open?.Dispose(); // only if the loop never got to use it
        }
    }

    private async Task SegmentLoopAsync(DownloadItem item, Segment seg, HttpClient http, HttpResponseMessage? open,
        SafeFileHandle handle, AppSettings settings, CancellationToken ct)
    {
        int attempt = 0;
        var buffer = new byte[BufferSize];
        while (true)
        {
            long from, to;
            lock (item.SyncRoot)
            {
                if (seg.IsDone) return;
                from = seg.Position;
                to = seg.End;
            }
            try
            {
                HttpResponseMessage response;
                if (open != null && from == 0)
                {
                    response = open; // the first request is already streaming from byte 0
                    open = null;
                }
                else
                {
                    open?.Dispose();
                    open = null;
                    using var req = NewRequest(item.Url, item.Referrer, item.UserAgent);
                    req.Headers.Range = new RangeHeaderValue(from, to);
                    response = await SendAsync(http, req, ct).ConfigureAwait(false);
                    bool rightBytes = response.StatusCode == HttpStatusCode.PartialContent
                        ? response.Content.Headers.ContentRange?.From is not long gotFrom || gotFrom == from
                        : response.StatusCode == HttpStatusCode.OK && from == 0; // a 200 from byte 0 is still right
                    if (!rightBytes)
                    {
                        response.Dispose();
                        throw new RangeNotSupportedException();
                    }
                }
                using var resp = response;

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                bool progressed = false;
                while (true)
                {
                    int n = await ReadWithTimeoutAsync(stream, buffer, ct).ConfigureAwait(false);
                    if (n == 0) break;
                    await _limiter.WaitAsync(n, ct).ConfigureAwait(false);

                    long offset; int toWrite;
                    lock (item.SyncRoot)
                    {
                        offset = seg.Position;
                        toWrite = (int)Math.Min(n, seg.Remaining);
                    }
                    if (toWrite > 0)
                    {
                        await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, toWrite), offset, ct).ConfigureAwait(false);
                        lock (item.SyncRoot) seg.Downloaded += toWrite;
                        item.AddDownloaded(toWrite);
                        if (!progressed) { progressed = true; attempt = 0; item.RetryNote = ""; }
                    }
                    bool done;
                    lock (item.SyncRoot) done = seg.IsDone;
                    if (done) return; // reached the (possibly shortened) end of this part
                }
                lock (item.SyncRoot)
                {
                    if (seg.IsDone) return;
                }
                throw new IOException("Connection closed before the part finished");
            }
            catch (Exception ex) when (IsTransient(ex, ct) && attempt < settings.MaxRetries)
            {
                attempt++;
                await BackoffAsync(item, attempt, ex, ct).ConfigureAwait(false);
            }
        }
    }

    // ------------------------------------------------------------------ single stream

    private async Task RunSingleAsync(DownloadItem item, HttpClient http, HttpResponseMessage? open, SafeFileHandle handle,
        AppSettings settings, CancellationToken ct)
    {
        item.ActiveConnections = 1;
        int attempt = 0;
        var buffer = new byte[BufferSize];
        var seg = item.Segments[0];
        while (true)
        {
            // No range support: every attempt starts from byte 0.
            lock (item.SyncRoot) seg.Downloaded = 0;
            item.SetDownloaded(0);
            RandomAccess.SetLength(handle, 0);
            try
            {
                HttpResponseMessage response;
                if (open != null) { response = open; open = null; }
                else
                {
                    using var req = NewRequest(item.Url, item.Referrer, item.UserAgent);
                    response = await SendAsync(http, req, ct).ConfigureAwait(false);
                }
                using var resp = response;
                long expected = resp.Content.Headers.ContentLength ?? -1;
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                long offset = 0;
                while (true)
                {
                    int n = await ReadWithTimeoutAsync(stream, buffer, ct).ConfigureAwait(false);
                    if (n == 0) break;
                    await _limiter.WaitAsync(n, ct).ConfigureAwait(false);
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, n), offset, ct).ConfigureAwait(false);
                    offset += n;
                    lock (item.SyncRoot) seg.Downloaded += n;
                    item.AddDownloaded(n);
                    if (attempt > 0 || item.RetryNote != "") { attempt = 0; item.RetryNote = ""; }
                }
                if (expected >= 0 && offset < expected)
                    throw new IOException("Connection closed before the file finished");
                lock (item.SyncRoot) seg.End = offset - 1;
                item.ActiveConnections = 0;
                return;
            }
            catch (Exception ex) when (IsTransient(ex, ct) && attempt < settings.MaxRetries)
            {
                attempt++;
                await BackoffAsync(item, attempt, ex, ct).ConfigureAwait(false);
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private static HttpRequestMessage NewRequest(string url, string? referrer, string? userAgent)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(userAgent) ? DefaultUserAgent : userAgent);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (!string.IsNullOrWhiteSpace(referrer) && Uri.TryCreate(referrer, UriKind.Absolute, out var r))
            req.Headers.Referrer = r;
        return req;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage req, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeout);
        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The server took too long to answer");
        }
        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            int code = (int)resp.StatusCode;
            var reason = $"HTTP {code} {resp.ReasonPhrase}".Trim();
            resp.Dispose();
            if (code == 408 || code == 425 || code == 429 || code >= 500) throw new HttpRequestException(reason, null, (HttpStatusCode)code);
            throw new FatalDownloadException(reason);
        }
        return resp;
    }

    private async Task<int> ReadWithTimeoutAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            return await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("No data received for " + (int)ReadTimeout.TotalSeconds + "s");
        }
    }

    private static bool IsTransient(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        return ex is HttpRequestException or IOException or TimeoutException
               || (ex is OperationCanceledException && !ct.IsCancellationRequested);
    }

    private async Task BackoffAsync(DownloadItem item, int attempt, Exception ex, CancellationToken ct)
    {
        var delay = TimeSpan.FromMilliseconds(Math.Min(MaxRetryDelay.TotalMilliseconds,
            RetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1)));
        item.RetryNote = $"Retrying ({attempt}/{_settings().MaxRetries}): {ShortMessage(ex)}";
        await Task.Delay(delay, ct).ConfigureAwait(false);
    }

    public static string ShortMessage(Exception ex)
    {
        var msg = ex.Message;
        if (ex is HttpRequestException { InnerException: { } inner } && !msg.StartsWith("HTTP", StringComparison.Ordinal))
            msg = inner.Message;
        return msg.Length > 80 ? msg[..80] + "…" : msg;
    }
}
