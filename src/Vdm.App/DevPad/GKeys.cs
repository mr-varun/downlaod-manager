using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Vdm.Core;

namespace Vdm.App;

/// <summary>
/// The G1-G6 keys of a keyboard open Dev Pad apps too. The keyboard's own program sends Ctrl+Alt+Shift+1 ... 6 for
/// them. Only the ones that have an app are taken. Use it on the UI thread.
/// </summary>
internal sealed class GKeys : IDisposable
{
    public static string Combination(int g) => "Ctrl+Alt+Shift+" + g;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);

    private readonly HwndSource _window;
    private readonly PadLayout _pad;
    private readonly HashSet<int> _mine = new();

    /// <summary>G keys that another program has already taken.</summary>
    public HashSet<int> Taken { get; } = new();

    public GKeys(PadLayout pad)
    {
        _pad = pad;
        _window = new HwndSource(new HwndSourceParameters("Saathi keys") { ParentWindow = new IntPtr(-3) /* messages only */, WindowStyle = 0 });
        _window.AddHook(OnMessage);
    }

    public void Update(bool on)
    {
        var want = on ? _pad.Pages.SelectMany(p => p.Keys).Select(k => k.GKey).Where(g => g > 0).ToHashSet() : new();
        foreach (var g in _mine.Except(want).ToList()) { UnregisterHotKey(_window.Handle, g); _mine.Remove(g); }
        Taken.Clear();
        foreach (var g in want.Except(_mine).ToList())
            if (RegisterHotKey(_window.Handle, g, 0x4007 /* alt, ctrl, shift, no repeat */, (uint)('0' + g))) _mine.Add(g);
            else Taken.Add(g);
    }

    private IntPtr OnMessage(IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == 0x312 /* hot key */ && _pad.Pages.SelectMany(p => p.Keys).FirstOrDefault(k => k.GKey == (int)w) is { } key)
        {
            handled = true;
            _ = KeyLauncher.OpenAsync(key);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Update(false);
        _window.Dispose();
    }
}
