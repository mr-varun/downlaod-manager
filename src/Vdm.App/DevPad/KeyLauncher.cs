using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Opens what a Dev Pad key stands for. An app that is already open comes to the front instead.</summary>
internal static class KeyLauncher
{
    public static async Task<(bool Ok, string Message)> OpenAsync(PadKey key, bool another = false)
    {
        var work = ShellIcons.OnShellThread(() => Open(key, another));
        // Windows may be asking something on the PC (administrator rights): tell the phone instead of waiting.
        if (await Task.WhenAny(work, Task.Delay(4000)).ConfigureAwait(false) != work) return (true, "Look at the PC: it is still opening");
        return await work.ConfigureAwait(false);
    }

    private static (bool, string) Open(PadKey key, bool another)
    {
        try
        {
            switch (key.Kind)
            {
                case PadKinds.File when !File.Exists(key.Target):
                case PadKinds.Folder when !Directory.Exists(key.Target):
                    return (false, key.Name + " is no longer there");
                case PadKinds.App:
                    if (!another && BringToFront(key.Target, key.Program)) return (true, "");
                    break;
                case PadKinds.File when IsProgram(key):
                    if (!another && BringToFront(null, key.Target)) return (true, "");
                    break;
                case PadKinds.Web when !PadKinds.IsWebAddress(key.Target):
                    return (false, "This address can't be opened");
            }
            TakeFocusRight();
            using var p = Process.Start(new ProcessStartInfo(ShellIcons.ShellPath(key))
            {
                UseShellExecute = true,
                WorkingDirectory = key.Kind == PadKinds.File ? Path.GetDirectoryName(key.Target)! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            });
            return (true, "");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, "It was cancelled on the PC"); }
        catch (Exception ex)
        {
            WindowsIntegration.Log(ex, "Dev Pad key");
            return (false, key.Name + " couldn't be opened");
        }
    }

    // ------------------------------------------------------------------ windows that are already open

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int what);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int how);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, [In] Input[] inputs, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int what, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant v);

    [StructLayout(LayoutKind.Sequential)] private struct Input { public int Type; public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y, Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Set; public int Id; }
    [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public ushort Type; public ushort R1, R2, R3; public IntPtr Value, Value2; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetAt(int i, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    /// <summary>
    /// Windows lets only the program that got the last input choose the front window. An empty mouse event counts as
    /// input and does nothing else; the started program may then come to the front too.
    /// </summary>
    public static void TakeFocusRight()
    {
        SendInput(1, new Input[1], Marshal.SizeOf<Input>());
        AllowSetForegroundWindow(-1);
    }

    private static bool BringToFront(string? appId, string? program)
    {
        var windows = Windows().Where(h => Belongs(Identify(h), appId, program)).ToList(); // front to back
        if (windows.Count == 0) return false;
        // Already in front: the next press shows the app's next window.
        var target = windows[0] == GetForegroundWindow() ? windows[^1] : windows[0];
        TakeFocusRight();
        if (IsIconic(target)) ShowWindowAsync(target, 9 /* restore */);
        SetForegroundWindow(target);
        return true;
    }

    private static bool IsProgram(PadKey k) => k.Kind == PadKinds.File && k.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for keys whose windows can be found: they show when they are open, and can be closed.</summary>
    public static bool HasWindows(PadKey k) => k.Kind == PadKinds.App || IsProgram(k);

    private static (string? AppId, string? Program) Owner(PadKey k) => k.Kind == PadKinds.App ? (k.Target, k.Program) : (null, k.Target);

    /// <summary>The ids of the keys whose app has a window open now.</summary>
    public static List<string> OpenKeys(IEnumerable<PadKey> keys)
    {
        var windows = Windows().Select(Identify).ToList();
        return keys.Where(HasWindows).Where(k => windows.Any(w => Belongs(w, Owner(k).AppId, Owner(k).Program))).Select(k => k.Id).ToList();
    }

    /// <summary>Asks the app's front window to close, like its X button. The app can still ask to save something.</summary>
    public static (bool, string) Close(PadKey key)
    {
        if (!HasWindows(key)) return (false, "This key has no window to close");
        var (appId, program) = Owner(key);
        var window = Windows().FirstOrDefault(h => Belongs(Identify(h), appId, program));
        if (window == IntPtr.Zero) return (false, key.Name + " isn't open");
        return PostMessageW(window, 0x10 /* close */, IntPtr.Zero, IntPtr.Zero) ? (true, "") : (false, "Windows doesn't allow closing " + key.Name);
    }

    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint message, IntPtr w, IntPtr l);

    private static List<IntPtr> Windows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            const int toolWindow = 0x80, cloaked = 14, owner = 4, exStyle = -20;
            if (IsWindowVisible(h) && GetWindowTextLength(h) > 0 && GetWindow(h, owner) == IntPtr.Zero &&
                (GetWindowLongPtr(h, exStyle).ToInt64() & toolWindow) == 0 &&
                !(DwmGetWindowAttribute(h, cloaked, out var c, 4) == 0 && c != 0)) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Whose window it is: the app id the window gives, the one of its program, and the program's path.</summary>
    private sealed record Identity(string? WindowId, string? ProcessId, string? Path);

    private static Identity Identify(IntPtr h)
    {
        var windowId = WindowAppId(h);
        GetWindowThreadProcessId(h, out int pid);
        var process = OpenProcess(0x1000 /* query limited */, false, pid);
        if (process == IntPtr.Zero) return new(windowId, null, null);
        try
        {
            int n = 512, size = 1024;
            var id = new StringBuilder(n);
            var path = new StringBuilder(size);
            return new(windowId,
                GetApplicationUserModelId(process, ref n, id) == 0 ? id.ToString() : null,
                QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString() : null);
        }
        finally { CloseHandle(process); }
    }

    private static bool Belongs(Identity w, string? appId, string? program)
    {
        static bool Same(string? a, string? b) => a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (Same(appId, w.WindowId)) return true;
        // The window says which app it is; a web app in Chrome is not Chrome.
        if (w.WindowId != null && appId != null && program == null) return false;
        return Same(appId, w.ProcessId) || Same(program, w.Path);
    }

    private static string? WindowAppId(IntPtr h)
    {
        if (SHGetPropertyStoreForWindow(h, typeof(IPropertyStore).GUID, out var store) != 0 || store == null) return null;
        try
        {
            var key = new PropertyKey { Set = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 }; // AppUserModel.ID
            if (store.GetValue(key, out var v) != 0) return null;
            var id = v.Type == 31 /* text */ ? Marshal.PtrToStringUni(v.Value) : null;
            PropVariantClear(ref v);
            return string.IsNullOrEmpty(id) ? null : id;
        }
        finally { Marshal.ReleaseComObject(store); }
    }
}
