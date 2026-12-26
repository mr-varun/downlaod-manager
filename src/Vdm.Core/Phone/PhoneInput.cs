using System.Text.Json;

namespace Vdm.Core;

public enum InputKind { Move, Scroll, Zoom, Button, Hold, Key, Text }
public enum PointerButton { Left, Right, Middle }

/// <summary>One thing the phone's touchpad or keyboard asks for, already checked.</summary>
public sealed record PhoneInput(InputKind Kind)
{
    public double X { get; init; }
    public double Y { get; init; }
    public PointerButton Button { get; init; }
    public bool Down { get; init; }
    /// <summary>Windows virtual-key codes: the held keys first, the pressed key last.</summary>
    public IReadOnlyList<ushort> Keys { get; init; } = Array.Empty<ushort>();
    public int Times { get; init; } = 1;
    public string Text { get; init; } = "";

    public const int MaxText = 1000, MaxTimes = 200;
    private const double MaxStep = 4000;

    /// <summary>Reads one message. Null when it isn't one of these, or when something in it is wrong.</summary>
    public static PhoneInput? Read(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return null;
        string Str(string n) => m.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        double? Num(string n) => m.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, -MaxStep, MaxStep) : null;
        switch (Str("t"))
        {
            case "move":
                return Num("x") is { } mx && Num("y") is { } my ? new(InputKind.Move) { X = mx, Y = my } : null;
            case "scroll":
                return Num("x") is { } sx && Num("y") is { } sy ? new(InputKind.Scroll) { X = sx, Y = sy } : null;
            case "zoom":
                return Num("y") is { } z ? new(InputKind.Zoom) { Y = z } : null;
            case "button":
                if (!m.TryGetProperty("down", out var down) || down.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                PointerButton? b = Str("b") switch { "left" => PointerButton.Left, "right" => PointerButton.Right, "middle" => PointerButton.Middle, _ => null };
                return b == null ? null : new(InputKind.Button) { Button = b.Value, Down = down.GetBoolean() };
            case "hold": // Ctrl, Alt, Shift or Win stays down until it's let go
                if (PhoneKeys.Modifier(Str("k")) is not { } held || !m.TryGetProperty("down", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                return new(InputKind.Hold) { Keys = new[] { held }, Down = on.GetBoolean() };
            case "key":
                if (PhoneKeys.Code(Str("k")) is not { } main) return null;
                var keys = new List<ushort>();
                if (m.TryGetProperty("mods", out var mods))
                {
                    if (mods.ValueKind != JsonValueKind.Array) return null;
                    foreach (var x in mods.EnumerateArray())
                    {
                        if (x.ValueKind != JsonValueKind.String || PhoneKeys.Modifier(x.GetString()!) is not { } mod) return null;
                        if (mod != main && !keys.Contains(mod)) keys.Add(mod);
                    }
                }
                keys.Add(main);
                return new(InputKind.Key) { Keys = keys, Times = (int)Math.Clamp(Num("n") ?? 1, 1, MaxTimes) };
            case "text":
                var text = Str("s");
                return text.Length is > 0 and <= MaxText ? new(InputKind.Text) { Text = text } : null;
            default: return null;
        }
    }
}

/// <summary>The key names the phone page uses, and the Windows virtual-key codes behind them.</summary>
public static class PhoneKeys
{
    public const ushort Ctrl = 0x11, Alt = 0x12, Shift = 0x10, Win = 0x5B, Enter = 0x0D, Tab = 0x09;

    private static readonly Dictionary<string, ushort> Codes = Build();

    private static Dictionary<string, ushort> Build()
    {
        var d = new Dictionary<string, ushort>(StringComparer.Ordinal)
        {
            ["ctrl"] = Ctrl, ["alt"] = Alt, ["shift"] = Shift, ["win"] = Win,
            ["enter"] = Enter, ["tab"] = Tab, ["esc"] = 0x1B, ["back"] = 0x08, ["del"] = 0x2E, ["ins"] = 0x2D, ["space"] = 0x20,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["pgup"] = 0x21, ["pgdn"] = 0x22, ["end"] = 0x23, ["home"] = 0x24,
            ["print"] = 0x2C, ["menu"] = 0x5D, ["caps"] = 0x14,
            ["mute"] = 0xAD, ["voldown"] = 0xAE, ["volup"] = 0xAF, ["next"] = 0xB0, ["prev"] = 0xB1, ["play"] = 0xB3,
            [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE, ["/"] = 0xBF, ["`"] = 0xC0, ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
        };
        for (char c = 'a'; c <= 'z'; c++) d[c.ToString()] = (ushort)(c - 'a' + 'A');
        for (char c = '0'; c <= '9'; c++) d[c.ToString()] = c;
        for (int i = 1; i <= 12; i++) d["f" + i] = (ushort)(0x6F + i);
        return d;
    }

    public static ushort? Code(string name) => Codes.TryGetValue(name, out var c) ? c : null;
    /// <summary>Reads a combination a person typed, like "Ctrl + Shift+P". Null when a part isn't a key. Only the last part may be a normal key.</summary>
    public static IReadOnlyList<ushort>? Parse(string? text)
    {
        var parts = (text ?? "").Split('+').Select(p => p.Trim().ToLowerInvariant()).Select(p => Other.TryGetValue(p, out var o) ? o : p).ToList();
        var keys = new List<ushort>();
        for (int i = 0; i < parts.Count; i++)
        {
            if ((i < parts.Count - 1 ? Modifier(parts[i]) : Code(parts[i])) is not { } code || keys.Contains(code)) return null;
            keys.Add(code);
        }
        return keys;
    }

    private static readonly Dictionary<string, string> Other = new()
    {
        ["control"] = "ctrl", ["windows"] = "win", ["escape"] = "esc", ["return"] = "enter", ["delete"] = "del", ["insert"] = "ins", ["backspace"] = "back",
        ["pageup"] = "pgup", ["pagedown"] = "pgdn", ["prtsc"] = "print", ["printscreen"] = "print", ["plus"] = "=", ["minus"] = "-",
    };

    public static ushort? Modifier(string name) => name is "ctrl" or "alt" or "shift" or "win" ? Codes[name] : null;
}

/// <summary>
/// Adds up small movements and gives them out in whole steps. Wi-Fi sometimes delivers several movements at once;
/// taking only a part of what is waiting each time turns that jump into a short, smooth slide. Nothing is lost.
/// </summary>
public sealed class Smoother
{
    private readonly double _part;
    private double _x, _y;

    /// <param name="part">How much of the waiting movement one step takes (1 = everything).</param>
    public Smoother(double part) => _part = part;

    public void Add(double x, double y) { _x += x; _y += y; }
    public bool HasSteps => Math.Abs(_x) >= 1 || Math.Abs(_y) >= 1;
    public void Clear() => _x = _y = 0;

    public (int X, int Y) Take(bool all = false) => (Take(ref _x, all), Take(ref _y, all));

    private int Take(ref double v, bool all)
    {
        double want = all ? v : v * _part;
        int whole = (int)(Math.Abs(want) >= 1 ? want : Math.Abs(v) >= 1 ? Math.Sign(v) : 0);
        v -= whole;
        return whole;
    }
}
