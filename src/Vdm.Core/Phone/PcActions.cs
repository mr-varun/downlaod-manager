namespace Vdm.Core;

/// <summary>Something the PC itself can do for a Dev Pad key.</summary>
/// <param name="Id">Saved in the key: never change it.</param>
/// <param name="Ask">The phone asks "are you sure?" first.</param>
public sealed record PcAction(string Id, string Name, string Emoji, bool Ask = false);

public static class PcActions
{
    public static IReadOnlyList<PcAction> All { get; } = new PcAction[]
    {
        new("lock", "Lock the PC", "🔒"),
        new("screenoff", "Screen off", "🌙"),
        new("sleep", "Sleep", "💤", Ask: true),
        new("restart", "Restart", "🔄", Ask: true),
        new("shutdown", "Shut down", "⏻", Ask: true),
        new("play", "Play / pause", "⏯"),
        new("next", "Next track", "⏭"),
        new("prev", "Previous track", "⏮"),
        new("mute", "Mute", "🔇"),
        new("volup", "Volume up", "🔊"),
        new("voldown", "Volume down", "🔉"),
        new("screenshot", "Screenshot", "📸"),
        new("desktop", "Show desktop", "🖥"),
        new("windows", "All windows", "🗂"),
        new("taskmgr", "Task Manager", "📊"),
    };

    public static PcAction? Find(string? id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>What the PC page on the phone may do without a key for it. Nothing here can lose work.</summary>
    public static bool OnPcPage(string id) => id is "volume" or "mute" or "play" or "next" or "prev" or "lock" or "screenoff" or "pause" or "resume";
}

/// <summary>How a key looks when it doesn't show an app's own icon.</summary>
public static class PadLooks
{
    public static IReadOnlyList<(string Id, string Hex)> Colors { get; } = new[]
    {
        ("blue", "#1d4ed8"), ("violet", "#7c3aed"), ("pink", "#be185d"), ("red", "#b91c1c"), ("orange", "#b45309"), ("green", "#047857"), ("teal", "#0e7490"), ("gray", "#475569"),
    };

    public static string? Hex(string? id) => Colors.FirstOrDefault(c => c.Id == id).Hex;

    /// <summary>The key's own emoji, or the one of its kind. Null: show the icon, or the first letter.</summary>
    public static string? Emoji(PadKey k) => k.Emoji.Length > 0 ? k.Emoji : k.Kind switch
    {
        PadKinds.Keys => "⌨️",
        PadKinds.Text => "📝",
        PadKinds.Command => "⚡",
        PadKinds.Steps => "🚀",
        PadKinds.Action => PcActions.Find(k.Target)?.Emoji,
        _ => null,
    };
}
