using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vdm.Core;

namespace Vdm.App;

/// <summary>The apps of the Start menu with a search box. Several can be picked at once.</summary>
internal sealed class AppPickerWindow : Window
{
    private readonly TextBox _search = new() { Padding = new Thickness(8, 6, 8, 6) };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0) };
    private readonly TextBlock _hint = Ui.Hint("Reading the list of apps…");
    private List<InstalledApp> _apps = new();

    public IReadOnlyList<InstalledApp> Picked { get; private set; } = Array.Empty<InstalledApp>();

    public AppPickerWindow()
    {
        Ui.ApplyWindowDefaults(this);
        Title = "Add apps - " + AppInfo.Name;
        Width = 460;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        AutomationProperties.SetName(_search, "Search apps");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);

        var top = new StackPanel { Margin = new Thickness(16, 14, 16, 8) };
        top.Children.Add(Ui.Label("Search apps", 0));
        top.Children.Add(_search);
        top.Children.Add(_hint);
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        var add = Ui.DialogButton("Add", primary: true);
        add.Click += (_, _) => Finish();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 10, 16, 12) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        var footer = new Border { BorderBrush = Ui.Border, BorderThickness = new Thickness(0, 1, 0, 0), Background = Ui.ToolbarBg, Child = buttons };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_list);
        Content = root;

        _search.TextChanged += (_, _) => ShowApps();
        _list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && _list.SelectedItem != null) Finish(); };
        Loaded += async (_, _) =>
        {
            _search.Focus();
            try
            {
                _apps = await ShellIcons.AppsAsync();
                _hint.Text = "Hold Ctrl to pick several.";
                ShowApps();
            }
            catch (Exception ex)
            {
                WindowsIntegration.Log(ex, "Apps list");
                _hint.Text = "The list of apps can't be read. Use \"File or program\" instead.";
            }
        };
    }

    private void ShowApps()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _list.Items.Clear();
        foreach (var app in _apps.Where(a => words.All(w => a.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase))))
        {
            var icon = new Image { Width = 24, Height = 24, Margin = new Thickness(4, 0, 12, 0) };
            // Icons are read only for rows that come into view.
            icon.Loaded += (_, _) => icon.Source ??= ShellIcons.Image(@"shell:AppsFolder\" + app.Id, 32);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Text });
            var item = new ListBoxItem { Content = row, Tag = app };
            AutomationProperties.SetName(item, app.Name);
            _list.Items.Add(item);
        }
        if (words.Length > 0 && _list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void Finish()
    {
        Picked = _list.SelectedItems.OfType<ListBoxItem>().Select(i => (InstalledApp)i.Tag).ToList();
        if (Picked.Count > 0) DialogResult = true;
    }
}

/// <summary>A small window that asks for a few texts.</summary>
internal sealed class AskWindow : Window
{
    private readonly TextBox[] _boxes;
    private readonly TextBlock _error = new() { Foreground = Ui.Danger, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public AskWindow(string title, (string Label, string Value)[] fields, Func<string[], string?> check, string? hint = null, int tall = -1)
    {
        Ui.ApplyWindowDefaults(this);
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 14) };
        _boxes = fields.Select((f, i) =>
        {
            var b = new TextBox { Text = f.Value, Padding = new Thickness(6, 5, 6, 5) };
            if (i == tall) (b.AcceptsReturn, b.Height, b.TextWrapping, b.VerticalScrollBarVisibility) = (true, 130, TextWrapping.Wrap, ScrollBarVisibility.Auto);
            AutomationProperties.SetName(b, f.Label);
            panel.Children.Add(Ui.Label(f.Label));
            panel.Children.Add(b);
            return b;
        }).ToArray();
        if (hint != null) panel.Children.Add(Ui.Hint(hint));
        panel.Children.Add(_error);
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        var ok = Ui.DialogButton("Save", primary: true);
        ok.Click += (_, _) =>
        {
            if (check(Values) is { } problem) _error.Text = problem;
            else DialogResult = true;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => { _boxes[0].Focus(); _boxes[0].SelectAll(); };
    }

    public string[] Values => _boxes.Select(b => b.Text.Trim()).ToArray();
}
