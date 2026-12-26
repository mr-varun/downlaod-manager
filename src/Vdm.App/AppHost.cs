using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>
/// Owns everything that lives for the whole app: the download manager, the tray icon, the pipe the
/// browser extension talks to, notifications and keep-awake.
/// </summary>
internal sealed class AppHost
{
    private readonly Application _app;
    private readonly CancellationTokenSource _ipcCts = new();
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _trayPause, _trayResume;
    private DownloadItem? _lastNotified;
    private bool _trayHintShown;
    private bool _exiting;

    public DownloadManager Manager { get; private set; } = null!;
    public AppSettings Settings { get; private set; } = null!;
    public MainWindow Window { get; private set; } = null!;
    public PhoneLink Link { get; private set; } = null!;
    public GKeys GKeys { get; private set; } = null!;
    public ProjectService Projects { get; } = new();
    public static AppHost Current { get; private set; } = null!;

    public AppHost(Application app)
    {
        _app = app;
        Current = this;
    }

    public void Start(bool background, string? url)
    {
        DownloadItem.NotifyContext = SynchronizationContext.Current ?? new DispatcherSynchronizationContext(_app.Dispatcher);
        _app.DispatcherUnhandledException += (_, e) =>
        {
            WindowsIntegration.Log(e.Exception, "UI");
            MessageBox.Show("Something went wrong: " + e.Exception.Message + "\n\nDetails were saved to " + WindowsIntegration.LogPath,
                AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) WindowsIntegration.Log(ex, "Fatal"); };
        TaskScheduler.UnobservedTaskException += (_, e) => { WindowsIntegration.Log(e.Exception, "Task"); e.SetObserved(); };

        Settings = AppSettings.Load(WindowsIntegration.SettingsPath);
        if (string.IsNullOrWhiteSpace(Settings.SaveFolder)) Settings.SaveFolder = WindowsIntegration.DownloadsFolder();
        Settings.Save(WindowsIntegration.SettingsPath);

        Manager = new DownloadManager(Settings, WindowsIntegration.StatePath);
        Manager.Engine.Sites.Tools = new MediaTools(Path.Combine(WindowsIntegration.DataDir, "tools"));
        Link = new PhoneLink { IsOn = id => Settings.IsToolOn(id) };
        Link.Downloads = Manager;
        GKeys = new GKeys(Link.Pad, Link.Runner);
        Link.Pad.Changed += () => _app.Dispatcher.BeginInvoke(() => GKeys.Update(Settings.IsToolOn(ToolCatalog.DevPad)));
        Window = new MainWindow(this);
        Manager.Load();
        Manager.DownloadCompleted += item => _app.Dispatcher.BeginInvoke(() => OnCompleted(item));
        Manager.DownloadFailed += item => _app.Dispatcher.BeginInvoke(() => OnFailed(item));
        Manager.Tick += speed => _app.Dispatcher.BeginInvoke(() => OnTick(speed));

        CreateTray();
        if (Manager.DamagedListBackup is { } damaged)
            _tray!.ShowBalloonTip(8000, "Download list was damaged", "Saathi started with an empty list. The old one was kept as " + Path.GetFileName(damaged) + " in " + WindowsIntegration.DataDir, Forms.ToolTipIcon.Warning);
        WindowsIntegration.RegisterBrowserHost(out _);
        try { WindowsIntegration.SetStartWithWindows(Settings.StartWithWindows); } catch (Exception ex) { WindowsIntegration.Log(ex, "Startup setting"); }

        _ = Task.Run(() => Ipc.ServeAsync(HandleRequestAsync, _ipcCts.Token));
        RunTools();

        if (!(background || Settings.StartMinimized)) ShowMainWindow();
        else Window.EnsureHandleForClipboard();

        if (url != null) ShowAddDialog(url, null, null, null);
    }

    // ------------------------------------------------------------------ windows

    public void ShowMainWindow()
    {
        if (!Window.IsVisible) Window.Show();
        if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
        Window.Activate();
        Window.Topmost = true;  // bring to front even when another app has focus
        Window.Topmost = false;
        Window.Focus();
    }

    public void ShowAddDialog(string? url, string? fileName, string? referrer, string? userAgent, long knownSize = -1,
        IReadOnlyList<BrowserCookie>? cookies = null)
    {
        // A stream or video page needs the quality list. With a file name the browser already knows it's a file.
        if (url != null && string.IsNullOrWhiteSpace(fileName) && DownloadManager.KindFor(url) is { } kind)
        {
            ShowVideoDialog(url, kind, null, referrer, userAgent, cookies);
            return;
        }
        ShowFront(new AddDownloadWindow(this, url, fileName, referrer, userAgent, knownSize, cookies));
    }

    public void ShowVideoDialog(string url, string kind, string? title, string? referrer, string? userAgent, IReadOnlyList<BrowserCookie>? cookies) =>
        ShowFront(new VideoWindow(this, url, kind, title, referrer, userAgent, cookies));

    private void ShowFront(Window dlg)
    {
        if (Window.IsVisible) dlg.Owner = Window;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.Show();
        dlg.Activate();
        dlg.Topmost = true;
        dlg.Topmost = false;
    }

    private Task? _toolsInstall;

    /// <summary>Gets the missing video tools and the newest yt-dlp. A second call joins the one that is running.</summary>
    public Task InstallVideoToolsAsync(IProgress<string> progress)
    {
        if (_toolsInstall is { IsCompleted: false })
        {
            progress.Report("The video tools are already being downloaded…");
            return _toolsInstall;
        }
        return _toolsInstall = Task.Run(async () =>
        {
            using var http = DownloadEngine.CreateHttpClient();
            await Manager.Engine.Sites.Tools.InstallAsync(http, progress, updateYtDlp: true, _ipcCts.Token);
        });
    }

    public void ShowOrganizer()
    {
        var dlg = new OrganizeWindow(this) { Owner = Window.IsVisible ? Window : null };
        if (dlg.Owner == null) dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
    }

    public void ShowSettings()
    {
        var dlg = new SettingsWindow(this) { Owner = Window.IsVisible ? Window : null };
        if (dlg.Owner == null) dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
    }

    public void ApplySettings(AppSettings s)
    {
        s.Normalize();
        Settings = s;
        s.Save(WindowsIntegration.SettingsPath);
        Manager.UpdateSettings(s);
        RunTools();
        try { WindowsIntegration.SetStartWithWindows(s.StartWithWindows); }
        catch (Exception ex) { MessageBox.Show("Couldn't change the start with Windows setting: " + ex.Message, AppInfo.Name); }
    }

    /// <summary>Starts and stops what the tools need, following the settings.</summary>
    private void RunTools()
    {
        if (Settings.IsToolOn(ToolCatalog.DevPad) || Settings.IsToolOn(ToolCatalog.MouseKeyboard)) Link.Start();
        else Link.Stop();
        Link.ToolsChanged();
        GKeys.Update(Settings.IsToolOn(ToolCatalog.DevPad));
        if (!Settings.IsToolOn(ToolCatalog.Projects)) Projects.Stop();
    }

    public void SetTool(string id, bool on)
    {
        Settings.EnabledTools.Remove(id);
        if (on) Settings.EnabledTools.Add(id);
        Settings.Save(WindowsIntegration.SettingsPath);
        RunTools();
    }

    /// <summary>Called when the main window is closed with the X button.</summary>
    public bool ShouldHideInsteadOfClose()
    {
        if (_exiting || !Settings.CloseToTray) return false;
        if (!_trayHintShown && _tray != null)
        {
            _trayHintShown = true;
            _tray.ShowBalloonTip(3000, AppInfo.Name, "Saathi keeps running in the tray. Right-click the icon to exit.", Forms.ToolTipIcon.Info);
        }
        return true;
    }

    public bool IsExiting => _exiting;

    /// <summary>Asks before exiting while downloads run. Returns true when it's fine to exit.</summary>
    public bool ConfirmExit()
    {
        if (Manager.RunningCount == 0) return true;
        var r = MessageBox.Show("Downloads are still running. They'll pause now and can resume next time.\n\nExit Saathi?",
            AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
        return r == MessageBoxResult.Yes;
    }

    /// <summary>Exit from the tray menu.</summary>
    public void Exit()
    {
        if (_exiting || !ConfirmExit()) return;
        _exiting = true;
        Window.Close();
        ShutdownOnce();
    }

    /// <summary>The main window closed for real (not hidden to the tray).</summary>
    public void OnMainWindowClosed()
    {
        _exiting = true;
        ShutdownOnce();
    }

    private bool _shutdownStarted;

    private void ShutdownOnce()
    {
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        _app.Shutdown();
    }

    public void Shutdown()
    {
        _ipcCts.Cancel();
        Projects.Stop();
        WindowsIntegration.KeepAwake(false);
        try { GKeys?.Dispose(); Link?.Dispose(); } catch (Exception ex) { WindowsIntegration.Log(ex, "Shutdown"); }
        try { Manager.Dispose(); } catch (Exception ex) { WindowsIntegration.Log(ex, "Shutdown"); }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
    }

    // ------------------------------------------------------------------ tray

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Saathi", null, (_, _) => ShowMainWindow());
        menu.Items.Add("Add download…", null, (_, _) => ShowAddDialog(ClipboardUrl(), null, null, null));
        menu.Items.Add(new Forms.ToolStripSeparator());
        _trayPause = new Forms.ToolStripMenuItem("Pause all", null, (_, _) => Manager.PauseAll());
        _trayResume = new Forms.ToolStripMenuItem("Resume all", null, (_, _) => Manager.ResumeAll());
        menu.Items.Add(_trayPause);
        menu.Items.Add(_trayResume);
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Exit());

        _tray = new Forms.NotifyIcon
        {
            Icon = Ui.TrayIcon(),
            Text = AppInfo.Name,
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowMainWindow();
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowMainWindow(); };
        _tray.BalloonTipClicked += (_, _) =>
        {
            var item = _lastNotified;
            if (item?.FilePath != null) WindowsIntegration.ShowInFolder(item.FilePath, item.TargetFolder);
            else ShowMainWindow();
        };
    }

    private void OnTick(double totalSpeed)
    {
        int running = Manager.RunningCount;
        if (_tray != null)
        {
            var text = running > 0 ? $"{AppInfo.Name}: {running} downloading, {Format.Speed(totalSpeed)}" : AppInfo.Name;
            _tray.Text = text.Length > 63 ? text[..63] : text;
        }
        WindowsIntegration.KeepAwake(Settings.PreventSleepWhileDownloading && Manager.AnyActive);
        Window.OnTick(totalSpeed);
    }

    private void OnCompleted(DownloadItem item)
    {
        if (!Settings.NotifyOnComplete || _tray == null) return;
        _lastNotified = item;
        _tray.ShowBalloonTip(5000, "Download complete", item.FileName + "\nClick to show it in its folder.", Forms.ToolTipIcon.Info);
    }

    private void OnFailed(DownloadItem item)
    {
        if (_tray == null) return;
        _lastNotified = item;
        _tray.ShowBalloonTip(5000, "Download failed", $"{item.FileName}\n{item.Error}", Forms.ToolTipIcon.Warning);
    }

    // ------------------------------------------------------------------ browser + command line requests

    private async Task<IpcResponse> HandleRequestAsync(IpcRequest req)
    {
        var ok = new IpcResponse { Ok = true, CaptureExtensions = Settings.CaptureExtensions.ToList(), CatchLargerThanMB = Settings.CatchAllLargerThanMB };
        switch (req.Action?.ToLowerInvariant())
        {
            case "ping":
                return ok;
            case "show":
                await _app.Dispatcher.InvokeAsync(ShowMainWindow);
                return ok;
            case "add":
                if (string.IsNullOrWhiteSpace(req.Url) || !IsHttpUrl(req.Url))
                    return new IpcResponse { Ok = false, Error = "Only http and https links can be downloaded." };
                if (req.Media is MediaKinds.Hls or MediaKinds.Site)
                {
                    await _app.Dispatcher.InvokeAsync(() => ShowVideoDialog(req.Url, req.Media, req.Title, req.Referrer, req.UserAgent, req.Cookies));
                    return ok;
                }
                if (req.Source == "browser")
                {
                    // The browser only cancels its own download once VDM says yes, so check first that
                    // VDM can actually get this file without the browser's sign-in cookies.
                    var problem = await CheckReachableAsync(req);
                    if (problem != null) return new IpcResponse { Ok = false, Error = problem };
                }
                await _app.Dispatcher.InvokeAsync(() => AddFromBrowser(req));
                return ok;
            case "addmany":
                var urls = (req.Urls ?? new()).Where(IsHttpUrl).Distinct().ToList();
                if (urls.Count == 0) return new IpcResponse { Ok = false, Error = "No downloadable links." };
                await _app.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var u in urls) Manager.Add(u, new AddOptions { Referrer = req.Referrer, UserAgent = req.UserAgent, Cookies = req.Cookies });
                    _tray?.ShowBalloonTip(3000, AppInfo.Name, $"Added {urls.Count} downloads.", Forms.ToolTipIcon.Info);
                });
                return ok;
            default:
                return new IpcResponse { Ok = false, Error = "Unknown request" };
        }
    }

    private async Task<string?> CheckReachableAsync(IpcRequest req)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            var probe = await Manager.Engine.ProbeAsync(req.Url!, req.Referrer, req.UserAgent, cts.Token, req.Cookies);
            bool wantsHtml = (req.FileName ?? "").EndsWith(".htm", StringComparison.OrdinalIgnoreCase) ||
                             (req.FileName ?? "").EndsWith(".html", StringComparison.OrdinalIgnoreCase);
            if (!wantsHtml && probe.ContentType != null && probe.ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                return "This site sent Saathi a web page instead of the file (it probably needs your browser sign-in)";
            return null;
        }
        catch (FatalDownloadException ex)
        {
            return ex.Message + (req.Cookies is { Count: > 0 } ? " for Saathi, even with your browser sign-in" : " for Saathi (the site probably needs your browser sign-in)");
        }
        catch (Exception)
        {
            return null; // network hiccup: VDM retries by itself, so take the download
        }
    }

    private void AddFromBrowser(IpcRequest req)
    {
        var name = string.IsNullOrWhiteSpace(req.FileName) ? null : Path.GetFileName(req.FileName.Replace('\\', '/').Split('/').Last());
        bool isVideo = name == null && DownloadManager.KindFor(req.Url!) != null;
        if (Settings.ShowAddDialogForBrowser || isVideo)
        {
            ShowAddDialog(req.Url, name, req.Referrer, req.UserAgent, req.FileSize ?? -1, req.Cookies);
        }
        else
        {
            var item = Manager.Add(req.Url!, new AddOptions { FileName = name, Referrer = req.Referrer, UserAgent = req.UserAgent, KnownSize = req.FileSize ?? -1, Cookies = req.Cookies, Kind = MediaKinds.File });
            _tray?.ShowBalloonTip(3000, "Download started", item.FileName, Forms.ToolTipIcon.Info);
        }
    }

    // ------------------------------------------------------------------ clipboard

    private string? _lastClipboardUrl;

    /// <summary>Remembers text VDM itself put on the clipboard so it doesn't offer to download it.</summary>
    public void IgnoreClipboardText(string text) => _lastClipboardUrl = text.Trim();

    /// <summary>Called by the main window when the clipboard changes.</summary>
    public void OnClipboardChanged()
    {
        if (!Settings.MonitorClipboard) return;
        var url = ClipboardUrl();
        if (url == null || url == _lastClipboardUrl) return;
        _lastClipboardUrl = url;
        if (!FileNameHelper.MatchesExtensionList(url, Settings.CaptureExtensions)) return;
        if (Manager.Items.Any(i => i.Url == url && i.Status != DownloadStatus.Completed)) return;
        ShowAddDialog(url, null, null, null);
    }

    public static string? ClipboardUrl()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!Clipboard.ContainsText()) return null;
                var text = Clipboard.GetText().Trim();
                if (text.Length > 2048 || text.Contains('\n') || text.Contains(' ')) return null;
                return IsHttpUrl(text) ? text : null;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(50); // clipboard busy in another app
            }
        }
        return null;
    }

    public static bool IsHttpUrl(string? s) =>
        Uri.TryCreate(s?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}
