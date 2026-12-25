using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vdm.Core;

public sealed class AppSettings
{
    public string SaveFolder { get; set; } = "";
    public bool UseCategoryFolders { get; set; } = true;

    /// <summary>Parallel connections per file (1-32).</summary>
    public int ConnectionsPerDownload { get; set; } = 16;

    /// <summary>How many downloads run at once; the rest wait in the queue.</summary>
    public int MaxConcurrentDownloads { get; set; } = 3;

    /// <summary>Retries per connection on network errors before the download is marked failed.</summary>
    public int MaxRetries { get; set; } = 10;

    /// <summary>Global speed limit in KB/s; 0 means unlimited.</summary>
    public int SpeedLimitKBps { get; set; }

    /// <summary>Smallest part a file is split into, in KB.</summary>
    public int MinSegmentKB { get; set; } = 512;

    public bool MonitorClipboard { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool ShowAddDialogForBrowser { get; set; } = true;
    public bool NotifyOnComplete { get; set; } = true;
    public bool PreventSleepWhileDownloading { get; set; } = true;

    /// <summary>The browser extension also catches any other file at least this big (MB); 0 = only the types below.</summary>
    public int CatchAllLargerThanMB { get; set; } = 5;

    /// <summary>File types the browser extension and clipboard monitor hand to VDM.</summary>
    public List<string> CaptureExtensions { get; set; } = new()
    {
        "zip", "rar", "7z", "tar", "gz", "bz2", "xz", "iso", "img",
        "exe", "msi", "msix", "apk", "dmg", "deb", "rpm",
        "mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v",
        "mp3", "flac", "wav", "aac", "m4a", "ogg",
        "pdf", "epub", "doc", "docx", "xls", "xlsx", "ppt", "pptx",
        "bin", "torrent"
    };

    /// <summary>Ids of the tools (see <see cref="ToolCatalog"/>) the user turned on. Empty: every tool is off.</summary>
    public List<string> EnabledTools { get; set; } = new();

    /// <summary>True only for a finished tool that the user turned on.</summary>
    public bool IsToolOn(string id) => EnabledTools.Contains(id) && ToolCatalog.All.Any(t => t.Id == id && t.Ready);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public void Normalize()
    {
        ConnectionsPerDownload = Math.Clamp(ConnectionsPerDownload, 1, 32);
        MaxConcurrentDownloads = Math.Clamp(MaxConcurrentDownloads, 1, 20);
        MaxRetries = Math.Clamp(MaxRetries, 0, 100);
        SpeedLimitKBps = Math.Max(0, SpeedLimitKBps);
        MinSegmentKB = Math.Clamp(MinSegmentKB, 128, 64 * 1024);
        CatchAllLargerThanMB = Math.Clamp(CatchAllLargerThanMB, 0, 1024 * 1024);
        CaptureExtensions = CaptureExtensions
            .Select(e => e.Trim().TrimStart('.').ToLowerInvariant())
            .Where(e => e.Length > 0).Distinct().ToList();
        EnabledTools = (EnabledTools ?? new()).Where(id => ToolCatalog.All.Any(t => t.Id == id)).Distinct().ToList();
    }

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
                if (s != null) { s.Normalize(); return s; }
            }
        }
        catch (Exception) { /* corrupt settings: fall back to defaults */ }
        var d = new AppSettings();
        d.Normalize();
        return d;
    }

    public void Save(string path)
    {
        Normalize();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}

internal static class AtomicFile
{
    public static void WriteAllText(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
