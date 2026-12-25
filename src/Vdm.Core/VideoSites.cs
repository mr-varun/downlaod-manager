using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Vdm.Core;

/// <summary>Runs a helper program and hands over its output line by line. Tests replace it with a fake.</summary>
public interface IToolRunner
{
    Task<int> RunAsync(string exe, IReadOnlyList<string> args, Action<string> onOutput, Action<string> onError, CancellationToken ct);
}

public sealed class ProcessToolRunner : IToolRunner
{
    public async Task<int> RunAsync(string exe, IReadOnlyList<string> args, Action<string> onOutput, Action<string> onError,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onError(e.Data); };
        ct.ThrowIfCancellationRequested();
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        // Pausing stops the program and the ffmpeg it may have started; its part files stay for resume.
        using (ct.Register(() => { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }))
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return p.ExitCode;
    }
}

/// <summary>One quality the user can pick for a video page.</summary>
public sealed record VideoChoice(string Label, string Choice, int Height, long SizeEstimate, string Extension);

/// <summary>What yt-dlp found on a video page.</summary>
public sealed class VideoPageInfo
{
    public string Title { get; init; } = "video";
    public double Duration { get; init; }
    public string Site { get; init; } = "";
    public bool IsLive { get; init; }
    public bool IsProtected { get; init; }
    /// <summary>The page was read with the browser's sign-in, so the download needs it too.</summary>
    public bool UsedCookies { get; set; }
    public List<VideoChoice> Choices { get; } = new();
}

/// <summary>
/// Video pages (YouTube and the other sites yt-dlp knows): reads the qualities, and downloads with
/// yt-dlp, which fetches picture and sound in parallel pieces and joins them with ffmpeg. Pausing stops
/// yt-dlp; resuming runs it again on the same part files, which it continues.
/// </summary>
public sealed class VideoSites
{
    public const string ProgressPrefix = "VDMP ";
    public const string FilePrefix = "VDMF ";

    public MediaTools Tools { get; set; }
    public IToolRunner Runner { get; set; }

    public VideoSites(MediaTools? tools = null, IToolRunner? runner = null)
    {
        Tools = tools ?? new MediaTools();
        Runner = runner ?? new ProcessToolRunner();
    }

    private static readonly string[] KnownVideoHosts =
    {
        "youtube.com", "youtu.be", "youtube-nocookie.com", "vimeo.com", "dailymotion.com", "dai.ly", "twitch.tv",
        "facebook.com", "fb.watch", "instagram.com", "twitter.com", "x.com", "tiktok.com", "reddit.com", "v.redd.it",
        "soundcloud.com", "bilibili.com", "rumble.com", "streamable.com", "ted.com", "vk.com", "ok.ru", "bitchute.com",
        "odysee.com", "bandcamp.com", "mixcloud.com", "linkedin.com", "pinterest.com", "imgur.com", "9gag.com",
    };

    /// <summary>True for an address of a page on a well-known video site, which only yt-dlp can read.</summary>
    public static bool IsVideoPage(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
        var host = u.Host.ToLowerInvariant();
        if (!KnownVideoHosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal))) return false;
        if (host.EndsWith("youtube.com", StringComparison.Ordinal) || host.EndsWith("youtube-nocookie.com", StringComparison.Ordinal))
        {
            var path = u.AbsolutePath;
            return path.StartsWith("/watch", StringComparison.Ordinal) || path.StartsWith("/shorts/", StringComparison.Ordinal) ||
                   path.StartsWith("/live/", StringComparison.Ordinal) || path.StartsWith("/embed/", StringComparison.Ordinal);
        }
        // A direct link to a file (a picture, a zip) is a normal download, also on these sites.
        var ext = Path.GetExtension(u.AbsolutePath).ToLowerInvariant();
        if (ext is not ("" or ".html" or ".htm" or ".php") && Categories.For(u.AbsolutePath) != Categories.Other) return false;
        return u.AbsolutePath.Length > 1; // a page, not the site's front page
    }

    // ------------------------------------------------------------------ arguments

    public static bool IsYouTube(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (u.Host is "youtu.be" or "youtube.com" || u.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase));

    private List<string> CommonArgs(string url, string? referrer, string? userAgent, string? cookieFile)
    {
        // yt-dlp plays several YouTube clients itself, so the browser's name must not replace theirs.
        if (IsYouTube(url)) userAgent = referrer = null;
        var a = new List<string> { "--ignore-config", "--no-playlist", "--playlist-items", "1", "--no-warnings" };
        if (Tools.HasFfmpeg) a.AddRange(new[] { "--ffmpeg-location", Tools.FfmpegFolder });
        if (Tools.HasDeno) a.AddRange(new[] { "--js-runtimes", "deno:" + Tools.DenoPath });
        if (!string.IsNullOrWhiteSpace(userAgent)) a.AddRange(new[] { "--user-agent", userAgent! });
        if (!string.IsNullOrWhiteSpace(referrer)) a.AddRange(new[] { "--referer", referrer! });
        if (cookieFile != null) a.AddRange(new[] { "--cookies", cookieFile });
        return a;
    }

    /// <summary>The yt-dlp arguments for one download.</summary>
    public List<string> BuildDownloadArgs(DownloadItem item, AppSettings settings, string workDir, string? cookieFile)
    {
        var a = CommonArgs(item.Url, item.Referrer, item.UserAgent, cookieFile);
        a.AddRange(new[]
        {
            "--newline", "--progress", "--no-simulate", "--no-mtime",
            "--progress-template", "download:" + ProgressPrefix +
                "%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(info.format_id)s",
            "--print", "after_move:" + FilePrefix + "%(filepath)s",
            // yt-dlp works in this download's own folder under a fixed name; VDM moves the finished file.
            "--paths", workDir,
            "--output", "video.%(ext)s",
            "--concurrent-fragments", Math.Clamp(settings.ConnectionsPerDownload, 1, 32).ToString(CultureInfo.InvariantCulture),
            "--retries", Math.Max(1, settings.MaxRetries).ToString(CultureInfo.InvariantCulture),
            "--fragment-retries", Math.Max(1, settings.MaxRetries).ToString(CultureInfo.InvariantCulture),
        });
        if (settings.SpeedLimitKBps > 0) a.AddRange(new[] { "--limit-rate", settings.SpeedLimitKBps + "K" });

        switch (item.MediaChoice)
        {
            case "mp3" when Tools.HasFfmpeg:
                a.AddRange(new[] { "--format", "ba/b", "--extract-audio", "--audio-format", "mp3", "--audio-quality", "0" });
                break;
            case "mp3":
            case "audio":
                a.AddRange(new[] { "--format", "ba[ext=m4a]/ba/b" });
                break;
            default:
                // H.264 with AAC plays on every PC, TV and phone. YouTube has it up to 1080p; above that VP9 comes next.
                var sort = (item.MediaHeight > 0 ? "res:" + item.MediaHeight : "res") + ",fps,vcodec:h264,ext:mp4:m4a";
                if (Tools.HasFfmpeg) a.AddRange(new[] { "--format", "bv*+ba/b", "--format-sort", sort, "--merge-output-format", "mp4" });
                else a.AddRange(new[] { "--format", "b", "--format-sort", sort }); // one file with sound, no joining needed
                break;
        }
        a.Add("--");
        a.Add(item.Url);
        return a;
    }

    public static string ExtensionFor(string? choice, bool hasFfmpeg) => choice switch
    {
        "mp3" when hasFfmpeg => ".mp3",
        "mp3" or "audio" => ".m4a",
        _ => ".mp4",
    };

    // ------------------------------------------------------------------ inspect

    public async Task<VideoPageInfo> InspectAsync(string url, string? referrer, string? userAgent,
        IReadOnlyCollection<BrowserCookie>? cookies, CancellationToken ct)
    {
        if (!Tools.HasYtDlp) throw new FatalDownloadException("The video tools are not installed yet");
        if (IsYouTube(url) && cookies is { Count: > 0 })
        {
            // YouTube may limit an account that is used in a downloader, so the sign-in is only sent
            // when YouTube won't show the video without it.
            try { return await InspectOnceAsync(url, referrer, userAgent, null, ct).ConfigureAwait(false); }
            catch (SignInNeededException) { }
        }
        try { return await InspectOnceAsync(url, referrer, userAgent, cookies, ct).ConfigureAwait(false); }
        catch (SignInNeededException ex) { throw new FatalDownloadException(ex.Message); }
    }

    private sealed class SignInNeededException : Exception
    {
        public SignInNeededException(string message) : base(message) { }
    }

    private async Task<VideoPageInfo> InspectOnceAsync(string url, string? referrer, string? userAgent,
        IReadOnlyCollection<BrowserCookie>? cookies, CancellationToken ct)
    {
        var cookieFile = WriteCookieFile(cookies);
        try
        {
            var args = CommonArgs(url, referrer, userAgent, cookieFile);
            args.AddRange(new[] { "--dump-single-json", "--", url });
            var output = new StringBuilder();
            var errors = new List<string>();
            int code = await Runner.RunAsync(Tools.YtDlpPath, args, l => output.AppendLine(l), errors.Add, ct).ConfigureAwait(false);
            if (code != 0 || output.Length == 0)
            {
                bool signIn = errors.Any(e => e.Contains("sign in", StringComparison.OrdinalIgnoreCase) || e.Contains("private video", StringComparison.OrdinalIgnoreCase));
                if (signIn && cookieFile == null && IsYouTube(url)) throw new SignInNeededException(FriendlyError(errors));
                throw new FatalDownloadException(FriendlyError(errors));
            }
            var info = ParseInfo(output.ToString(), Tools.HasFfmpeg);
            info.UsedCookies = cookieFile != null;
            return info;
        }
        finally
        {
            DeleteQuietly(cookieFile);
        }
    }

    /// <summary>Turns yt-dlp's description of a page into the qualities VDM offers.</summary>
    public static VideoPageInfo ParseInfo(string json, bool hasFfmpeg)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        // A page with several videos: VDM offers the first one.
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            root = entries.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);
            if (root.ValueKind != JsonValueKind.Object) throw new FatalDownloadException("There is no video on this page");
        }
        string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        double Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        var live = Str(root, "live_status");
        double duration = Num(root, "duration");
        var formats = new List<(int Quality, bool Video, bool Audio, long Size, string Ext, double Fps, int Codec, bool Exact)>();
        int total = 0, drm = 0;
        if (root.TryGetProperty("formats", out var fs) && fs.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fs.EnumerateArray())
            {
                total++;
                if (True(f, "has_drm")) { drm++; continue; }
                var vcodec = Str(f, "vcodec");
                var acodec = Str(f, "acodec");
                if (Str(f, "format_note").Contains("storyboard", StringComparison.OrdinalIgnoreCase) || Str(f, "ext") == "mhtml") continue;
                int w = (int)Num(f, "width"), h = (int)Num(f, "height");
                int q = w > 0 && h > 0 ? Math.Min(w, h) : h;
                bool video = vcodec != "none" && (q > 0 || vcodec.Length > 0);
                bool audio = acodec != "none" && (acodec.Length > 0 || vcodec.Length == 0);
                long size = (long)Num(f, "filesize");
                bool exact = size > 0;
                if (size <= 0) size = (long)Num(f, "filesize_approx");
                if (size <= 0 && duration > 0) size = (long)(Num(f, "tbr") * 1000 / 8 * duration);
                formats.Add((q, video && vcodec != "none", audio, size, Str(f, "ext"), Num(f, "fps"), CodecRank(vcodec), exact));
            }
        }

        var info = new VideoPageInfo
        {
            Title = string.IsNullOrWhiteSpace(Str(root, "title")) ? "video" : Str(root, "title"),
            Duration = duration,
            Site = Str(root, "extractor_key"),
            IsLive = True(root, "is_live") || live is "is_live" or "is_upcoming",
            IsProtected = total > 0 && drm == total,
        };

        var sounds = formats.Where(f => f.Audio && !f.Video).ToList();
        if (sounds.Any(f => f.Ext == "m4a")) sounds.RemoveAll(f => f.Ext != "m4a");
        long bestAudio = sounds.Select(f => f.Size).DefaultIfEmpty(0).Max();
        long mp3 = duration > 0 ? (long)(duration * 245_000 / 8) : bestAudio; // VDM's MP3s average about 245 kbit/s
        var usable = formats.Where(f => f.Video && f.Quality > 0 && (hasFfmpeg || f.Audio)).ToList();
        foreach (var g in usable.GroupBy(f => f.Quality).OrderByDescending(g => g.Key))
        {
            // The one yt-dlp will take with the sort order in BuildDownloadArgs: most frames, then the most common codec.
            var pick = g.OrderByDescending(f => Math.Round(f.Fps)).ThenBy(f => f.Codec)
                .ThenByDescending(f => f.Exact).ThenByDescending(f => f.Audio).ThenByDescending(f => f.Size).First();
            long size = pick.Size;
            if (hasFfmpeg && !pick.Audio) size = size > 0 && bestAudio > 0 ? size + bestAudio : size;
            info.Choices.Add(new VideoChoice(QualityLabel(g.Key), "video", g.Key, size, ".mp4"));
        }
        if (info.Choices.Count == 0 && formats.Count(f => f.Video) > 0)
            info.Choices.Add(new VideoChoice("Best quality", "video", 0, formats.Where(f => f.Video).Max(f => f.Size), ".mp4"));
        if (formats.Any(f => f.Audio))
        {
            if (hasFfmpeg) info.Choices.Add(new VideoChoice("Sound only (MP3)", "mp3", 0, mp3, ".mp3"));
            info.Choices.Add(new VideoChoice("Sound only (M4A)", "audio", 0, bestAudio, ".m4a"));
        }
        if (info.Choices.Count == 0 && !info.IsProtected) info.Choices.Add(new VideoChoice("Best quality", "video", 0, -1, ".mp4"));
        return info;
    }

    private static int CodecRank(string vcodec) =>
        vcodec.StartsWith("avc", StringComparison.Ordinal) || vcodec.StartsWith("h264", StringComparison.Ordinal) ? 0 :
        vcodec.StartsWith("hev", StringComparison.Ordinal) || vcodec.StartsWith("hvc", StringComparison.Ordinal) ? 1 :
        vcodec.StartsWith("vp9", StringComparison.Ordinal) || vcodec.StartsWith("vp09", StringComparison.Ordinal) ? 2 :
        vcodec.StartsWith("av01", StringComparison.Ordinal) ? 3 : 4;

    public static string QualityLabel(int q) =>
        q + "p" + (q >= 4320 ? " 8K" : q >= 2160 ? " 4K" : q >= 1440 ? " 2K" : q >= 720 ? " HD" : "");

    // ------------------------------------------------------------------ download

    public static string TempDirFor(DownloadItem item, string folder) => Path.Combine(folder, ".vdm-" + item.Id[..8]);

    public async Task RunAsync(DownloadItem item, AppSettings settings, Action<DownloadItem>? stateChanged, CancellationToken ct)
    {
        if (!Tools.HasYtDlp) throw new FatalDownloadException("The video tools are not installed: open Settings and get them");

        if (!item.Probed)
        {
            DownloadEngine.DeleteTemp(item);
            item.TargetFolder = DownloadEngine.ResolveFolder(item, settings);
            Directory.CreateDirectory(item.TargetFolder);
            var ext = ExtensionFor(item.MediaChoice, Tools.HasFfmpeg);
            var name = FileNameHelper.MediaStem(FileNameHelper.Sanitize(string.IsNullOrWhiteSpace(item.FileName) ? "video" : item.FileName)).Trim();
            item.FileName = (name.Length == 0 ? "video" : name) + ext;
            lock (item.SyncRoot)
            {
                item.Segments.Clear();
                item.Segments.Add(new Segment { Start = 0, End = -1 });
            }
            item.SupportsRange = true; // yt-dlp continues its part files
            item.Probed = true;
            stateChanged?.Invoke(item);
        }
        item.TargetFolder ??= DownloadEngine.ResolveFolder(item, settings);
        Directory.CreateDirectory(item.TargetFolder);
        var tempDir = TempDirFor(item, item.TargetFolder);
        if (!Directory.Exists(tempDir))
        {
            var d = Directory.CreateDirectory(tempDir);
            try { d.Attributes |= FileAttributes.Hidden; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        var cookieFile = WriteCookieFile(item.Cookies);
        var progress = new ProgressState(item, item.TotalSize);
        var errors = new List<string>();
        string? finalPath = null;
        item.Status = DownloadStatus.Downloading;
        item.ActiveConnections = 1;
        try
        {
            var args = BuildDownloadArgs(item, settings, tempDir, cookieFile);
            void OnLine(string line)
            {
                if (line.StartsWith(ProgressPrefix, StringComparison.Ordinal)) progress.Apply(line[ProgressPrefix.Length..]);
                else if (line.StartsWith(FilePrefix, StringComparison.Ordinal)) finalPath = line[FilePrefix.Length..].Trim();
                else lock (errors) errors.Add(line);
            }
            int code = await Runner.RunAsync(Tools.YtDlpPath, args, OnLine, OnLine, ct).ConfigureAwait(false);
            if (code != 0) { lock (errors) throw new FatalDownloadException(FriendlyError(errors)); }
            if (finalPath == null || !File.Exists(finalPath))
                throw new FatalDownloadException("yt-dlp finished but Saathi can't find the video file");
        }
        finally
        {
            item.ActiveConnections = 0;
            item.Stage = "";
            DeleteQuietly(cookieFile);
            lock (item.SyncRoot)
                if (item.Segments.Count == 1) item.Segments[0].Downloaded = progress.Total;
            stateChanged?.Invoke(item);
        }

        finalPath = FileNameHelper.MoveToUnique(finalPath, item.TargetFolder, FileNameHelper.MediaStem(item.FileName) + Path.GetExtension(finalPath));
        try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        long length = new FileInfo(finalPath).Length;
        lock (item.SyncRoot)
            if (item.Segments.Count == 1) item.Segments[0].Downloaded = length;
        item.SetDownloaded(length);
        item.FilePath = finalPath;
        item.FileName = Path.GetFileName(finalPath);
        item.TotalSize = length;
        item.CompletedAt = DateTime.Now;
        item.Status = DownloadStatus.Completed;
    }

    /// <summary>Adds up yt-dlp's progress lines: it downloads picture and sound one after the other.</summary>
    private sealed class ProgressState
    {
        private readonly DownloadItem _item;
        private readonly long _estimate;
        private long _finished; // bytes of streams already complete
        public long Total { get; private set; }

        public ProgressState(DownloadItem item, long estimate)
        {
            _item = item;
            _estimate = estimate;
        }

        public void Apply(string line)
        {
            var p = line.Split('|');
            if (p.Length < 4) return;
            long Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : -1;
            long done = Num(p[1]);
            long size = Num(p[2]);
            if (size <= 0) size = Num(p[3]);
            if (p[0] == "finished")
            {
                _finished += Math.Max(size, Math.Max(done, 0));
                Total = _finished;
                _item.Stage = "Finishing…";
            }
            else if (p[0] == "downloading")
            {
                Total = _finished + Math.Max(done, 0);
                _item.Stage = "";
                long whole = _finished + Math.Max(size, 0);
                // The estimate also counts the sound that comes later; a wrong one is dropped for the real size.
                _item.TotalSize = Math.Max(_estimate > whole && _estimate <= whole * 1.25 ? _estimate : whole, Total);
            }
            _item.SetDownloaded(Total);
        }
    }

    /// <summary>yt-dlp's last ERROR line, in words a user understands.</summary>
    public static string FriendlyError(IReadOnlyList<string> errors)
    {
        var line = errors.LastOrDefault(e => e.StartsWith("ERROR:", StringComparison.Ordinal)) ?? errors.LastOrDefault(e => e.Trim().Length > 0) ?? "";
        var msg = line.StartsWith("ERROR:", StringComparison.Ordinal) ? line[6..].Trim() : line.Trim();
        // "[youtube] abc123: Video unavailable" -> "Video unavailable"
        if (msg.StartsWith('[') && msg.IndexOf("] ", StringComparison.Ordinal) is var close and > 0)
        {
            msg = msg[(close + 2)..];
            var colon = msg.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0 && colon < 40 && !msg[..colon].Contains(' ')) msg = msg[(colon + 2)..];
        }
        var lower = msg.ToLowerInvariant();
        if (lower.Contains("drm")) return "This video is copy-protected (DRM), so it can't be downloaded";
        if (lower.Contains("confirm your age") || lower.Contains("age-restricted"))
            return "The site asks for a sign-in (age check). Sign in in your browser and start the download from there";
        if (lower.Contains("sign in to confirm you") || lower.Contains("not a bot"))
            return "YouTube wants a sign-in for this video. Sign in to YouTube in your browser and start it from there";
        if (lower.Contains("private video")) return "This is a private video";
        if (lower.Contains("unsupported url")) return "Saathi doesn't know how to read videos on this page";
        if (lower.Contains("is not a valid url")) return "This isn't a video address";
        if (msg.Length == 0) return "yt-dlp stopped without saying why";
        return msg.Length > 160 ? msg[..160] + "…" : msg;
    }

    // ------------------------------------------------------------------ cookies

    /// <summary>
    /// Writes the browser's cookies for this download in the cookies.txt format yt-dlp reads, to a temp
    /// file that is deleted as soon as yt-dlp ends. Returns null when there are none.
    /// </summary>
    public static string? WriteCookieFile(IReadOnlyCollection<BrowserCookie>? cookies)
    {
        var text = CookieFileText(cookies);
        if (text == null) return null;
        var path = Path.Combine(Path.GetTempPath(), "vdm-cookies-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    public static string? CookieFileText(IReadOnlyCollection<BrowserCookie>? cookies)
    {
        if (cookies == null || cookies.Count == 0) return null;
        long expires = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
        var sb = new StringBuilder("# Netscape HTTP Cookie File\n");
        int n = 0;
        foreach (var c in cookies)
        {
            var domain = (c.Domain ?? "").Trim().TrimStart('.');
            if (domain.Length == 0 || string.IsNullOrEmpty(c.Name)) continue;
            if ((c.Name + c.Value + c.Path + domain).IndexOfAny(new[] { '\t', '\n', '\r' }) >= 0) continue;
            sb.Append(c.HostOnly ? domain : "." + domain).Append('\t')
              .Append(c.HostOnly ? "FALSE" : "TRUE").Append('\t')
              .Append(string.IsNullOrEmpty(c.Path) ? "/" : c.Path).Append('\t')
              .Append(c.Secure ? "TRUE" : "FALSE").Append('\t')
              .Append(expires.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(c.Name).Append('\t')
              .Append(c.Value ?? "").Append('\n');
            n++;
        }
        return n > 0 ? sb.ToString() : null;
    }

    private static void DeleteQuietly(string? path)
    {
        if (path == null) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
