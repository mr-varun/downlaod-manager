using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Does what a Dev Pad key is for, whatever its kind.</summary>
internal sealed class KeyRunner
{
    private readonly PadLayout _pad;
    private readonly InputSender _input;

    /// <summary>Something went wrong after the key was already answered. May be raised on any thread.</summary>
    public event Action<string>? Failed;

    public KeyRunner(PadLayout pad, InputSender input) => (_pad, _input) = (pad, input);

    public Task<(bool Ok, string Message)> RunAsync(PadKey key, string how = "")
    {
        if (how == "close") return ShellIcons.OnShellThread(() => KeyLauncher.Close(key));
        switch (key.Kind)
        {
            case PadKinds.Keys when PhoneKeys.Parse(key.Target) is { } keys:
                _input.Do(new PhoneInput(InputKind.Key) { Keys = keys });
                return Done();
            case PadKinds.Text:
                _input.Do(new PhoneInput(InputKind.Text) { Text = key.Target });
                return Done();
            case PadKinds.Action: return Task.Run(() => DoAction(key.Target));
            case PadKinds.Command: return Task.FromResult(Command(key));
            case PadKinds.Steps: return Task.FromResult(Steps(key));
            default: return KeyLauncher.OpenAsync(key, how == "new");
        }
    }

    private static Task<(bool, string)> Done(string message = "") => Task.FromResult((true, message));

    private (bool, string) Steps(PadKey key)
    {
        // Not a key with steps inside: that could go round and round.
        var steps = key.Target.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(_pad.Find).OfType<PadKey>().Where(k => k.Kind != PadKinds.Steps).ToList();
        if (steps.Count == 0) return (false, "The keys in it are no longer there");
        _ = Task.Run(async () =>
        {
            foreach (var step in steps)
            {
                var (ok, message) = await RunAsync(step).ConfigureAwait(false);
                if (!ok) Failed?.Invoke(message);
                // A window needs a moment before the next step can type into it.
                await Task.Delay(step.Kind is PadKinds.Keys or PadKinds.Text or PadKinds.Action ? 300 : 1200).ConfigureAwait(false);
            }
        });
        return (true, steps.Count == 1 ? "" : $"Opening {steps.Count} things");
    }

    private static (bool, string) Command(PadKey key)
    {
        var folder = key.Folder.Length > 0 ? key.Folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Directory.Exists(folder)) return (false, "The folder of " + key.Name + " is no longer there");
        try
        {
            KeyLauncher.TakeFocusRight();
            // /k: the window stays open, so the result can be read. /s with quotes around: the command stays exactly as typed.
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/s /k \"{key.Target}\"") { UseShellExecute = true, WorkingDirectory = folder });
            return (true, "");
        }
        catch (Exception ex)
        {
            WindowsIntegration.Log(ex, "Dev Pad command");
            return (false, key.Name + " couldn't be started");
        }
    }

    // ------------------------------------------------------------------ the PC itself

    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();

    public (bool Ok, string Message) DoAction(string id)
    {
        void Press(string keys) => _input.Do(new PhoneInput(InputKind.Key) { Keys = PhoneKeys.Parse(keys)! });
        void Shutdown(string how) { using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), how + " /t 5") { UseShellExecute = false, CreateNoWindow = true }); }
        try
        {
            switch (id)
            {
                case "lock": return (LockWorkStation(), "");
                case "screenoff": PostMessageW(GetShellWindow(), 0x112 /* system command */, new IntPtr(0xF170) /* monitor power */, new IntPtr(2)); return (true, "");
                case "sleep": _ = Task.Delay(500).ContinueWith(_ => System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false)); return (true, "Good night");
                case "restart": Shutdown("/r"); return (true, "Restarting in 5 seconds");
                case "shutdown": Shutdown("/s"); return (true, "Shutting down in 5 seconds");
                case "screenshot": Press("win+print"); return (true, "Saved in Pictures > Screenshots");
                case "desktop": Press("win+d"); return (true, "");
                case "windows": Press("win+tab"); return (true, "");
                case "taskmgr": Press("ctrl+shift+esc"); return (true, "");
                case "play" or "next" or "prev" or "mute" or "volup" or "voldown": Press(id); return (true, "");
                default: return (false, "This PC can't do that");
            }
        }
        catch (Exception ex)
        {
            WindowsIntegration.Log(ex, "PC action " + id);
            return (false, "It didn't work");
        }
    }
}
