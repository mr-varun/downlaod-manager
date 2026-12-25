using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Windows-specific pieces: known folders, start with Windows, browser hosts, sleep, Explorer.</summary>
internal static class WindowsIntegration
{
    public static string DataDir { get; } = AppInfo.TestDir ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VDM");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string StatePath => Path.Combine(DataDir, "downloads.json");
    public static string OrganizeUndoPath => Path.Combine(DataDir, "organise-undo.json");
    public static string LogPath => Path.Combine(DataDir, "error.log");
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "VDM.exe");
    public static string AppDir => AppContext.BaseDirectory;

    // ---------------------------------------------------------- Downloads folder

    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

    public static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(DownloadsFolderId, 0, IntPtr.Zero, out var p) == 0)
            {
                var s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        catch (Exception) { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    // ---------------------------------------------------------- Start with Windows

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void SetStartWithWindows(bool enabled)
    {
        if (AppInfo.TestDir != null) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(AppInfo.InternalName, $"\"{ExePath}\" --background");
        else if (key.GetValue(AppInfo.InternalName) != null) key.DeleteValue(AppInfo.InternalName, false);
    }

    // ---------------------------------------------------------- Browser native messaging host

    private static readonly string[] BrowserHostKeys =
    {
        @"Software\Google\Chrome\NativeMessagingHosts\",
        @"Software\Microsoft\Edge\NativeMessagingHosts\",
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\",
        @"Software\Chromium\NativeMessagingHosts\",
    };

    public static string NativeHostExe => Path.Combine(AppDir, "VDM.NativeHost.exe");
    public static string NativeHostManifestPath => Path.Combine(DataDir, AppInfo.NativeHostName + ".json");

    /// <summary>
    /// Registers VDM's native messaging host for Chrome, Edge, Brave and Chromium (current user only),
    /// so the VDM browser extension can hand downloads to this app. Safe to run on every start.
    /// </summary>
    public static bool RegisterBrowserHost(out string message)
    {
        if (AppInfo.TestDir != null) { message = "Test copy: the browser setup is left alone."; return false; }
        try
        {
            if (!File.Exists(NativeHostExe))
            {
                message = "VDM.NativeHost.exe is missing next to VDM.exe.";
                return false;
            }
            Directory.CreateDirectory(DataDir);
            var manifest = new
            {
                name = AppInfo.NativeHostName,
                description = "Saathi browser bridge",
                path = NativeHostExe,
                type = "stdio",
                allowed_origins = new[] { $"chrome-extension://{ExtensionInfo.Id}/" }
            };
            File.WriteAllText(NativeHostManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            foreach (var k in BrowserHostKeys)
            {
                using var key = Registry.CurrentUser.CreateSubKey(k + AppInfo.NativeHostName);
                key.SetValue("", NativeHostManifestPath);
            }
            message = "Browser integration is set up for Chrome, Edge and Brave.";
            return true;
        }
        catch (Exception ex)
        {
            message = "Couldn't set up browser integration: " + ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------- keep awake

    [Flags]
    private enum ExecutionState : uint
    {
        SystemRequired = 0x00000001,
        Continuous = 0x80000000,
    }

    [DllImport("kernel32.dll")]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState flags);

    private static bool _keepingAwake;

    /// <summary>Stops Windows from sleeping while downloads run. Call from the UI thread.</summary>
    public static void KeepAwake(bool on)
    {
        if (on == _keepingAwake) return;
        _keepingAwake = on;
        try
        {
            SetThreadExecutionState(on ? ExecutionState.Continuous | ExecutionState.SystemRequired : ExecutionState.Continuous);
        }
        catch (Exception) { }
    }

    // ---------------------------------------------------------- Explorer

    public static void OpenFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The file is no longer there.", path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public static void ShowInFolder(string? filePath, string? folder)
    {
        if (filePath != null && File.Exists(filePath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = false });
            return;
        }
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
    }

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    // ---------------------------------------------------------- clipboard listener

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    public const int WM_CLIPBOARDUPDATE = 0x031D;

    // ---------------------------------------------------------- logging

    public static void Log(Exception ex, string where)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {ex}{Environment.NewLine}");
        }
        catch (Exception) { }
    }
}
