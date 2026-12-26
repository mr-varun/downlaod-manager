using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vdm.Core;

/// <summary>What a Dev Pad key opens.</summary>
public static class PadKinds
{
    /// <summary>An installed app; the target is its id in the Windows apps list.</summary>
    public const string App = "app";
    /// <summary>A program or any other file; the target is its full path.</summary>
    public const string File = "file";
    public const string Folder = "folder";
    public const string Web = "web";
    /// <summary>A key combination; the target is like "ctrl+shift+p".</summary>
    public const string Keys = "keys";
    /// <summary>Types the target.</summary>
    public const string Text = "text";
    /// <summary>Runs the target in a command window, in the key's folder.</summary>
    public const string Command = "command";
    /// <summary>One of <see cref="PcActions"/>; the target is its id.</summary>
    public const string Action = "action";
    /// <summary>Several other keys, one after another; the target is their ids with a space between.</summary>
    public const string Steps = "steps";
    public const int MaxText = 5000;

    public static bool IsValid(string? kind, string? target) => !string.IsNullOrWhiteSpace(target) && kind switch
    {
        App => true,
        File or Folder => Path.IsPathRooted(target),
        Web => IsWebAddress(target),
        Keys => PhoneKeys.Parse(target) != null,
        Text or Command => target.Length <= MaxText,
        Action => PcActions.Find(target) != null,
        Steps => true,
        _ => false,
    };

    public static bool IsWebAddress(string? s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.Host.Length > 0;
}

public sealed class PadKey
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";

    /// <summary>For an app: its exe, used to find a window that is already open. Null when unknown.</summary>
    public string? Program { get; set; }

    /// <summary>1 to 6: the G key of a keyboard that opens this too (it sends Ctrl+Alt+Shift+1 ... 6). 0 = none.</summary>
    public int GKey { get; set; }

    /// <summary>For a command: the folder it runs in. Empty = the user's own folder.</summary>
    public string Folder { get; set; } = "";

    /// <summary>Shown in place of the icon. Empty = the usual one.</summary>
    public string Emoji { get; set; } = "";

    /// <summary>One of <see cref="PadLooks.Colors"/>, or empty.</summary>
    public string Color { get; set; } = "";

    internal PadKey Copy() => (PadKey)MemberwiseClone();

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

public sealed class PadPage
{
    public string Id { get; set; } = PadKey.NewId();
    public string Name { get; set; } = "";
    public List<PadKey> Keys { get; set; } = new();
}

/// <summary>
/// The user's Dev Pad: pages of keys, saved in the data folder. Change it through <see cref="Update"/>, which
/// saves and tells the phone. The phone only ever sends a key's id, so it can open nothing that isn't in here.
/// </summary>
public sealed class PadLayout
{
    public const int MaxName = 40, GKeys = 6;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private List<PadPage> _pages;

    /// <summary>Raised after every change, on the thread that made it.</summary>
    public event Action? Changed;

    public PadLayout(string path)
    {
        _path = path;
        _pages = Load(path);
        Normalize(_pages);
    }

    /// <summary>A copy, safe to read on any thread.</summary>
    public List<PadPage> Pages { get { lock (_gate) return Copy(_pages); } }

    public PadKey? Find(string? id)
    {
        lock (_gate) return Copy(_pages).SelectMany(p => p.Keys).FirstOrDefault(k => k.Id == id);
    }

    public void Update(Action<List<PadPage>> change)
    {
        lock (_gate)
        {
            var next = Copy(_pages);
            change(next);
            Normalize(next);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new Saved { Pages = next }, Json));
            _pages = next;
        }
        Changed?.Invoke();
    }

    private static List<PadPage> Copy(List<PadPage> pages) => pages.Select(p => new PadPage
    {
        Id = p.Id, Name = p.Name,
        Keys = p.Keys.Select(k => k.Copy()).ToList(),
    }).ToList();

    private static void Normalize(List<PadPage> pages)
    {
        var seen = new HashSet<string>();
        var gKeys = new HashSet<int>();
        string Unique(string? id) { if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) { id = PadKey.NewId(); seen.Add(id); } return id; }
        static string Name(string? s, string fallback)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) s = fallback;
            return s.Length > MaxName ? s[..MaxName] : s;
        }
        pages.RemoveAll(p => p == null);
        foreach (var p in pages)
        {
            p.Id = Unique(p.Id);
            p.Name = Name(p.Name, "Page");
            p.Keys ??= new();
            p.Keys.RemoveAll(k => k == null || !PadKinds.IsValid(k.Kind, k.Target));
            foreach (var k in p.Keys)
            {
                k.Id = Unique(k.Id);
                k.Name = Name(k.Name, "Key");
                k.Folder = (k.Folder ?? "").Trim();
                k.Emoji = (k.Emoji ?? "").Trim();
                if (new System.Globalization.StringInfo(k.Emoji).LengthInTextElements > 2) k.Emoji = System.Globalization.StringInfo.GetNextTextElement(k.Emoji);
                k.Color = PadLooks.Hex(k.Color) == null ? "" : k.Color;
                if (k.GKey is < 1 or > GKeys || !gKeys.Add(k.GKey)) k.GKey = 0; // one app for each G key
            }
        }
        if (pages.Count == 0) pages.Add(new PadPage { Name = "Home" });
    }

    private static List<PadPage> Load(string path)
    {
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json)?.Pages ?? throw new JsonException("no pages"); }
        catch (JsonException)
        {
            // Keep the damaged file: the next save would write over it.
            File.Move(path, $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
            return new();
        }
    }

    private sealed class Saved { [JsonPropertyName("pages")] public List<PadPage>? Pages { get; set; } }
}
