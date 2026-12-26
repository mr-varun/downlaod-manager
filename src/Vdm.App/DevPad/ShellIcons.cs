using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Vdm.Core;

namespace Vdm.App;

/// <summary>One entry of the Windows apps list (the same apps as in the Start menu).</summary>
internal sealed record InstalledApp(string Id, string Name, string? Program);

/// <summary>Icons and the list of installed apps, from the Windows shell.</summary>
internal static class ShellIcons
{
    [StructLayout(LayoutKind.Sequential)] private struct Size { public int W, H; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    public static string ShellPath(PadKey key) => key.Kind == PadKinds.App ? @"shell:AppsFolder\" + key.Target : key.Target;

    /// <summary>The key's icon, or null: only apps, files and folders have one, and the thing may be gone.</summary>
    public static byte[]? Png(PadKey key, int size = 128)
    {
        if (key.Kind is not (PadKinds.App or PadKinds.File or PadKinds.Folder)) return null;
        try
        {
            if (Image(ShellPath(key), size) is not { } image) return null;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var m = new MemoryStream();
            encoder.Save(m);
            return m.ToArray();
        }
        catch (Exception) { return null; }
    }

    public static BitmapSource? Image(string shellPath, int size)
    {
        const int iconOnly = 0x4;
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(shellPath, IntPtr.Zero, iid, out var item) != 0 || item == null) return null;
        try
        {
            if (item.GetImage(new Size { W = size, H = size }, iconOnly, out var bitmap) != 0) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    /// <summary>All apps of the Start menu, by name. Takes about a second.</summary>
    public static Task<List<InstalledApp>> AppsAsync() => OnShellThread(() =>
    {
        var apps = new List<InstalledApp>();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
        {
            string id = item.Path, name = item.Name;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
            string? program = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
            string? arguments = item.ExtendedProperty("System.Link.Arguments") as string;
            // With arguments the exe may show something else (web apps in Chrome), so its windows aren't this app's.
            bool own = string.IsNullOrWhiteSpace(arguments) && program != null && Path.IsPathRooted(program) && program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            apps.Add(new InstalledApp(id, name, own ? program : null));
        }
        apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return apps;
    });

    /// <summary>The shell's objects want a thread of the "single apartment" kind.</summary>
    public static Task<T> OnShellThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() => { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }
}
