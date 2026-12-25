using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Vdm.Core;

namespace Vdm.App;

/// <summary>
/// Moves the mouse and types for the phone. Windows doesn't let a normal program do this in a window that runs as
/// administrator, or on the lock screen: there nothing happens.
/// </summary>
internal sealed class InputSender : IDisposable
{
    private const int MoveFlag = 0x1, Wheel = 0x800, SideWheel = 0x1000;
    private const int KeyUp = 0x2, Extended = 0x1, Unicode = 0x4;
    private readonly object _gate = new();
    private readonly Smoother _move = new(0.6), _scroll = new(0.6), _zoom = new(0.6);
    private readonly HashSet<PointerButton> _buttons = new();
    private readonly HashSet<ushort> _held = new();
    private readonly AutoResetEvent _work = new(false);
    private Thread? _thread;
    private volatile bool _stop;

    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y, Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Key, Scan; public int Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct Both { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public int Type; public Both Data; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, [In] Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint how);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int what);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    public void Do(PhoneInput i)
    {
        lock (_gate)
        {
            if (_stop) return;
            switch (i.Kind)
            {
                case InputKind.Move: _move.Add(i.X, i.Y); Wake(); return;
                case InputKind.Scroll: _scroll.Add(i.X, i.Y); Wake(); return;
                case InputKind.Zoom: _zoom.Add(0, i.Y); Wake(); return;
            }
            Step(all: true); // a click or key counts from where the pointer was meant to be
            switch (i.Kind)
            {
                case InputKind.Button: SetButton(i.Button, i.Down); break;
                case InputKind.Hold: Hold(i.Keys[0], i.Down); break;
                case InputKind.Key: Press(i.Keys, i.Times); break;
                case InputKind.Text: Type(i.Text); break;
            }
        }
    }

    /// <summary>Lets go of everything the phone was holding down, when it went away.</summary>
    public void ReleaseAll()
    {
        lock (_gate)
        {
            _move.Clear(); _scroll.Clear(); _zoom.Clear();
            foreach (var b in _buttons.ToList()) SetButton(b, false);
            foreach (var k in _held.ToList()) Hold(k, false);
        }
    }

    public void Dispose()
    {
        ReleaseAll();
        _stop = true;
        _work.Set();
    }

    // ------------------------------------------------------------------ movement: one step for each picture on the screen

    private void Wake()
    {
        if (_thread == null)
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Phone mouse", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
        _work.Set();
    }

    private void Run()
    {
        while (true)
        {
            _work.WaitOne();
            while (!_stop)
            {
                lock (_gate)
                {
                    Step(all: false);
                    if (!_move.HasSteps && !_scroll.HasSteps && !_zoom.HasSteps) break;
                }
                long began = Stopwatch.GetTimestamp();
                if (DwmFlush() != 0 || Stopwatch.GetElapsedTime(began).TotalMilliseconds < 1) Thread.Sleep(8); // no picture to wait for
            }
            if (_stop) return;
        }
    }

    private void Step(bool all)
    {
        var list = new List<Input>(4);
        var (x, y) = _move.Take(all);
        if (x != 0 || y != 0) list.Add(Mouse(MoveFlag, x: x, y: y));
        var (sx, sy) = _scroll.Take(all);
        if (sy != 0) list.Add(Mouse(Wheel, data: sy));
        if (sx != 0) list.Add(Mouse(SideWheel, data: sx));
        var z = _zoom.Take(all).Y;
        if (z != 0)
        {
            bool ctrl = _held.Contains(PhoneKeys.Ctrl);
            if (!ctrl) list.Add(Key(PhoneKeys.Ctrl, false));
            list.Add(Mouse(Wheel, data: z));
            if (!ctrl) list.Add(Key(PhoneKeys.Ctrl, true));
        }
        Send(list);
    }

    // ------------------------------------------------------------------ buttons and keys

    private void SetButton(PointerButton b, bool down)
    {
        if (down ? !_buttons.Add(b) : !_buttons.Remove(b)) return;
        // Windows turns these around for people who swapped their mouse buttons: turn them back.
        if (GetSystemMetrics(23) != 0) b = b switch { PointerButton.Left => PointerButton.Right, PointerButton.Right => PointerButton.Left, _ => b };
        int flag = b switch { PointerButton.Left => 0x2, PointerButton.Right => 0x8, _ => 0x20 };
        Send(new() { Mouse(down ? flag : flag << 1) });
    }

    private void Hold(ushort key, bool down)
    {
        if (down ? !_held.Add(key) : !_held.Remove(key)) return;
        Send(new() { Key(key, !down) });
    }

    private void Press(IReadOnlyList<ushort> keys, int times)
    {
        var with = keys.Take(keys.Count - 1).Where(k => !_held.Contains(k)).ToList();
        var main = keys[^1];
        var list = with.Select(k => Key(k, false)).ToList();
        for (int n = 0; n < times; n++) { list.Add(Key(main, false)); list.Add(Key(main, true)); }
        list.AddRange(with.AsEnumerable().Reverse().Select(k => Key(k, true)));
        Send(list);
    }

    private static void Type(string text)
    {
        var list = new List<Input>(text.Length * 2);
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c is '\n' or '\t')
            {
                var key = c == '\n' ? PhoneKeys.Enter : PhoneKeys.Tab;
                list.Add(Key(key, false));
                list.Add(Key(key, true));
                continue;
            }
            // As a letter, not as a key: the same on every keyboard layout, with Caps Lock on, and for every language.
            list.Add(new Input { Type = 1, Data = new Both { Key = new KeyInput { Scan = c, Flags = Unicode } } });
            list.Add(new Input { Type = 1, Data = new Both { Key = new KeyInput { Scan = c, Flags = Unicode | KeyUp } } });
        }
        Send(list);
    }

    private static Input Mouse(int flags, int x = 0, int y = 0, int data = 0) =>
        new() { Type = 0, Data = new Both { Mouse = new MouseInput { X = x, Y = y, Data = data, Flags = flags } } };

    private static Input Key(ushort key, bool up)
    {
        // Arrows, Home..PgDn, Ins, Del, PrtSc, Win, Menu and the media keys are "extended" keys; without this Shift+arrow doesn't select.
        bool extended = key is >= 0x21 and <= 0x28 or 0x2C or 0x2D or 0x2E or 0x5B or 0x5D or >= 0xAD and <= 0xB3;
        return new() { Type = 1, Data = new Both { Key = new KeyInput { Key = key, Scan = (ushort)MapVirtualKeyW(key, 0), Flags = (extended ? Extended : 0) | (up ? KeyUp : 0) } } };
    }

    private static void Send(List<Input> list)
    {
        if (list.Count > 0) SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<Input>());
    }
}
