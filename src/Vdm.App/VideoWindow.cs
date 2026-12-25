using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>"Download video" window: reads a stream or a video page, lets the user pick the quality, and adds it.</summary>
internal sealed class VideoWindow : Window
{
    /// <summary>One line of the quality list and what it means for the download.</summary>
    private sealed record Quality(string Label, long Size, string Extension, string? PlaylistUrl, int Height, string? Choice)
    {
        public override string ToString() => Label + (Size > 0 ? "   about " + Format.Bytes(Size) : "");
    }

    private readonly AppHost _host;
    private readonly string _url;
    private readonly string? _referrer;
    private readonly string? _userAgent;
    private readonly IReadOnlyList<BrowserCookie>? _cookies;
    private string _kind;
    private bool _useCookies = true;
    private bool _nameEdited;
    private bool _settingName;
    private CancellationTokenSource? _cts;

    private readonly TextBox _name = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly ComboBox _quality = new() { Padding = new Thickness(6, 4, 6, 4), IsEnabled = false };
    private readonly TextBox _folder = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBlock _info = Ui.Hint("");
    private readonly TextBlock _target = Ui.Hint("");
    private readonly Button _tools = Ui.DialogButton("Get the video tools", primary: true);
    private readonly Button _start = Ui.DialogButton("Start download", primary: true);
    private readonly Button _later = Ui.DialogButton("Download later");

    public VideoWindow(AppHost host, string url, string kind, string? title, string? referrer, string? userAgent,
        IReadOnlyList<BrowserCookie>? cookies)
    {
        _host = host;
        _url = url;
        _kind = kind;
        _referrer = referrer;
        _userAgent = userAgent;
        _cookies = cookies;
        Ui.ApplyWindowDefaults(this);
        Title = "Download video - " + AppInfo.Name;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = true;
        System.Windows.Automation.AutomationProperties.SetName(_name, "Save as");
        System.Windows.Automation.AutomationProperties.SetName(_quality, "Quality");
        System.Windows.Automation.AutomationProperties.SetName(_folder, "Save to");

        var panel = new StackPanel { Margin = new Thickness(18, 12, 18, 16) };
        panel.Children.Add(Ui.Label("Video from", 0));
        panel.Children.Add(new TextBlock { Text = url, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = url, Foreground = Ui.Muted });
        panel.Children.Add(Ui.Label("Quality"));
        panel.Children.Add(_quality);
        _info.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(_info);
        _tools.HorizontalAlignment = HorizontalAlignment.Left;
        _tools.Margin = new Thickness(0, 8, 0, 0);
        _tools.Visibility = Visibility.Collapsed;
        _tools.Click += (_, _) => _ = InstallToolsAsync();
        panel.Children.Add(_tools);
        panel.Children.Add(Ui.Label("Save as"));
        panel.Children.Add(_name);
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
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close();
        _later.Click += (_, _) => Submit(startNow: false);
        _start.Click += (_, _) => Submit(startNow: true);
        buttons.Children.Add(_later);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_start);
        panel.Children.Add(buttons);
        Content = panel;

        _folder.Text = host.Settings.SaveFolder;
        if (!string.IsNullOrWhiteSpace(title)) SetName(CleanTitle(title!));
        _name.TextChanged += (_, _) => { if (!_settingName) _nameEdited = true; UpdateTarget(); };
        _folder.TextChanged += (_, _) => UpdateTarget();
        _quality.SelectionChanged += (_, _) => UpdateTarget();
        Loaded += (_, _) => { UpdateTarget(); _ = InspectAsync(); };
        Closed += (_, _) => _cts?.Cancel();
        SetReady(false);
    }

    /// <summary>"(3) My clip - YouTube" becomes "My clip", in a form that works as a file name.</summary>
    internal static string CleanTitle(string title)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(title.Trim(), @"^\(\d+\+?\)\s*", "");
        if (t.EndsWith(" - YouTube", StringComparison.Ordinal)) t = t[..^10];
        return FileNameHelper.Sanitize(t.Trim().Length == 0 ? "video" : t.Trim());
    }

    private void SetName(string name)
    {
        _settingName = true;
        _name.Text = name;
        _settingName = false;
        UpdateTarget();
    }

    private void SetReady(bool ready)
    {
        _start.IsEnabled = _later.IsEnabled = ready;
        _quality.IsEnabled = ready;
    }

    private void Say(string text, System.Windows.Media.Brush? colour = null)
    {
        _info.Text = text;
        _info.Foreground = colour ?? Ui.Muted;
    }

    private string FileNameFor(Quality? q) => FileNameHelper.WithExtension(FileNameHelper.Sanitize(_name.Text.Trim().Length == 0 ? "video" : _name.Text.Trim()), q?.Extension ?? ".mp4");

    private void UpdateTarget()
    {
        var folder = _folder.Text.Trim();
        var file = FileNameFor(_quality.SelectedItem as Quality);
        var s = _host.Settings;
        bool custom = !string.Equals(folder.TrimEnd('\\'), s.SaveFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (s.UseCategoryFolders && !custom && folder.Length > 0) folder = Path.Combine(folder, Categories.For(file));
        _target.Text = folder.Length > 0 ? "File goes to: " + Path.Combine(folder, file) : "";
    }

    // ------------------------------------------------------------------ reading the video

    private async Task InspectAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        SetReady(false);
        _quality.Items.Clear();
        _tools.Visibility = Visibility.Collapsed;
        try
        {
            List<Quality> list;
            double duration;
            if (_kind == MediaKinds.Hls)
            {
                Say("Reading the stream…");
                var hls = await Task.Run(() => _host.Manager.Engine.InspectHlsAsync(_url, _referrer, _userAgent, _cookies, cts.Token));
                if (cts.IsCancellationRequested) return;
                if (hls.IsProtected) { Say("This video is copy-protected (DRM), so it can't be downloaded.", Ui.Danger); return; }
                if (hls.IsLive) { Say("This is a live stream. Saathi downloads only videos that have an end.", Ui.Danger); return; }
                if (hls.NeedsJoiner)
                {
                    _kind = MediaKinds.Site; // picture and sound are separate: yt-dlp and ffmpeg join them
                    await InspectAsync();
                    return;
                }
                duration = hls.Media.Duration;
                var ext = hls.Media.FileExtension;
                list = hls.Top.IsMaster
                    ? hls.Top.Variants.OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth)
                        .Select(v => new Quality(v.Label, (long)(v.Bandwidth / 8.0 * duration), ext, v.Url.AbsoluteUri, v.Height, null)).ToList()
                    : new List<Quality> { new("As sent by the site", -1, ext, null, 0, null) };
            }
            else
            {
                var tools = _host.Manager.Engine.Sites.Tools;
                if (!tools.Ready)
                {
                    Say(tools.StatusText + ". This video needs them: yt-dlp reads the page, ffmpeg joins picture and sound, and Deno is needed for YouTube. " +
                        "Saathi gets them from their official GitHub pages (about 155 MB, once).");
                    ShowToolsButton("Get the video tools");
                    return;
                }
                Say("Reading the video page… this can take some seconds.");
                var page = await Task.Run(() => _host.Manager.Engine.Sites.InspectAsync(_url, _referrer, _userAgent, _cookies, cts.Token));
                if (cts.IsCancellationRequested) return;
                if (page.IsProtected) { Say("This video is copy-protected (DRM), so it can't be downloaded.", Ui.Danger); return; }
                if (page.IsLive) { Say("This is a live video. Try again when it has ended.", Ui.Danger); return; }
                _useCookies = page.UsedCookies;
                if (!_nameEdited) SetName(CleanTitle(page.Title));
                duration = page.Duration;
                list = page.Choices.Select(c => new Quality(c.Label, c.SizeEstimate, c.Extension, null, c.Height, c.Choice)).ToList();
            }
            foreach (var q in list) _quality.Items.Add(q);
            _quality.SelectedIndex = 0;
            Say(duration > 0 ? "Length: " + Format.Duration(TimeSpan.FromSeconds(Math.Round(duration))) : "Ready to download.", Ui.Success);
            SetReady(true);
            _start.Focus();
        }
        catch (Exception) when (cts.IsCancellationRequested && !ReferenceEquals(cts, _cts)) { }
        catch (OperationCanceledException) { if (IsVisible) Say("The site took too long to answer. Close this window and try again.", Ui.Danger); }
        catch (Exception ex)
        {
            Say(ex is FatalDownloadException ? ex.Message : DownloadEngine.ShortMessage(ex), Ui.Danger);
            // Video sites change often; a newer yt-dlp is the usual cure.
            if (_kind == MediaKinds.Site && _host.Manager.Engine.Sites.Tools.HasYtDlp) ShowToolsButton("Update yt-dlp and try again");
        }
    }

    private void ShowToolsButton(string text)
    {
        _tools.Content = text;
        _tools.IsEnabled = true;
        _tools.Visibility = Visibility.Visible;
    }

    private async Task InstallToolsAsync()
    {
        _tools.IsEnabled = false;
        try
        {
            await _host.InstallVideoToolsAsync(new Progress<string>(t => Say(t)));
            if (IsVisible) await InspectAsync();
        }
        catch (Exception ex)
        {
            Say("Couldn't get the video tools: " + ex.Message, Ui.Danger);
            _tools.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------ adding

    private void BrowseFolder()
    {
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "Choose where to save this video",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_folder.Text) ? _folder.Text : _host.Settings.SaveFolder,
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK) _folder.Text = dlg.SelectedPath;
    }

    private void Submit(bool startNow)
    {
        if (_quality.SelectedItem is not Quality q) return;
        var folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathRooted(folder))
        {
            MessageBox.Show(this, "Please choose a full folder path to save to.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            _host.Manager.Add(_url, new AddOptions
            {
                FileName = FileNameFor(q),
                Folder = folder,
                Referrer = _referrer,
                UserAgent = _userAgent,
                Cookies = _kind == MediaKinds.Hls || _useCookies ? _cookies : null,
                KnownSize = q.Size,
                Kind = _kind,
                MediaPlaylistUrl = q.PlaylistUrl,
                MediaHeight = q.Height,
                MediaChoice = q.Choice,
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
