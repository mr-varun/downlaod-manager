using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>"Organise files": pick a folder, see what goes where, then sort it into category folders (with undo).</summary>
internal sealed class OrganizeWindow : Window
{
    private readonly AppHost _host;
    private readonly TextBox _folder = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly StackPanel _preview = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _status = Ui.Hint("");
    private readonly Button _organize = Ui.DialogButton("Organise", primary: true);
    private readonly Button _undo = Ui.DialogButton("Undo last organise");
    private OrganizePlan? _plan;

    public OrganizeWindow(AppHost host)
    {
        _host = host;
        Ui.ApplyWindowDefaults(this);
        Title = "Organise files - " + AppInfo.Name;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(18, 12, 18, 16) };
        panel.Children.Add(Ui.Hint("Moves the files in a folder into Video, Documents, Compressed, Images, Programs, Music and Other " +
                                   "folders inside it. Sub-folders and unfinished downloads stay where they are. Nothing is overwritten."));
        panel.Children.Add(Ui.Label("Folder to organise"));
        var row = new DockPanel();
        var browse = new Button { Content = "Browse…", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_folder);
        panel.Children.Add(row);
        panel.Children.Add(_preview);
        panel.Children.Add(_status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var close = Ui.DialogButton("Close");
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        _undo.Click += (_, _) => Undo();
        _organize.Click += (_, _) => Organize();
        buttons.Children.Add(_undo);
        buttons.Children.Add(close);
        buttons.Children.Add(_organize);
        panel.Children.Add(buttons);
        Content = panel;

        _folder.Text = host.Settings.SaveFolder;
        _folder.TextChanged += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); UpdateUndo(); };
    }

    private void Browse()
    {
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "Choose the folder to organise",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_folder.Text) ? _folder.Text : _host.Settings.SaveFolder,
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK) _folder.Text = dlg.SelectedPath;
    }

    /// <summary>Shows how many files would go into each folder.</summary>
    private void Refresh()
    {
        _plan = null;
        _preview.Children.Clear();
        _status.Text = "";
        _organize.IsEnabled = false;
        var folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathRooted(folder) || !Directory.Exists(folder))
        {
            if (folder.Length > 0) _status.Text = "Choose a folder that exists.";
            return;
        }
        try
        {
            _plan = FileOrganizer.Plan(folder);
        }
        catch (Exception ex)
        {
            _status.Text = "Couldn't read the folder: " + ex.Message;
            return;
        }
        if (_plan.Moves.Count == 0)
        {
            _status.Text = "There are no loose files to organise in this folder." + SkippedText(_plan.Skipped.Count);
            return;
        }
        foreach (var (category, count, bytes) in _plan.Summary())
        {
            var line = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            var icon = new TextBlock { Text = Ui.CategoryGlyph(category), FontFamily = Ui.IconFont, Width = 26, Foreground = Ui.Accent, VerticalAlignment = VerticalAlignment.Center };
            var size = new TextBlock { Text = Format.Bytes(bytes), Foreground = Ui.Muted };
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(size, Dock.Right);
            line.Children.Add(icon);
            line.Children.Add(size);
            line.Children.Add(new TextBlock { Text = $"{category}: {count} file{(count == 1 ? "" : "s")}" });
            _preview.Children.Add(line);
        }
        _status.Text = $"{_plan.Moves.Count} files will be moved." + SkippedText(_plan.Skipped.Count);
        _organize.IsEnabled = true;
    }

    private static string SkippedText(int n) => n == 0 ? "" : $" {n} left alone (unfinished downloads, shortcuts, system files).";

    private void Organize()
    {
        if (_plan == null) return;
        var r = MessageBox.Show(this, $"Move {_plan.Moves.Count} files in\n{_plan.Folder}\ninto category folders?\n\nYou can undo this afterwards.",
            AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK) return;
        OrganizeResult result;
        try
        {
            result = FileOrganizer.Apply(_plan, WindowsIntegration.OrganizeUndoPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Organising stopped: " + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _host.Manager.FilesMoved(result.Moved);
        Refresh();
        _status.Text = Report($"Moved {result.Moved.Count} files.", result);
        UpdateUndo();
    }

    private void Undo()
    {
        var last = FileOrganizer.LastRun(WindowsIntegration.OrganizeUndoPath);
        if (last == null) return;
        var r = MessageBox.Show(this, $"Put the files organised on {last.Value.At:dd MMM yyyy HH:mm} back into\n{last.Value.Folder}?",
            AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK) return;
        try
        {
            var result = FileOrganizer.Undo(WindowsIntegration.OrganizeUndoPath);
            _host.Manager.FilesMoved(result.Moved);
            Refresh();
            _status.Text = Report($"Put {result.Moved.Count} files back.", result);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Undo stopped: " + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        UpdateUndo();
    }

    private static string Report(string done, OrganizeResult result)
    {
        if (result.Failed.Count == 0) return done;
        var sb = new StringBuilder(done).Append($" {result.Failed.Count} not moved: ");
        sb.Append(string.Join("; ", result.Failed.Take(5).Select(f => $"{f.File} ({f.Reason})")));
        if (result.Failed.Count > 5) sb.Append("; …");
        return sb.ToString();
    }

    private void UpdateUndo()
    {
        var last = FileOrganizer.LastRun(WindowsIntegration.OrganizeUndoPath);
        _undo.IsEnabled = last != null;
        _undo.ToolTip = last == null ? null : $"{last.Value.Folder}, {last.Value.At:dd MMM HH:mm}";
    }
}
