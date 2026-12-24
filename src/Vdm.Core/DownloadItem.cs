using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Vdm.Core;

/// <summary>The kinds of video download (see <see cref="DownloadItem.Kind"/>).</summary>
public static class MediaKinds
{
    /// <summary>A plain file, also when the link looks like a video page (used for downloads the browser hands over).</summary>
    public const string File = "file";
    public const string Hls = "hls";
    public const string Site = "site";
}

/// <summary>
/// One download. Persistent fields are saved to disk so a download can resume after the app restarts;
/// the rest are live values shown in the download list.
/// </summary>
public sealed class DownloadItem : INotifyPropertyChanged
{
    /// <summary>
    /// When set (by the desktop app), property change notifications are posted to this context,
    /// so the UI always hears about changes on its own thread.
    /// </summary>
    public static SynchronizationContext? NotifyContext { get; set; }

    [JsonIgnore] public object SyncRoot { get; } = new();

    // ---- persistent state -------------------------------------------------
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string? Referrer { get; set; }
    public string? UserAgent { get; set; }

    /// <summary>Browser cookies for this download. Kept in memory only, never written to disk.</summary>
    [JsonIgnore] public IReadOnlyList<BrowserCookie>? Cookies { get; set; }

    private string _fileName = "";
    public string FileName { get => _fileName; set { if (Set(ref _fileName, value)) { OnPropertyChanged(nameof(Category)); } } }

    /// <summary>True when the user typed the file name, so the server's name must not replace it.</summary>
    public bool FileNameFixed { get; set; }

    /// <summary>Base save folder chosen when the download was added.</summary>
    public string SaveFolder { get; set; } = "";

    /// <summary>True when the user picked the folder for this file, so category sub-folders are skipped.</summary>
    public bool FolderFixed { get; set; }

    /// <summary>Final folder after category rules were applied (set when the download first starts).</summary>
    public string? TargetFolder { get; set; }

    /// <summary>Full path of the finished file.</summary>
    public string? FilePath { get; set; }

    private long _totalSize = -1;
    public long TotalSize { get => _totalSize; set { if (Set(ref _totalSize, value)) OnPropertyChanged(nameof(SizeText)); } }

    public bool SupportsRange { get; set; }
    public bool Probed { get; set; }

    /// <summary>Version of the file on the server when this download started, checked before resuming.</summary>
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }

    public List<Segment> Segments { get; set; } = new();

    // ---- videos -------------------------------------------------------------
    /// <summary>Null for a normal file, <see cref="MediaKinds.Hls"/> for a stream VDM joins itself,
    /// <see cref="MediaKinds.Site"/> for a video page that yt-dlp reads (YouTube and others).</summary>
    public string? Kind { get; set; }

    /// <summary>HLS: the playlist of the chosen quality, once known.</summary>
    public string? MediaPlaylistUrl { get; set; }

    /// <summary>Chosen picture quality (1080 for 1080p); 0 = the best there is.</summary>
    public int MediaHeight { get; set; }

    /// <summary>Video pages: "video", "mp3" (sound only, as MP3) or "audio" (sound only, as sent).</summary>
    public string? MediaChoice { get; set; }

    private int _mediaPartsTotal;
    public int MediaPartsTotal { get => _mediaPartsTotal; set { if (Set(ref _mediaPartsTotal, value)) RaiseDisplay(); } }

    private int _mediaPartsDone;
    public int MediaPartsDone { get => _mediaPartsDone; set => Set(ref _mediaPartsDone, value); }

    [JsonIgnore] public bool IsMedia => Kind is MediaKinds.Hls or MediaKinds.Site;

    private DownloadStatus _status = DownloadStatus.Queued;
    public DownloadStatus Status
    {
        get => _status;
        set
        {
            if (Set(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsFinished));
                if (!value.IsActive()) { Speed = 0; ActiveConnections = 0; }
                RaiseDisplay();
            }
        }
    }

    private string? _error;
    public string? Error { get => _error; set { if (Set(ref _error, value)) OnPropertyChanged(nameof(StatusText)); } }

    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    // ---- live values ------------------------------------------------------
    private long _downloaded;
    /// <summary>Bytes written so far (updated by connections; read with <see cref="Downloaded"/>).</summary>
    [JsonIgnore] public long Downloaded => Interlocked.Read(ref _downloaded);

    internal void AddDownloaded(long n) => Interlocked.Add(ref _downloaded, n);

    internal void SetDownloaded(long n) => Interlocked.Exchange(ref _downloaded, n);

    /// <summary>Recomputes <see cref="Downloaded"/> from the segments (after loading or rebuilding).</summary>
    public void RecalculateDownloaded()
    {
        lock (SyncRoot) SetDownloaded(Segments.Sum(s => s.Downloaded));
    }

    private double _speed;
    [JsonIgnore] public double Speed { get => _speed; internal set => Set(ref _speed, value); }

    private int _activeConnections;
    [JsonIgnore] public int ActiveConnections { get => _activeConnections; internal set => Set(ref _activeConnections, value); }

    private string _retryNote = "";
    [JsonIgnore] public string RetryNote { get => _retryNote; internal set { if (Set(ref _retryNote, value)) OnPropertyChanged(nameof(StatusText)); } }

    // ---- display values ---------------------------------------------------
    [JsonIgnore] public string Category => Categories.For(FileName);
    [JsonIgnore] public bool IsFinished => Status == DownloadStatus.Completed;
    [JsonIgnore] public string SizeText => Format.Bytes(TotalSize);

    [JsonIgnore]
    public double Progress
    {
        get
        {
            if (Status == DownloadStatus.Completed) return 100;
            if (Kind == MediaKinds.Hls && MediaPartsTotal > 0) return Math.Min(100, MediaPartsDone * 100.0 / MediaPartsTotal);
            if (TotalSize <= 0) return 0;
            return Math.Min(100, Downloaded * 100.0 / TotalSize);
        }
    }

    [JsonIgnore]
    public string ProgressText =>
        Status == DownloadStatus.Completed ? "100%" :
        TotalSize > 0 || (Kind == MediaKinds.Hls && MediaPartsTotal > 0) ? Progress.ToString("0.0") + "%" :
        Downloaded > 0 ? Format.Bytes(Downloaded) : "";

    [JsonIgnore] public string SpeedText => Status.IsActive() ? Format.Speed(Speed) : "";

    [JsonIgnore]
    public TimeSpan? TimeLeft =>
        Status.IsActive() && Speed > 1 && TotalSize > 0 && Downloaded < TotalSize
            ? TimeSpan.FromSeconds((TotalSize - Downloaded) / Speed)
            : null;

    [JsonIgnore] public string TimeLeftText => Format.Duration(TimeLeft);

    [JsonIgnore]
    public string StatusText => Status switch
    {
        DownloadStatus.Queued => "Queued",
        DownloadStatus.Connecting => string.IsNullOrEmpty(RetryNote) ? "Connecting…" : RetryNote,
        DownloadStatus.Downloading => !string.IsNullOrEmpty(RetryNote) ? RetryNote :
                                      !string.IsNullOrEmpty(Stage) ? Stage :
                                      Kind == MediaKinds.Hls && MediaPartsTotal > 0 ? $"Video piece {MediaPartsDone} of {MediaPartsTotal}" :
                                      ActiveConnections > 1 ? $"Downloading ({ActiveConnections} parts)" : "Downloading",
        DownloadStatus.Paused => "Paused",
        DownloadStatus.Completed => "Complete",
        DownloadStatus.Failed => "Error: " + (Error ?? "unknown"),
        DownloadStatus.Cancelled => "Stopped",
        _ => Status.ToString()
    };

    [JsonIgnore] public string AddedText => AddedAt.ToString("dd MMM yyyy HH:mm");

    /// <summary>A short note in the status line while VDM is doing something other than downloading bytes.</summary>
    private string _stage = "";
    [JsonIgnore] public string Stage { get => _stage; internal set { if (Set(ref _stage, value)) OnPropertyChanged(nameof(StatusText)); } }

    [JsonIgnore] public string ResumeText => !Probed ? "" : SupportsRange ? "Yes" : "No";

    /// <summary>Raises change notifications for the values that move while downloading.</summary>
    public void RaiseDisplay()
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(TimeLeftText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ResumeText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler == null) return;
        var ctx = NotifyContext;
        var args = new PropertyChangedEventArgs(name);
        if (ctx == null || SynchronizationContext.Current == ctx) handler(this, args);
        else ctx.Post(_ => handler(this, args), null);
    }
}
