using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>"Add download" window: link, file name, folder, and the size/resume info from a quick check.</summary>
internal sealed class AddDownloadWindow : Window
{
    private readonly AppHost _host;
    private readonly TextBox _url = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBox _name = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBox _folder = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBlock _info = Ui.Hint("");
    private readonly TextBlock _target = Ui.Hint("");
    private readonly string? _referrer;
    private readonly string? _userAgent;
    private readonly IReadOnlyList<BrowserCookie>? _cookies;
    private readonly DispatcherTimer _probeDelay;
    private CancellationTokenSource? _probeCts;
    private bool _nameEdited;
    private bool _probed;
    private bool _settingName;
    private long _knownSize;
    private readonly bool _plainFile; // the browser handed over a real file, whatever its link looks like

    public AddDownloadWindow(AppHost host, string? url, string? fileName, string? referrer, string? userAgent, long knownSize,
        IReadOnlyList<BrowserCookie>? cookies = null)
    {
        _host = host;
        _cookies = cookies;
        _referrer = referrer;
        _userAgent = userAgent;
        _knownSize = knownSize;
        _plainFile = !string.IsNullOrWhiteSpace(fileName);
        Ui.ApplyWindowDefaults(this);
        Title = "Add download - " + AppInfo.Name;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = true;

        var panel = new StackPanel { Margin = new Thickness(18, 12, 18, 16) };
        panel.Children.Add(Ui.Label("Link", 0));
        panel.Children.Add(_url);
        panel.Children.Add(Ui.Label("Save as"));
        panel.Children.Add(_name);
        panel.Children.Add(_info);
        panel.Children.Add(Ui.Label("Save to"));
        var folderRow = new DockPanel();
        var browse = new Button { Content = "Browse…", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => BrowseFolder();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);
        panel.Children.Add(folderRow);
        panel.Children.Add(_target);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var later = Ui.DialogButton("Download later");
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        var start = Ui.DialogButton("Start download", primary: true);
        later.Click += (_, _) => Submit(startNow: false);
        start.Click += (_, _) => Submit(startNow: true);
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(later);
        buttons.Children.Add(cancel);
        buttons.Children.Add(start);
        panel.Children.Add(buttons);
        Content = panel;

        _folder.Text = host.Settings.SaveFolder;
        _url.Text = url ?? "";
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            SetName(FileNameHelper.Sanitize(fileName));
            _nameEdited = true; // the browser already knows the right name
        }
        else if (AppHost.IsHttpUrl(url))
        {
            SetName(FileNameHelper.Sanitize(FileNameHelper.FromUrl(new Uri(url!)) ?? "download"));
        }
        if (knownSize > 0) _info.Text = "Size: " + Format.Bytes(knownSize);

        _probeDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _probeDelay.Tick += (_, _) => { _probeDelay.Stop(); _ = ProbeAsync(); };
        _url.TextChanged += (_, _) => { _probed = false; _probeDelay.Stop(); _probeDelay.Start(); };
        _name.TextChanged += (_, _) => { if (!_settingName) _nameEdited = true; UpdateTarget(); };
        _folder.TextChanged += (_, _) => UpdateTarget();
        Loaded += (_, _) =>
        {
            UpdateTarget();
            if (AppHost.IsHttpUrl(_url.Text)) { _ = ProbeAsync(); start.Focus(); }
            else _url.Focus();
        };
        Closed += (_, _) => _probeCts?.Cancel();
    }

    private void SetName(string name)
    {
        _settingName = true;
        _name.Text = name;
        _settingName = false;
    }

    private void UpdateTarget()
    {
        var s = _host.Settings;
        bool customFolder = !string.Equals(_folder.Text.Trim().TrimEnd('\\'), s.SaveFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        var folder = _folder.Text.Trim();
        if (s.UseCategoryFolders && !customFolder && folder.Length > 0)
            folder = Path.Combine(folder, Categories.For(_name.Text));
        _target.Text = folder.Length > 0 ? "File goes to: " + Path.Combine(folder, _name.Text.Trim()) : "";
    }

    private async Task ProbeAsync()
    {
        _probeCts?.Cancel();
        var url = _url.Text.Trim();
        if (!AppHost.IsHttpUrl(url))
        {
            _info.Text = url.Length == 0 ? "" : "Enter an http or https link.";
            return;
        }
        if (!_plainFile && DownloadManager.KindFor(url) is { } kind)
        {
            // A stream or video page was typed or pasted: continue in the window with the quality list.
            _host.ShowVideoDialog(url, kind, null, _referrer, _userAgent, _cookies);
            Close();
            return;
        }
        var cts = _probeCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _info.Text = "Checking the link…";
        _info.Foreground = Ui.Muted;
        try
        {
            var r = await Task.Run(() => _host.Manager.Engine.ProbeAsync(url, _referrer, _userAgent, cts.Token, _cookies));
            if (cts.IsCancellationRequested) return;
            if (!_nameEdited) SetName(r.FileName);
            _probed = true;
            _knownSize = r.TotalSize;
            _info.Text = $"Size: {Format.Bytes(r.TotalSize)}  ·  " +
                         (r.SupportsRange ? $"Resume supported, downloads in up to {_host.Settings.ConnectionsPerDownload} parts"
                                          : "No resume support on this server, downloads as one stream");
            _info.Foreground = r.SupportsRange ? Ui.Success : Ui.Warning;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (ReferenceEquals(cts, _probeCts)) _info.Text = "";
        }
        catch (Exception ex)
        {
            _info.Text = "Couldn't check the link: " + DownloadEngine.ShortMessage(ex);
            _info.Foreground = Ui.Danger;
        }
    }

    private void BrowseFolder()
    {
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "Choose where to save this download",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_folder.Text) ? _folder.Text : _host.Settings.SaveFolder,
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK) _folder.Text = dlg.SelectedPath;
    }

    private void Submit(bool startNow)
    {
        var url = _url.Text.Trim();
        if (!AppHost.IsHttpUrl(url))
        {
            MessageBox.Show(this, "Please enter an http or https link.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            _url.Focus();
            return;
        }
        var folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathRooted(folder))
        {
            MessageBox.Show(this, "Please choose a full folder path to save to.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            _host.Manager.Add(url, new AddOptions
            {
                FileName = (_nameEdited || _probed) && !string.IsNullOrWhiteSpace(_name.Text) ? _name.Text.Trim() : null,
                Folder = folder,
                Referrer = _referrer,
                UserAgent = _userAgent,
                Cookies = _cookies,
                KnownSize = _knownSize,
                Kind = _plainFile ? MediaKinds.File : null,
                StartNow = startNow,
            });
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
