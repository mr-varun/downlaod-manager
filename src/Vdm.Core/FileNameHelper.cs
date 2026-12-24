using System.Net.Http.Headers;
using System.Text;

namespace Vdm.Core;

public static class FileNameHelper
{
    private static readonly Dictionary<string, string> MimeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/pdf"] = ".pdf",
        ["application/zip"] = ".zip",
        ["application/x-zip-compressed"] = ".zip",
        ["application/x-7z-compressed"] = ".7z",
        ["application/vnd.rar"] = ".rar",
        ["application/x-rar-compressed"] = ".rar",
        ["application/x-msdownload"] = ".exe",
        ["application/x-msi"] = ".msi",
        ["application/gzip"] = ".gz",
        ["video/mp4"] = ".mp4",
        ["video/webm"] = ".webm",
        ["video/x-matroska"] = ".mkv",
        ["audio/mpeg"] = ".mp3",
        ["audio/ogg"] = ".ogg",
        ["image/jpeg"] = ".jpg",
        ["image/png"] = ".png",
        ["image/gif"] = ".gif",
        ["text/plain"] = ".txt",
        ["application/json"] = ".json",
    };

    /// <summary>
    /// Picks a file name: Content-Disposition first (filename* before filename), then the last
    /// path segment of the URL, then "download". Adds an extension from the content type if missing.
    /// </summary>
    public static string Resolve(ContentDispositionHeaderValue? disposition, Uri? url, string? contentType)
    {
        string? name = FromDisposition(disposition);
        if (string.IsNullOrWhiteSpace(name)) name = FromUrl(url);
        if (string.IsNullOrWhiteSpace(name)) name = "download";
        name = Sanitize(name);
        if (string.IsNullOrEmpty(Path.GetExtension(name)) && contentType != null &&
            MimeExtensions.TryGetValue(contentType.Split(';')[0].Trim(), out var ext))
        {
            name += ext;
        }
        return name;
    }

    public static string? FromDisposition(ContentDispositionHeaderValue? cd)
    {
        if (cd == null) return null;
        var star = cd.FileNameStar;
        if (!string.IsNullOrWhiteSpace(star)) return star.Trim().Trim('"');
        var plain = cd.FileName;
        if (!string.IsNullOrWhiteSpace(plain))
        {
            plain = plain.Trim().Trim('"');
            // Some servers send raw UTF-8 bytes as Latin-1; repair when it decodes cleanly.
            try
            {
                var bytes = Encoding.Latin1.GetBytes(plain);
                var utf8 = new UTF8Encoding(false, true).GetString(bytes);
                if (utf8 != plain) plain = utf8;
            }
            catch (DecoderFallbackException) { }
            return plain;
        }
        return null;
    }

    /// <summary>Parses a raw Content-Disposition header string (as sent by the browser extension).</summary>
    public static string? FromDispositionString(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        return ContentDispositionHeaderValue.TryParse(header, out var cd) ? FromDisposition(cd) : null;
    }

    public static string? FromUrl(Uri? url)
    {
        if (url == null) return null;
        var path = url.AbsolutePath;
        var last = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (string.IsNullOrEmpty(last)) return null;
        return Uri.UnescapeDataString(last);
    }

    public static string Sanitize(string name)
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length == 0) result = "download";
        // Windows reserved device names.
        var stem = Path.GetFileNameWithoutExtension(result).ToUpperInvariant();
        string[] reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                              "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
        if (reserved.Contains(stem)) result = "_" + result;
        if (result.Length > 200)
        {
            var ext = Path.GetExtension(result);
            result = result[..(200 - ext.Length)] + ext;
        }
        return result;
    }

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".m3u8", ".m3u", ".mpd", ".ts", ".mp4", ".m4v", ".webm", ".mkv", ".mov", ".flv", ".mp3", ".m4a", ".opus", ".php", ".html", ".htm" };

    /// <summary>The name without a video, playlist or page extension; other dots ("Part 1.5") are kept.</summary>
    public static string MediaStem(string name)
    {
        var ext = Path.GetExtension(name);
        return MediaExtensions.Contains(ext) ? name[..^ext.Length] : name;
    }

    /// <summary>Gives a video's name the right extension: "master.m3u8" becomes "master.ts", "Part 1.5" becomes "Part 1.5.ts".</summary>
    public static string WithExtension(string name, string extension)
    {
        var stem = MediaStem(name);
        return (stem.Trim().Length == 0 ? "video" : stem) + extension;
    }

    /// <summary>Returns a path that doesn't exist yet: "file.zip", "file (1).zip", "file (2).zip"...</summary>
    public static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 1; ; i++)
        {
            path = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(path)) return path;
        }
    }

    /// <summary>
    /// Moves a finished download to its final name without replacing anything, and returns that name.
    /// Two downloads with the same name can finish together, so a name taken in between is tried again.
    /// </summary>
    public static string MoveToUnique(string from, string folder, string fileName)
    {
        while (true)
        {
            var target = UniquePath(folder, fileName);
            try
            {
                File.Move(from, target);
                return target;
            }
            catch (IOException) when (File.Exists(target) && File.Exists(from)) { }
        }
    }

    public static bool MatchesExtensionList(string? fileNameOrUrl, IEnumerable<string> extensions)
    {
        if (string.IsNullOrEmpty(fileNameOrUrl)) return false;
        string name = fileNameOrUrl;
        if (Uri.TryCreate(fileNameOrUrl, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            name = FromUrl(u) ?? "";
        var ext = Path.GetExtension(name).TrimStart('.');
        return ext.Length > 0 && extensions.Any(e => string.Equals(e.Trim().TrimStart('.'), ext, StringComparison.OrdinalIgnoreCase));
    }
}
