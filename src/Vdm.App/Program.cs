using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Vdm.Core;

namespace Vdm.App;

internal static class Program
{
    /// <summary>
    /// VDM.exe [--background] [--add] [url]
    /// Only one copy runs; a second launch passes its link (or "show") to the running copy and exits.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        bool background = args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
        string? url = args.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                               a.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, @"Local\VDM-Varun-Download-Manager" + AppInfo.InstanceSuffix, out bool firstInstance);
        if (!firstInstance)
        {
            var request = url != null
                ? new IpcRequest { Action = "add", Url = url, Source = "command-line" }
                : new IpcRequest { Action = background ? "ping" : "show" };
            try { Task.Run(() => Ipc.SendAsync(request, TimeSpan.FromSeconds(3))).Wait(TimeSpan.FromSeconds(5)); }
            catch (Exception) { }
            return 0;
        }

        System.Windows.Forms.Application.EnableVisualStyles();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var host = new AppHost(app);
        app.Startup += (_, _) => host.Start(background, url);
        app.Exit += (_, _) => host.Shutdown();
        return app.Run();
    }
}
