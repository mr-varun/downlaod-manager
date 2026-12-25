using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

internal sealed class SettingsWindow : Window
{
    private readonly AppHost _host;
    private readonly TextBox _folder = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly CheckBox _categories = Check("Sort files into category folders (Video, Music, Programs…)");
    private readonly CheckBox _startWithWindows = Check("Start Saathi when Windows starts");
    private readonly CheckBox _startMinimized = Check("Start hidden in the tray");
    private readonly CheckBox _closeToTray = Check("Keep running in the tray when the window is closed");
    private readonly CheckBox _keepAwake = Check("Stop the PC from sleeping while downloading");
    private readonly CheckBox _notify = Check("Show a notification when a download finishes");
    private readonly ComboBox _parts = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _concurrent = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _retries = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBox _limit = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 3, 4, 3) };
    private readonly CheckBox _browserDialog = Check("Show the add window for downloads caught from the browser");
    private readonly CheckBox _clipboard = Check("Offer to download links I copy (only the file types below)");
    private readonly TextBox _types = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, Height = 64, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBox _catchAll = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBlock _integration = Ui.Hint("");
    private readonly Dictionary<string, CheckBox> _tools = new();

    private static CheckBox Check(string text) => new() { Content = text, Margin = new Thickness(0, 6, 0, 0) };

    public SettingsWindow(AppHost host)
    {
        _host = host;
        Ui.ApplyWindowDefaults(this);
        Title = "Settings - " + AppInfo.Name;
        Width = 620;
        Height = 700;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var s = host.Settings;
        for (int i = 1; i <= 32; i++) _parts.Items.Add(i);
        for (int i = 1; i <= 10; i++) _concurrent.Items.Add(i);

        var panel = new StackPanel { Margin = new Thickness(20, 4, 20, 12) };
        panel.Children.Add(Ui.SectionTitle("Saving"));
        panel.Children.Add(Ui.Label("Default folder", 6));
        var folderRow = new DockPanel();
        var browse = new Button { Content = "Browse…", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);
        panel.Children.Add(folderRow);
        panel.Children.Add(_categories);

        panel.Children.Add(Ui.SectionTitle("Speed"));
        panel.Children.Add(Ui.Label("Parts per download", 6));
        panel.Children.Add(_parts);
        panel.Children.Add(Ui.Hint("Each file is split into this many parts that download at the same time. 16 is a good choice; some servers limit connections."));
        panel.Children.Add(Ui.Label("Downloads at the same time"));
        panel.Children.Add(_concurrent);
        panel.Children.Add(Ui.Hint("Others wait in the queue and start when one finishes."));
        panel.Children.Add(Ui.Label("Speed limit (KB/s)"));
        panel.Children.Add(_limit);
        panel.Children.Add(Ui.Hint("0 means no limit."));
        panel.Children.Add(Ui.Label("Retries on network errors"));
        panel.Children.Add(_retries);

        panel.Children.Add(Ui.SectionTitle("Windows"));
        panel.Children.Add(_startWithWindows);
        panel.Children.Add(_startMinimized);
        panel.Children.Add(_closeToTray);
        panel.Children.Add(_keepAwake);
        panel.Children.Add(_notify);

        panel.Children.Add(Ui.SectionTitle("Browser and clipboard"));
        panel.Children.Add(_browserDialog);
        panel.Children.Add(_clipboard);
        panel.Children.Add(Ui.Label("File types to catch"));
        panel.Children.Add(_types);
        panel.Children.Add(Ui.Hint("Separate with spaces or commas. The browser extension picks up this list automatically."));
        panel.Children.Add(Ui.Label("Also catch any other file bigger than (MB)"));
        panel.Children.Add(_catchAll);
        panel.Children.Add(Ui.Hint("So no big download is missed, even with a file type that isn't in the list. 0 turns this off."));
        var integrationRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var repair = new Button { Content = "Set up browser integration again", Padding = new Thickness(12, 4, 12, 4) };
        repair.Click += (_, _) =>
        {
            WindowsIntegration.RegisterBrowserHost(out var msg);
            _integration.Text = msg;
        };
        var openExt = new Button { Content = "Open extension folder", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        openExt.Click += (_, _) => OpenExtensionFolder();
        integrationRow.Children.Add(repair);
        integrationRow.Children.Add(openExt);
        panel.Children.Add(integrationRow);
        panel.Children.Add(_integration);
        panel.Children.Add(Ui.Hint($"Extension ID: {ExtensionInfo.Id}"));

        panel.Children.Add(Ui.SectionTitle("Videos"));
        var tools = Ui.Hint(host.Manager.Engine.Sites.Tools.StatusText);
        var getTools = new Button { Content = "Get or update the video tools", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        getTools.Click += async (_, _) =>
        {
            getTools.IsEnabled = false;
            try { await host.InstallVideoToolsAsync(new Progress<string>(t => tools.Text = t)); }
            catch (Exception ex) { tools.Text = "Couldn't get the video tools: " + ex.Message; }
            getTools.IsEnabled = true;
        };
        panel.Children.Add(getTools);
        panel.Children.Add(tools);
        panel.Children.Add(Ui.Hint("yt-dlp, ffmpeg and Deno, for YouTube and other video sites. If a site stops working, update them here."));

        panel.Children.Add(Ui.SectionTitle("Tools"));
        foreach (var t in ToolCatalog.All)
        {
            var c = _tools[t.Id] = Check(t.Ready ? t.Name : t.Name + " (coming soon)");
            c.IsEnabled = t.Ready;
            c.IsChecked = s.IsToolOn(t.Id);
            panel.Children.Add(c);
        }
        panel.Children.Add(Ui.Hint("Every tool is off until you turn it on here."));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 10, 20, 14) };
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        var save = Ui.DialogButton("Save", primary: true);
        save.Click += (_, _) => Save();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);

        var root = new DockPanel();
        var footer = new Border { BorderBrush = Ui.Border, BorderThickness = new Thickness(0, 1, 0, 0), Background = Ui.ToolbarBg, Child = buttons };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        _folder.Text = s.SaveFolder;
        _categories.IsChecked = s.UseCategoryFolders;
        _parts.SelectedItem = s.ConnectionsPerDownload;
        _concurrent.SelectedItem = Math.Min(10, s.MaxConcurrentDownloads);
        _limit.Text = s.SpeedLimitKBps.ToString();
        _retries.Text = s.MaxRetries.ToString();
        _startWithWindows.IsChecked = s.StartWithWindows;
        _startMinimized.IsChecked = s.StartMinimized;
        _closeToTray.IsChecked = s.CloseToTray;
        _keepAwake.IsChecked = s.PreventSleepWhileDownloading;
        _notify.IsChecked = s.NotifyOnComplete;
        _browserDialog.IsChecked = s.ShowAddDialogForBrowser;
        _clipboard.IsChecked = s.MonitorClipboard;
        _types.Text = string.Join(" ", s.CaptureExtensions);
        _catchAll.Text = s.CatchAllLargerThanMB.ToString();
        _integration.Text = File.Exists(WindowsIntegration.NativeHostManifestPath)
            ? "Browser integration is set up."
            : "Browser integration isn't set up yet.";
    }

    private void Browse()
    {
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "Default folder for downloads",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_folder.Text) ? _folder.Text : WindowsIntegration.DownloadsFolder(),
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK) _folder.Text = dlg.SelectedPath;
    }

    private static void OpenExtensionFolder()
    {
        var dir = Path.Combine(WindowsIntegration.AppDir, "extension");
        if (!Directory.Exists(dir))
        {
            MessageBox.Show("The extension folder wasn't found next to VDM.exe.", AppInfo.Name);
            return;
        }
        WindowsIntegration.ShowInFolder(null, dir);
    }

    private void Save()
    {
        var folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathRooted(folder))
        {
            MessageBox.Show(this, "Please choose a full folder path.", AppInfo.Name);
            return;
        }
        if (!int.TryParse(_limit.Text.Trim(), out var limit) || limit < 0)
        {
            MessageBox.Show(this, "The speed limit must be a whole number (0 for no limit).", AppInfo.Name);
            return;
        }
        if (!int.TryParse(_retries.Text.Trim(), out var retries) || retries < 0)
        {
            MessageBox.Show(this, "Retries must be a whole number.", AppInfo.Name);
            return;
        }
        if (!int.TryParse(_catchAll.Text.Trim(), out var catchAll) || catchAll < 0)
        {
            MessageBox.Show(this, "The size for catching other files must be a whole number of MB (0 to turn it off).", AppInfo.Name);
            return;
        }
        var old = _host.Settings;
        var s = new AppSettings
        {
            SaveFolder = folder,
            UseCategoryFolders = _categories.IsChecked == true,
            ConnectionsPerDownload = _parts.SelectedItem is int p ? p : old.ConnectionsPerDownload,
            MaxConcurrentDownloads = _concurrent.SelectedItem is int c ? c : old.MaxConcurrentDownloads,
            SpeedLimitKBps = limit,
            MaxRetries = retries,
            MinSegmentKB = old.MinSegmentKB,
            StartWithWindows = _startWithWindows.IsChecked == true,
            StartMinimized = _startMinimized.IsChecked == true,
            CloseToTray = _closeToTray.IsChecked == true,
            PreventSleepWhileDownloading = _keepAwake.IsChecked == true,
            NotifyOnComplete = _notify.IsChecked == true,
            ShowAddDialogForBrowser = _browserDialog.IsChecked == true,
            MonitorClipboard = _clipboard.IsChecked == true,
            CatchAllLargerThanMB = catchAll,
            EnabledTools = _tools.Where(t => t.Value.IsChecked == true).Select(t => t.Key).ToList(),
            CaptureExtensions = _types.Text.Split(new[] { ' ', ',', ';', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList(),
        };
        _host.ApplySettings(s);
        Close();
    }
}
