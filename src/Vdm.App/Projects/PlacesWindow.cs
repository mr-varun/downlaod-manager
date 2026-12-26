using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>Chooses the drives and folders where projects are looked for.</summary>
internal sealed class PlacesWindow : Window
{
    private readonly StackPanel _list = new();
    private readonly TextBlock _hint = Ui.Hint("Also finds projects in folders inside these.");

    public List<string> Places => _list.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();

    public PlacesWindow(IReadOnlyList<string> now)
    {
        Ui.ApplyWindowDefaults(this);
        Title = "Where to look - " + AppInfo.Name;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var windows = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
                bool on = now.Count > 0 ? now.Contains(d.Name, StringComparer.OrdinalIgnoreCase)
                    : d.DriveType == DriveType.Fixed && !d.Name.Equals(windows, StringComparison.OrdinalIgnoreCase);
                Add(d.Name, $"{d.Name}   {d.VolumeLabel}, {Format.Bytes(d.TotalSize)}", on);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var p in now.Where(p => !_list.Children.OfType<CheckBox>().Any(c => p.Equals((string)c.Tag, StringComparison.OrdinalIgnoreCase)))) Add(p, p, true);

        var add = Ui.FlatButton("Add a folder…", Ui.HoverSoft, Ui.Border, Ui.Text, 8, new Thickness(12, 6, 12, 6));
        AutomationProperties.SetName(add, "Add a folder…");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 12, 0, 6);
        add.Click += (_, _) =>
        {
            using var dlg = new Forms.FolderBrowserDialog { Description = "Look for projects in this folder" };
            if (dlg.ShowDialog() != Forms.DialogResult.OK) return;
            if (_list.Children.OfType<CheckBox>().FirstOrDefault(c => dlg.SelectedPath.Equals((string)c.Tag, StringComparison.OrdinalIgnoreCase)) is { } old) old.IsChecked = true;
            else Add(dlg.SelectedPath, dlg.SelectedPath, true);
        };

        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 14) };
        panel.Children.Add(Ui.Label("Look for git projects in"));
        panel.Children.Add(_list);
        panel.Children.Add(add);
        panel.Children.Add(_hint);
        panel.Children.Add(LookWindow.Buttons(this, () =>
        {
            if (Places.Count > 0) return true;
            _hint.Text = "Tick at least one drive or folder.";
            return false;
        }));
        Content = panel;
    }

    private void Add(string path, string text, bool on)
    {
        var c = new CheckBox { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = path, IsChecked = on, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetName(c, path);
        _list.Children.Add(c);
    }
}
