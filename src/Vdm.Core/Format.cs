using System.Globalization;

namespace Vdm.Core;

public static class Format
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "Unknown";
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        return u == 0
            ? $"{bytes} B"
            : v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " " + Units[u];
    }

    public static string Speed(double bytesPerSecond) =>
        bytesPerSecond <= 0 ? "" : Bytes((long)bytesPerSecond) + "/s";

    public static string Duration(TimeSpan? t)
    {
        if (t is null) return "";
        var v = t.Value;
        if (v.TotalSeconds < 1) return "0s";
        if (v.TotalDays >= 1) return $"{(int)v.TotalDays}d {v.Hours}h";
        if (v.TotalHours >= 1) return $"{(int)v.TotalHours}h {v.Minutes}m";
        if (v.TotalMinutes >= 1) return $"{v.Minutes}m {v.Seconds}s";
        return $"{v.Seconds}s";
    }
}
