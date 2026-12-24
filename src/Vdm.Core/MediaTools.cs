using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Vdm.Core;

/// <summary>One helper program VDM can download from its official release page.</summary>
public sealed record ToolDownload(string Name, string Url, string ChecksumUrl, string AssetName, string Purpose);

/// <summary>
/// The video tools VDM uses for video sites: yt-dlp reads the page (YouTube and over a thousand other
/// sites), ffmpeg joins picture and sound, and Deno runs the JavaScript YouTube needs. They live in
/// %LOCALAPPDATA%\VDM\tools and are downloaded only when the user asks for them.
/// </summary>
public sealed class MediaTools
{
    public static readonly ToolDownload YtDlp = new("yt-dlp",
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS",
        "yt-dlp.exe", "reads video pages");

    public static readonly ToolDownload Ffmpeg = new("ffmpeg",
        "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip",
        "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/checksums.sha256",
        "ffmpeg-master-latest-win64-gpl-shared.zip", "joins picture and sound");

    public static readonly ToolDownload Deno = new("Deno",
        "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip",
        "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip.sha256sum",
        "deno-x86_64-pc-windows-msvc.zip", "runs YouTube's player code");

    public string Folder { get; }

    public MediaTools(string? folder = null)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VDM", "tools");
    }

    public string YtDlpPath => Path.Combine(Folder, "yt-dlp.exe");
    public string FfmpegFolder => Path.Combine(Folder, "ffmpeg");
    public string FfmpegPath => Path.Combine(FfmpegFolder, "ffmpeg.exe");
    public string DenoPath => Path.Combine(Folder, "deno.exe");

    public bool HasYtDlp => File.Exists(YtDlpPath);
    public bool HasFfmpeg => File.Exists(FfmpegPath);
    public bool HasDeno => File.Exists(DenoPath);
    public bool Ready => HasYtDlp && HasFfmpeg && HasDeno;

    public string StatusText =>
        Ready ? "Video tools are ready (yt-dlp " + (YtDlpDate() ?? "") + ")" :
        !HasYtDlp && !HasFfmpeg && !HasDeno ? "Video tools are not installed yet" :
        "Some video tools are missing: " + string.Join(", ", new[] { HasYtDlp ? null : "yt-dlp", HasFfmpeg ? null : "ffmpeg", HasDeno ? null : "Deno" }.Where(n => n != null));

    private string? YtDlpDate()
    {
        try { return HasYtDlp ? File.GetLastWriteTime(YtDlpPath).ToString("dd MMM yyyy") : null; } catch { return null; }
    }

    /// <summary>
    /// Downloads the missing tools (and always a fresh yt-dlp when <paramref name="updateYtDlp"/> is set),
    /// checks each file against the checksum its release publishes, then puts it in place.
    /// </summary>
    public async Task InstallAsync(HttpClient http, IProgress<string>? progress, bool updateYtDlp, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        var work = Path.Combine(Folder, "download");
        Directory.CreateDirectory(work);
        try
        {
            if (updateYtDlp || !HasYtDlp)
            {
                var exe = await FetchVerifiedAsync(http, YtDlp, work, progress, ct).ConfigureAwait(false);
                ReplaceFile(exe, YtDlpPath);
            }
            if (!HasFfmpeg)
            {
                var zip = await FetchVerifiedAsync(http, Ffmpeg, work, progress, ct).ConfigureAwait(false);
                progress?.Report("Unpacking ffmpeg…");
                var target = FfmpegFolder + ".new";
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.CreateDirectory(target);
                using (var archive = ZipFile.OpenRead(zip))
                {
                    // The program and its libraries are in the zip's bin folder.
                    foreach (var e in archive.Entries.Where(e => e.Name.Length > 0 && e.FullName.Replace('\\', '/').Contains("/bin/")))
                        e.ExtractToFile(Path.Combine(target, e.Name), overwrite: true);
                }
                if (!File.Exists(Path.Combine(target, "ffmpeg.exe"))) throw new IOException("The ffmpeg download has no ffmpeg.exe");
                if (Directory.Exists(FfmpegFolder)) Directory.Delete(FfmpegFolder, true);
                Directory.Move(target, FfmpegFolder);
                File.Delete(zip);
            }
            if (!HasDeno)
            {
                var zip = await FetchVerifiedAsync(http, Deno, work, progress, ct).ConfigureAwait(false);
                progress?.Report("Unpacking Deno…");
                var tmp = Path.Combine(work, "deno.exe");
                using (var archive = ZipFile.OpenRead(zip))
                {
                    var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("deno.exe", StringComparison.OrdinalIgnoreCase))
                                ?? throw new IOException("The Deno download has no deno.exe");
                    entry.ExtractToFile(tmp, overwrite: true);
                }
                ReplaceFile(tmp, DenoPath);
                File.Delete(zip);
            }
            progress?.Report(StatusText);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void ReplaceFile(string from, string to)
    {
        if (File.Exists(to)) File.Delete(to);
        File.Move(from, to);
    }

    private static async Task<string> FetchVerifiedAsync(HttpClient http, ToolDownload tool, string work, IProgress<string>? progress,
        CancellationToken ct)
    {
        progress?.Report($"Getting {tool.Name} ({tool.Purpose})…");
        var sums = await http.GetStringAsync(tool.ChecksumUrl, ct).ConfigureAwait(false);
        var expected = ChecksumFor(sums, tool.AssetName)
                       ?? throw new IOException($"Couldn't find the checksum of {tool.AssetName}");

        var path = Path.Combine(work, tool.AssetName);
        using (var resp = await http.GetAsync(tool.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(path);
            var buffer = new byte[256 * 1024];
            long done = 0, lastReport = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                if (done - lastReport > 2 * 1024 * 1024)
                {
                    lastReport = done;
                    progress?.Report($"Getting {tool.Name}: {Format.Bytes(done)}" + (total > 0 ? " of " + Format.Bytes(total) : ""));
                }
            }
        }
        progress?.Report($"Checking {tool.Name}…");
        string actual;
        await using (var f = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new IOException($"The {tool.Name} download doesn't match its published checksum, so it wasn't used");
        }
        return path;
    }

    private static readonly Regex Sha256 = new("\\b[0-9a-fA-F]{64}\\b", RegexOptions.Compiled);

    /// <summary>Finds the SHA-256 of <paramref name="asset"/> in a checksum file ("hash  name" lines, or one hash).</summary>
    public static string? ChecksumFor(string sums, string asset)
    {
        var lines = sums.Replace("\r", "").Split('\n');
        foreach (var line in lines)
        {
            var parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^1].TrimStart('*').Equals(asset, StringComparison.Ordinal) && Sha256.IsMatch(parts[0]))
                return parts[0];
        }
        var all = Sha256.Matches(sums);
        return all.Count == 1 ? all[0].Value : null;
    }
}
