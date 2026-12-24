using System.Globalization;
using System.Text.RegularExpressions;

namespace Vdm.Core;

/// <summary>One quality of an HLS stream, from a master playlist.</summary>
public sealed class HlsVariant
{
    public Uri Url { get; init; } = null!;
    public long Bandwidth { get; init; }
    public string? Resolution { get; init; }
    /// <summary>Sound kept in its own playlist (the picture playlist then has no sound), or null.</summary>
    public Uri? AudioUrl { get; init; }

    /// <summary>Quality the way video sites name it: the short side of the picture (1080 for 1920x1080).</summary>
    public int Height
    {
        get
        {
            if (Resolution?.Split('x') is not [var w, var h]) return 0;
            return int.TryParse(w, out var wi) && int.TryParse(h, out var hi) ? Math.Min(wi, hi) : 0;
        }
    }

    public string Label =>
        Height > 0 ? $"{Height}p" + (Bandwidth > 0 ? $"  ({Bandwidth / 1000:N0} kbit/s)" : "") :
        Bandwidth > 0 ? $"{Bandwidth / 1000:N0} kbit/s" : "Default";
}

/// <summary>One piece of an HLS media playlist.</summary>
public sealed class HlsSegment
{
    public Uri Url { get; init; } = null!;
    public double Duration { get; init; }
    public long Sequence { get; init; }
    /// <summary>NONE, AES-128, or a method VDM can't handle (SAMPLE-AES and DRM schemes).</summary>
    public string KeyMethod { get; init; } = "NONE";
    public Uri? KeyUrl { get; init; }
    public byte[]? KeyIv { get; init; }
    public long? RangeLength { get; init; }
    public long RangeOffset { get; init; }
}

/// <summary>
/// An HLS playlist (.m3u8): either a master playlist that lists the qualities, or a media playlist
/// that lists the pieces of one quality. Only the tags VDM needs are read.
/// </summary>
public sealed class HlsPlaylist
{
    public bool IsMaster => Variants.Count > 0;
    public List<HlsVariant> Variants { get; } = new();
    public List<HlsSegment> Segments { get; } = new();
    /// <summary>fMP4 streams start with an init piece that must be written first.</summary>
    public Uri? MapUrl { get; private set; }
    public long? MapRangeLength { get; private set; }
    public long MapRangeOffset { get; private set; }
    /// <summary>False for live streams, which keep growing.</summary>
    public bool IsComplete { get; private set; }

    public double Duration => Segments.Sum(s => s.Duration);
    public bool IsProtected => Segments.Any(s => s.KeyMethod is not ("NONE" or "AES-128"));
    public string FileExtension => MapUrl != null ? ".mp4" : ".ts";

    public static bool LooksLikeHls(string? url, string? contentType = null)
    {
        var ct = (contentType ?? "").ToLowerInvariant();
        if (ct.Contains("mpegurl")) return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The best quality: highest resolution, then highest bandwidth.</summary>
    public HlsVariant? Best() => Variants.OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).FirstOrDefault();

    /// <summary>The best quality not above <paramref name="height"/> (0 = best of all).</summary>
    public HlsVariant? Pick(int height)
    {
        if (height <= 0) return Best();
        return Variants.Where(v => v.Height > 0 && v.Height <= height)
                   .OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).FirstOrDefault()
               ?? Variants.OrderBy(v => v.Height).ThenByDescending(v => v.Bandwidth).FirstOrDefault();
    }

    private static readonly Regex AttrRegex = new("([A-Z0-9-]+)=(\"[^\"]*\"|[^,]*)", RegexOptions.Compiled);

    private static Dictionary<string, string> Attributes(string s)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttrRegex.Matches(s)) d[m.Groups[1].Value] = m.Groups[2].Value.Trim('"');
        return d;
    }

    public static HlsPlaylist Parse(string text, Uri baseUrl)
    {
        var lines = text.TrimStart('\uFEFF').Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || !lines[0].StartsWith("#EXTM3U", StringComparison.Ordinal))
            throw new FormatException("This isn't an HLS playlist (no #EXTM3U at the top)");
        var p = new HlsPlaylist();
        var audioGroups = new Dictionary<string, Uri>(StringComparer.Ordinal);
        var variants = new List<(Uri Url, Dictionary<string, string> Attrs)>();
        Dictionary<string, string>? pendingVariant = null;
        double pendingDuration = 0;
        long sequence = 0;
        string keyMethod = "NONE";
        Uri? keyUrl = null;
        byte[]? keyIv = null;
        long? rangeLength = null;
        long rangeOffset = -1;
        var lastRangeEnd = new Dictionary<Uri, long>();

        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) { pendingVariant = Attributes(line[18..]); continue; }
            if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                var a = Attributes(line[13..]);
                if (a.GetValueOrDefault("TYPE") == "AUDIO" && a.TryGetValue("GROUP-ID", out var g) && a.TryGetValue("URI", out var au) &&
                    (!audioGroups.ContainsKey(g) || a.GetValueOrDefault("DEFAULT") == "YES"))
                    audioGroups[g] = new Uri(baseUrl, au);
                continue;
            }
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal)) { long.TryParse(line[22..], out sequence); continue; }
            if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                double.TryParse(line[8..].Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out pendingDuration);
                continue;
            }
            if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
            {
                var a = Attributes(line[11..]);
                keyMethod = a.GetValueOrDefault("METHOD", "NONE").ToUpperInvariant();
                keyUrl = null;
                if (keyMethod != "NONE" && a.TryGetValue("URI", out var ku) &&
                    !ku.StartsWith("skd:", StringComparison.OrdinalIgnoreCase) && !ku.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    keyUrl = new Uri(baseUrl, ku);
                if (keyMethod == "AES-128" && keyUrl == null) keyMethod = "UNSUPPORTED-KEY";
                if (a.TryGetValue("KEYFORMAT", out var kf) && kf != "identity" && keyMethod == "AES-128") keyMethod = "DRM";
                keyIv = a.TryGetValue("IV", out var iv) ? ParseIv(iv) : null;
                continue;
            }
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                var a = Attributes(line[11..]);
                if (p.MapUrl == null && a.TryGetValue("URI", out var mu))
                {
                    p.MapUrl = new Uri(baseUrl, mu);
                    if (a.TryGetValue("BYTERANGE", out var br)) (p.MapRangeLength, p.MapRangeOffset) = ParseRange(br, 0);
                }
                continue;
            }
            if (line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.Ordinal))
            {
                (rangeLength, rangeOffset) = ParseRange(line[17..], -1);
                continue;
            }
            if (line.StartsWith("#EXT-X-ENDLIST", StringComparison.Ordinal) ||
                line.Equals("#EXT-X-PLAYLIST-TYPE:VOD", StringComparison.Ordinal)) { p.IsComplete = true; continue; }
            if (line.StartsWith('#')) continue;

            var url = new Uri(baseUrl, line);
            if (pendingVariant != null)
            {
                variants.Add((url, pendingVariant));
                pendingVariant = null;
                continue;
            }
            long offset = 0;
            if (rangeLength != null)
                offset = rangeOffset >= 0 ? rangeOffset : lastRangeEnd.GetValueOrDefault(url);
            p.Segments.Add(new HlsSegment
            {
                Url = url, Duration = pendingDuration, Sequence = sequence, KeyMethod = keyMethod, KeyUrl = keyUrl, KeyIv = keyIv,
                RangeLength = rangeLength, RangeOffset = offset,
            });
            if (rangeLength != null) lastRangeEnd[url] = offset + rangeLength.Value;
            sequence++;
            pendingDuration = 0;
            rangeLength = null;
            rangeOffset = -1;
        }

        // Audio groups may be listed after the variants that use them, so they are matched at the end.
        foreach (var (url, a) in variants)
        {
            p.Variants.Add(new HlsVariant
            {
                Url = url,
                Bandwidth = long.TryParse(a.GetValueOrDefault("BANDWIDTH"), out var b) ? b : 0,
                Resolution = a.GetValueOrDefault("RESOLUTION"),
                AudioUrl = a.TryGetValue("AUDIO", out var group) && audioGroups.TryGetValue(group, out var au) ? au : null,
            });
        }
        if (p.IsMaster) p.IsComplete = true;
        return p;
    }

    private static (long, long) ParseRange(string s, long noOffset)
    {
        var parts = s.Trim('"').Split('@');
        long len = long.Parse(parts[0], CultureInfo.InvariantCulture);
        long off = parts.Length > 1 ? long.Parse(parts[1], CultureInfo.InvariantCulture) : noOffset;
        return (len, off);
    }

    private static byte[]? ParseIv(string iv)
    {
        var hex = iv.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? iv[2..] : iv;
        if (hex.Length == 0 || hex.Length > 32) return null;
        try { return Convert.FromHexString(hex.PadLeft(32, '0')); } catch (FormatException) { return null; }
    }

    /// <summary>The IV HLS uses when the playlist gives none: the piece's sequence number, big-endian.</summary>
    public static byte[] SequenceIv(long sequence)
    {
        var iv = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), sequence);
        return iv;
    }
}
