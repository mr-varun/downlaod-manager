using System.Diagnostics;
using System.Text.Json;
using Vdm.Core;

namespace Vdm.NativeHost;

/// <summary>
/// Chrome/Edge start this small program when the VDM extension wants to talk to the app. It reads
/// native messages on stdin, passes each one to the running VDM app over a named pipe (starting the app
/// if needed), and writes the app's answer back on stdout.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var stdin = Console.OpenStandardInput();
        var stdout = Console.OpenStandardOutput();
        while (true)
        {
            string? message;
            try { message = await NativeMessaging.ReadAsync(stdin); }
            catch (Exception) { return 1; }
            if (message == null) return 0; // browser closed the port

            IpcResponse response;
            try
            {
                var request = JsonSerializer.Deserialize(message, IpcJsonContext.Default.IpcRequest) ?? new IpcRequest { Action = "ping" };
                response = await ForwardAsync(request);
            }
            catch (Exception ex)
            {
                response = new IpcResponse { Ok = false, Error = ex.Message };
            }
            await NativeMessaging.WriteAsync(stdout, JsonSerializer.Serialize(response, IpcJsonContext.Default.IpcResponse));
        }
    }

    private static async Task<IpcResponse> ForwardAsync(IpcRequest request)
    {
        var resp = await Ipc.SendAsync(request, TimeSpan.FromMilliseconds(800));
        if (resp != null) return resp;

        if (request.Action == "ping")
            return new IpcResponse { Ok = false, Error = "Saathi is not running" };

        // App isn't running: start it, then retry for a few seconds while it opens.
        if (!StartApp(out var error)) return new IpcResponse { Ok = false, Error = error };
        for (int i = 0; i < 20; i++)
        {
            resp = await Ipc.SendAsync(request, TimeSpan.FromMilliseconds(500));
            if (resp != null) return resp;
            await Task.Delay(250);
        }
        return new IpcResponse { Ok = false, Error = "Saathi did not start in time" };
    }

    private static bool StartApp(out string? error)
    {
        error = null;
        var dir = AppContext.BaseDirectory;
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "VDM.exe" : "VDM");
        if (!File.Exists(exe))
        {
            error = "VDM.exe was not found next to the native host";
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--background") { UseShellExecute = false, WorkingDirectory = dir });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
