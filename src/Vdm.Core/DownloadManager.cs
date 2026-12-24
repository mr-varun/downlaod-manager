using System.Text.Json;

namespace Vdm.Core;

public sealed class AddOptions
{
    public string? FileName { get; init; }
    public string? Folder { get; init; }
    public string? Referrer { get; init; }
    public string? UserAgent { get; init; }
    public long KnownSize { get; init; } = -1;
    public bool StartNow { get; init; } = true;
    public IReadOnlyList<BrowserCookie>? Cookies { get; init; }

    /// <summary>For videos: <see cref="MediaKinds"/>. Null lets <see cref="DownloadManager.Add"/> decide from the link.</summary>
    public string? Kind { get; init; }
    public string? MediaPlaylistUrl { get; init; }
    public int MediaHeight { get; init; }
    public string? MediaChoice { get; init; }
}

/// <summary>
/// Keeps the download list, runs up to <see cref="AppSettings.MaxConcurrentDownloads"/> at a time with the
/// rest queued, tracks speed, and saves everything to disk so downloads resume after a restart.
/// </summary>
public sealed class DownloadManager : IDisposable
{
    private readonly object _gate = new();
    private readonly List<DownloadItem> _items = new();
    private readonly Dictionary<string, (CancellationTokenSource Cts, Task Task)> _running = new();
    private readonly HashSet<string> _removing = new();
    private readonly Dictionary<string, (long Bytes, long Ticks)> _speedSamples = new();
    private readonly string _statePath;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Timer _timer;
    private volatile bool _dirty;
    private volatile bool _backupPending;
    private bool _disposed;

    public AppSettings Settings { get; private set; }
    public SpeedLimiter Limiter { get; } = new();
    public DownloadEngine Engine { get; }

    /// <summary>Where a damaged download list was moved by <see cref="Load"/>, or null.</summary>
    public string? DamagedListBackup { get; private set; }

    public event Action<DownloadItem>? ItemAdded;
    public event Action<DownloadItem>? ItemRemoved;
    public event Action<DownloadItem>? DownloadCompleted;
    public event Action<DownloadItem>? DownloadFailed;
    /// <summary>Raised about twice a second with the total speed of all running downloads.</summary>
    public event Action<double>? Tick;

    public DownloadManager(AppSettings settings, string statePath, HttpClient? http = null)
    {
        Settings = settings;
        _statePath = statePath;
        _ownsHttp = http == null;
        _http = http ?? DownloadEngine.CreateHttpClient();
        Limiter.BytesPerSecond = settings.SpeedLimitKBps * 1024L;
        Engine = new DownloadEngine(_http, () => Settings, Limiter);
        Engine.StateChanged += _ => _dirty = true;
        _timer = new Timer(_ => OnTimer(), null, 500, 500);
    }

    public IReadOnlyList<DownloadItem> Items
    {
        get { lock (_gate) return _items.ToList(); }
    }

    public int RunningCount
    {
        get { lock (_gate) return _running.Count; }
    }

    public bool AnyActive
    {
        get { lock (_gate) return _running.Count > 0 || _items.Any(i => i.Status == DownloadStatus.Queued); }
    }

    public void UpdateSettings(AppSettings settings)
    {
        settings.Normalize();
        Settings = settings;
        Limiter.BytesPerSecond = settings.SpeedLimitKBps * 1024L;
        Pump();
    }

    public Task<ProbeResult> ProbeAsync(string url, string? referrer = null, CancellationToken ct = default) =>
        Engine.ProbeAsync(url, referrer, null, ct);

    // ------------------------------------------------------------------ list operations

    public DownloadItem Add(string url, AddOptions? options = null)
    {
        options ??= new AddOptions();
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new ArgumentException("Only http and https links can be downloaded.", nameof(url));

        var item = new DownloadItem
        {
            Url = uri.AbsoluteUri,
            Referrer = options.Referrer,
            UserAgent = options.UserAgent,
            Cookies = options.Cookies is { Count: > 0 } ? options.Cookies : null,
            SaveFolder = string.IsNullOrWhiteSpace(options.Folder) ? Settings.SaveFolder : options.Folder!,
            FolderFixed = !string.IsNullOrWhiteSpace(options.Folder) && !string.Equals(
                Path.GetFullPath(options.Folder!), SafeFullPath(Settings.SaveFolder), StringComparison.OrdinalIgnoreCase),
            Status = options.StartNow ? DownloadStatus.Queued : DownloadStatus.Paused,
        };
        if (!string.IsNullOrWhiteSpace(options.FileName))
        {
            item.FileName = FileNameHelper.Sanitize(options.FileName!);
            item.FileNameFixed = true;
        }
        else
        {
            item.FileName = FileNameHelper.Sanitize(FileNameHelper.FromUrl(uri) ?? "download");
        }
        if (options.KnownSize > 0) item.TotalSize = options.KnownSize;
        item.Kind = options.Kind == MediaKinds.File ? null : options.Kind ?? KindFor(item.Url);
        item.MediaPlaylistUrl = options.MediaPlaylistUrl;
        item.MediaHeight = options.MediaHeight;
        item.MediaChoice = options.MediaChoice;

        lock (_gate) _items.Add(item);
        ItemAdded?.Invoke(item);
        Save();
        Pump();
        return item;
    }

    /// <summary>Streams and video pages need their own way of downloading; everything else is a normal file.</summary>
    public static string? KindFor(string url) =>
        HlsPlaylist.LooksLikeHls(url) ? MediaKinds.Hls : VideoSites.IsVideoPage(url) ? MediaKinds.Site : null;

    private static string SafeFullPath(string p)
    {
        try { return string.IsNullOrWhiteSpace(p) ? "" : Path.GetFullPath(p); } catch { return p; }
    }

    public void Resume(DownloadItem item)
    {
        lock (_gate)
        {
            if (_running.ContainsKey(item.Id) || !item.Status.CanResume()) return;
            item.Error = null;
            item.Status = DownloadStatus.Queued;
        }
        Save();
        Pump();
    }

    public void Pause(DownloadItem item)
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_running.TryGetValue(item.Id, out var r)) cts = r.Cts;
            else if (item.Status == DownloadStatus.Queued) item.Status = DownloadStatus.Paused;
        }
        // Cancel outside the lock: cancellation can run the download's clean-up code on this thread.
        TryCancel(cts);
        Save();
    }

    private static void TryCancel(CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void PauseAll()
    {
        foreach (var i in Items) Pause(i);
    }

    public void ResumeAll()
    {
        foreach (var i in Items.Where(i => i.Status.CanResume())) Resume(i);
    }

    /// <summary>Starts a finished or broken download again from byte 0.</summary>
    public void Restart(DownloadItem item)
    {
        Task? t = null;
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_running.TryGetValue(item.Id, out var r)) { cts = r.Cts; t = r.Task; }
        }
        TryCancel(cts);
        try { t?.Wait(5000); } catch (AggregateException) { }
        DownloadEngine.DeleteTemp(item);
        lock (item.SyncRoot) item.Segments.Clear();
        item.Probed = false;
        item.MediaPartsDone = 0;
        item.MediaPartsTotal = 0;
        item.FilePath = null;
        item.CompletedAt = null;
        item.RecalculateDownloaded();
        item.Error = null;
        item.Status = DownloadStatus.Queued;
        Save();
        Pump();
    }

    /// <summary>Removes a download from the list, deleting its partial file, and the finished file if asked.</summary>
    public async Task RemoveAsync(DownloadItem item, bool deleteFile)
    {
        Task? running = null;
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            _removing.Add(item.Id);
            if (_running.TryGetValue(item.Id, out var r)) { cts = r.Cts; running = r.Task; }
        }
        TryCancel(cts);
        if (running != null)
        {
            try { await running.ConfigureAwait(false); } catch { }
        }
        DownloadEngine.DeleteTemp(item);
        if (deleteFile && item.FilePath != null)
        {
            try { if (File.Exists(item.FilePath)) File.Delete(item.FilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        lock (_gate)
        {
            _items.Remove(item);
            _removing.Remove(item.Id);
        }
        ItemRemoved?.Invoke(item);
        Save();
        Pump();
    }

    /// <summary>Points finished downloads at their new place after the organiser moved their files.</summary>
    public void FilesMoved(IEnumerable<OrganizeMove> moves)
    {
        var map = moves.ToDictionary(m => m.From, m => m.To, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (var item in Items)
        {
            if (item.FilePath != null && map.TryGetValue(item.FilePath, out var to))
            {
                item.FilePath = to;
                item.TargetFolder = Path.GetDirectoryName(to);
                item.FileName = Path.GetFileName(to);
                changed = true;
            }
        }
        if (changed) Save();
    }

    public void ClearCompleted()
    {
        List<DownloadItem> done;
        lock (_gate)
        {
            done = _items.Where(i => i.Status == DownloadStatus.Completed).ToList();
            foreach (var d in done) _items.Remove(d);
        }
        foreach (var d in done) ItemRemoved?.Invoke(d);
        Save();
    }

    // ------------------------------------------------------------------ scheduling

    private void Pump()
    {
        lock (_gate)
        {
            if (_disposed) return;
            while (_running.Count < Settings.MaxConcurrentDownloads)
            {
                var next = _items.FirstOrDefault(i => i.Status == DownloadStatus.Queued && !_running.ContainsKey(i.Id));
                if (next == null) break;
                StartLocked(next);
            }
        }
    }

    private void StartLocked(DownloadItem item)
    {
        var cts = new CancellationTokenSource();
        item.Status = DownloadStatus.Connecting;
        var task = Task.Run(() => RunItemAsync(item, cts));
        _running[item.Id] = (cts, task);
    }

    private async Task RunItemAsync(DownloadItem item, CancellationTokenSource cts)
    {
        bool completed = false, failed = false;
        try
        {
            await Engine.RunAsync(item, cts.Token).ConfigureAwait(false);
            completed = true;
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            item.Status = DownloadStatus.Paused;
        }
        catch (Exception ex)
        {
            item.Error = DownloadEngine.ShortMessage(ex);
            item.Status = DownloadStatus.Failed;
            failed = true;
        }
        finally
        {
            item.RetryNote = "";
            item.RecalculateDownloaded();
            lock (_gate)
            {
                _running.Remove(item.Id);
                _speedSamples.Remove(item.Id);
            }
            item.RaiseDisplay();
            Save();
        }
        bool removing;
        lock (_gate) removing = _removing.Contains(item.Id);
        if (!removing)
        {
            if (completed) DownloadCompleted?.Invoke(item);
            if (failed) DownloadFailed?.Invoke(item);
        }
        Pump();
    }

    /// <summary>Waits until nothing is running or queued (used by tests and the command line).</summary>
    public async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (AnyActive)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Downloads did not finish in time");
            await Task.Delay(50).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ speed + autosave

    private void OnTimer()
    {
        double total = 0;
        List<DownloadItem> active;
        lock (_gate) active = _items.Where(i => _running.ContainsKey(i.Id)).ToList();
        long now = Environment.TickCount64;
        foreach (var item in active)
        {
            long bytes = item.Downloaded;
            double speed = item.Speed;
            lock (_gate)
            {
                if (_speedSamples.TryGetValue(item.Id, out var prev) && now > prev.Ticks)
                {
                    double instant = Math.Max(0, bytes - prev.Bytes) * 1000.0 / (now - prev.Ticks);
                    speed = speed <= 0 ? instant : speed * 0.7 + instant * 0.3; // smoothed
                }
                _speedSamples[item.Id] = (bytes, now);
            }
            item.Speed = item.Status.IsActive() ? speed : 0;
            item.RaiseDisplay();
            total += item.Speed;
        }
        if (active.Count > 0) _dirty = true;
        Tick?.Invoke(total);
        if (_dirty && (now / 500) % 4 == 0) Save(); // about every 2 seconds while busy
    }

    // ------------------------------------------------------------------ persistence

    private sealed class StateFile
    {
        public int Version { get; set; } = 1;
        public List<DownloadItem> Items { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly object _saveLock = new();

    public void Save()
    {
        _dirty = false;
        try
        {
            string json;
            lock (_gate)
            {
                var snapshot = new List<DownloadItem>();
                foreach (var i in _items)
                {
                    lock (i.SyncRoot)
                    {
                        // Serialize a copy so segments aren't changed while being written out.
                        var copy = JsonSerializer.Deserialize<DownloadItem>(JsonSerializer.Serialize(i, JsonOptions), JsonOptions)!;
                        snapshot.Add(copy);
                    }
                }
                json = JsonSerializer.Serialize(new StateFile { Items = snapshot }, JsonOptions);
            }
            lock (_saveLock)
            {
                // Never write over a damaged list that hasn't been moved aside yet.
                if (_backupPending) MoveDamagedListAside();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
                AtomicFile.WriteAllText(_statePath, json);
            }
        }
        catch (IOException) { _dirty = true; }
        catch (UnauthorizedAccessException) { _dirty = true; }
    }

    private void MoveDamagedListAside()
    {
        if (File.Exists(_statePath))
        {
            var backup = $"{_statePath}.damaged-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
            File.Move(_statePath, backup);
            DamagedListBackup = backup;
        }
        _backupPending = false;
    }

    /// <summary>Loads the saved list. Downloads that were running when the app closed come back paused.</summary>
    public void Load()
    {
        if (!File.Exists(_statePath)) return;
        StateFile state;
        try
        {
            state = JsonSerializer.Deserialize<StateFile>(File.ReadAllText(_statePath), JsonOptions)
                    ?? throw new InvalidDataException("The download list is empty");
            foreach (var item in state.Items) item.RecalculateDownloaded(); // also proves each entry is usable
        }
        catch (Exception)
        {
            lock (_saveLock)
            {
                _backupPending = true;
                try { MoveDamagedListAside(); }
                catch (IOException) { } // in use: Save tries again before it writes
                catch (UnauthorizedAccessException) { }
            }
            return;
        }
        foreach (var item in state.Items)
        {
            if (item.Status.IsActive() || item.Status == DownloadStatus.Queued) item.Status = DownloadStatus.Paused;
            lock (_gate) _items.Add(item);
            ItemAdded?.Invoke(item);
        }
    }

    public void Dispose()
    {
        List<Task> tasks;
        List<CancellationTokenSource> sources;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            sources = _running.Values.Select(r => r.Cts).ToList();
            tasks = _running.Values.Select(r => r.Task).ToList();
        }
        foreach (var c in sources) TryCancel(c);
        try { Task.WaitAll(tasks.ToArray(), TimeSpan.FromSeconds(5)); } catch { }
        _timer.Dispose();
        Save();
        if (_ownsHttp) _http.Dispose();
    }
}
