using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Vdm.Core;

/// <summary>What VDM found at an HLS address: the qualities, and the details of the best one.</summary>
public sealed record HlsInfo(HlsPlaylist Top, HlsPlaylist Media, HlsVariant? Best)
{
    public bool IsLive => !Media.IsComplete;
    public bool IsProtected => Media.IsProtected;
    /// <summary>The best quality keeps its sound in a separate stream, which only the video tools can join.</summary>
    public bool NeedsJoiner => Best?.AudioUrl != null;
}

// HLS streams (.m3u8): the playlist lists many small pieces. VDM downloads several pieces at once,
// unlocks AES-128 pieces, and writes them in order into one file. Resume continues after the last
// whole piece that was written.
public sealed partial class DownloadEngine
{
    /// <summary>Reads an HLS address for the add window. For a master playlist it also reads the best quality.</summary>
    public async Task<HlsInfo> InspectHlsAsync(string url, string? referrer, string? userAgent,
        IReadOnlyCollection<BrowserCookie>? cookies, CancellationToken ct)
    {
        var jar = BuildCookies(cookies);
        var http = jar == null ? _http : CreateHttpClient(jar);
        try
        {
            var top = await LoadPlaylistAsync(http, new Uri(url), null, referrer, userAgent, ct).ConfigureAwait(false);
            if (!top.IsMaster) return new HlsInfo(top, top, null);
            var best = top.Best()!;
            var media = await LoadPlaylistAsync(http, best.Url, null, referrer, userAgent, ct).ConfigureAwait(false);
            return new HlsInfo(top, media, best);
        }
        finally
        {
            if (!ReferenceEquals(http, _http)) http.Dispose();
        }
    }

    private async Task<HlsPlaylist> LoadPlaylistAsync(HttpClient http, Uri url, DownloadItem? item, string? referrer,
        string? userAgent, CancellationToken ct)
    {
        var (bytes, finalUrl) = await GetBytesAsync(http, url, null, 0, item, referrer, userAgent, countBytes: false, ct).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(bytes);
        try
        {
            return HlsPlaylist.Parse(text, finalUrl);
        }
        catch (FormatException ex)
        {
            throw new FatalDownloadException(ex.Message);
        }
    }

    private async Task RunHlsAsync(DownloadItem item, HttpClient http, AppSettings settings, CancellationToken ct)
    {
        var media = await LoadPlaylistAsync(http, new Uri(item.MediaPlaylistUrl ?? item.Url), item, item.Referrer, item.UserAgent, ct)
            .ConfigureAwait(false);
        if (media.IsMaster)
        {
            var v = media.Pick(item.MediaHeight) ?? throw new FatalDownloadException("The stream lists no qualities");
            if (v.AudioUrl != null)
                throw new FatalDownloadException("This stream keeps picture and sound apart: add it again so VDM uses its video tools");
            item.MediaPlaylistUrl = v.Url.AbsoluteUri;
            media = await LoadPlaylistAsync(http, v.Url, item, item.Referrer, item.UserAgent, ct).ConfigureAwait(false);
            if (media.IsMaster) throw new FatalDownloadException("The stream's quality list points to another list");
        }
        if (!media.IsComplete) throw new FatalDownloadException("This is a live stream. VDM downloads only videos that have an end");
        if (media.IsProtected) throw new FatalDownloadException("This video is copy-protected (DRM), so it can't be downloaded");
        int count = media.Segments.Count;
        if (count == 0) throw new FatalDownloadException("The stream has no video pieces");

        bool fresh;
        lock (item.SyncRoot) fresh = !item.Probed || item.MediaPartsTotal != count || item.Segments.Count != 1;
        if (fresh)
        {
            DeleteTemp(item); // first, while the name and folder still point to the old partial file
            item.FileName = FileNameHelper.WithExtension(item.FileName, media.FileExtension);
            item.TargetFolder = ResolveFolder(item, settings);
            lock (item.SyncRoot)
            {
                item.Segments.Clear();
                item.Segments.Add(new Segment { Start = 0, End = -1 });
            }
            item.MediaPartsDone = 0;
            item.MediaPartsTotal = count;
            item.SupportsRange = true; // resumes after the last whole piece
            item.TotalSize = -1;
            item.Probed = true;
            StateChanged?.Invoke(item);
        }

        item.TargetFolder ??= ResolveFolder(item, settings);
        Directory.CreateDirectory(item.TargetFolder);
        var tempPath = TempPathFor(item, item.TargetFolder);
        item.Status = DownloadStatus.Downloading;

        using (var handle = File.OpenHandle(tempPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                   FileShare.Read | FileShare.Delete, FileOptions.Asynchronous))
        {
            long written;
            lock (item.SyncRoot) written = item.Segments[0].Downloaded;
            int done = item.MediaPartsDone;
            if (RandomAccess.GetLength(handle) < written || done > count || done < 0)
            {
                written = 0; // the partial file is shorter than the list says: start again
                done = 0;
            }
            RandomAccess.SetLength(handle, written); // drop a piece that was only half written
            SetHlsProgress(item, written, done);
            item.SetDownloaded(written);

            long mapBytes = 0;
            if (written == 0 && media.MapUrl != null)
            {
                var (map, _) = await GetBytesAsync(http, media.MapUrl, media.MapRangeLength, media.MapRangeOffset, item,
                    item.Referrer, item.UserAgent, countBytes: true, ct).ConfigureAwait(false);
                await RandomAccess.WriteAsync(handle, map, 0, ct).ConfigureAwait(false);
                written = mapBytes = map.Length;
                SetHlsProgress(item, written, 0);
            }

            await DownloadPiecesAsync(item, http, media, handle, written, mapBytes, done, settings, ct).ConfigureAwait(false);
        }

        var finalPath = FileNameHelper.UniquePath(item.TargetFolder, item.FileName);
        File.Move(tempPath, finalPath);
        item.FilePath = finalPath;
        item.FileName = Path.GetFileName(finalPath);
        item.TotalSize = new FileInfo(finalPath).Length;
        item.CompletedAt = DateTime.Now;
        item.RetryNote = "";
        item.Status = DownloadStatus.Completed;
    }

    private static void SetHlsProgress(DownloadItem item, long written, int done)
    {
        lock (item.SyncRoot) item.Segments[0].Downloaded = written;
        item.MediaPartsDone = done;
    }

    private async Task DownloadPiecesAsync(DownloadItem item, HttpClient http, HlsPlaylist media,
        Microsoft.Win32.SafeHandles.SafeFileHandle handle, long written, long mapBytes, int done, AppSettings settings, CancellationToken ct)
    {
        int count = media.Segments.Count;
        int window = Math.Clamp(settings.ConnectionsPerDownload, 1, 32);
        var keys = new ConcurrentDictionary<Uri, Lazy<Task<byte[]>>>();
        var pending = new Queue<Task<byte[]>>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int next = done;
        try
        {
            while (done < count)
            {
                // Keep a window of pieces downloading ahead; they are written strictly in order.
                while (pending.Count < window && next < count)
                    pending.Enqueue(FetchPieceAsync(item, http, media.Segments[next++], keys, linked.Token));
                item.ActiveConnections = pending.Count(t => !t.IsCompleted);

                var data = await pending.Dequeue().ConfigureAwait(false);
                await RandomAccess.WriteAsync(handle, data, written, ct).ConfigureAwait(false);
                written += data.Length;
                done++;
                SetHlsProgress(item, written, done);
                if (done == count) item.TotalSize = written;
                else if (done >= 3 && written > mapBytes)
                    item.TotalSize = written + (long)((written - mapBytes) / (double)done * (count - done)); // a guess, firmer as it goes
                if (done % 10 == 0) StateChanged?.Invoke(item);
            }
        }
        catch
        {
            linked.Cancel();
            try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { /* already failing */ }
            item.ActiveConnections = 0;
            StateChanged?.Invoke(item);
            throw;
        }
        item.ActiveConnections = 0;
    }

    private async Task<byte[]> FetchPieceAsync(DownloadItem item, HttpClient http, HlsSegment seg,
        ConcurrentDictionary<Uri, Lazy<Task<byte[]>>> keys, CancellationToken ct)
    {
        var (data, _) = await GetBytesAsync(http, seg.Url, seg.RangeLength, seg.RangeOffset, item, item.Referrer, item.UserAgent,
            countBytes: true, ct).ConfigureAwait(false);
        if (seg.KeyMethod != "AES-128" || seg.KeyUrl == null) return data;

        var lazy = keys.GetOrAdd(seg.KeyUrl, u => new Lazy<Task<byte[]>>(() => FetchKeyAsync(item, http, u, ct)));
        byte[] key;
        try
        {
            key = await lazy.Value.ConfigureAwait(false);
        }
        catch
        {
            keys.TryRemove(new KeyValuePair<Uri, Lazy<Task<byte[]>>>(seg.KeyUrl, lazy)); // let the next piece try again
            throw;
        }
        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            return aes.DecryptCbc(data, seg.KeyIv ?? HlsPlaylist.SequenceIv(seg.Sequence), PaddingMode.PKCS7);
        }
        catch (CryptographicException)
        {
            throw new FatalDownloadException("A video piece couldn't be unlocked (the site sent a wrong key)");
        }
    }

    private async Task<byte[]> FetchKeyAsync(DownloadItem item, HttpClient http, Uri url, CancellationToken ct)
    {
        var (key, _) = await GetBytesAsync(http, url, null, 0, item, item.Referrer, item.UserAgent, countBytes: false, ct).ConfigureAwait(false);
        if (key.Length != 16) throw new FatalDownloadException("The stream's key isn't a normal AES-128 key, so it can't be unlocked");
        return key;
    }

    /// <summary>
    /// Downloads one small resource (a playlist, piece or key) into memory, retrying network errors.
    /// Returns the bytes and the address after redirects (playlists resolve their links against it).
    /// </summary>
    private async Task<(byte[] Data, Uri FinalUrl)> GetBytesAsync(HttpClient http, Uri url, long? rangeLength, long rangeOffset,
        DownloadItem? item, string? referrer, string? userAgent, bool countBytes, CancellationToken ct)
    {
        int attempt = 0;
        var buffer = new byte[BufferSize];
        while (true)
        {
            long added = 0;
            try
            {
                using var req = NewRequest(url.AbsoluteUri, referrer, userAgent);
                if (rangeLength is { } len) req.Headers.Range = new RangeHeaderValue(rangeOffset, rangeOffset + len - 1);
                using var resp = await SendAsync(http, req, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    throw new FatalDownloadException("HTTP 416: the server doesn't have this part of the video");
                long expected = resp.Content.Headers.ContentLength ?? -1;
                using var ms = new MemoryStream(expected is > 0 and < 64 * 1024 * 1024 ? (int)expected : 256 * 1024);
                await using (var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                {
                    while (true)
                    {
                        int n = await ReadWithTimeoutAsync(stream, buffer, ct).ConfigureAwait(false);
                        if (n == 0) break;
                        if (countBytes) await _limiter.WaitAsync(n, ct).ConfigureAwait(false);
                        ms.Write(buffer, 0, n);
                        if (countBytes && item != null) { item.AddDownloaded(n); added += n; }
                    }
                }
                if (expected >= 0 && ms.Length < expected) throw new IOException("Connection closed before the piece finished");
                var data = ms.ToArray();
                // A server that ignores the byte range sends the whole file: cut out the part that was asked for.
                if (rangeLength is { } want && resp.StatusCode == HttpStatusCode.OK && data.Length > want)
                {
                    if (rangeOffset + want > data.Length) throw new FatalDownloadException("The server's video file is shorter than the playlist says");
                    data = data.AsSpan((int)rangeOffset, (int)want).ToArray();
                }
                if (item != null && attempt > 0) item.RetryNote = "";
                return (data, resp.RequestMessage?.RequestUri ?? url);
            }
            catch (Exception ex) when (IsTransient(ex, ct) && attempt < _settings().MaxRetries)
            {
                if (item != null) item.AddDownloaded(-added);
                attempt++;
                if (item != null) await BackoffAsync(item, attempt, ex, ct).ConfigureAwait(false);
                else await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
            }
            catch
            {
                if (item != null) item.AddDownloaded(-added);
                throw;
            }
        }
    }
}
