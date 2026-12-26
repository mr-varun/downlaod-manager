using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Chooses the keys that one key opens. They run in the order they are ticked.</summary>
internal sealed class StepsWindow : Window
{
    private readonly TextBox _name = new() { Padding = new Thickness(6, 5, 6, 5) };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Height = 280, BorderBrush = Ui.Border };
    private readonly TextBlock _order = Ui.Hint("");
    private readonly List<PadKey> _picked = new();

    public string KeyName => _name.Text.Trim();
    public string Target => string.Join(' ', _picked.Select(k => k.Id));

    public StepsWindow(IEnumerable<PadPage> pages, PadKey? edit)
    {
        Ui.ApplyWindowDefaults(this);
        Title = "Several keys in one - " + AppInfo.Name;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _name.Text = edit?.Name ?? "Start work";
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_list, "Keys");
        var keys = pages.SelectMany(p => p.Keys).Where(k => k.Kind != PadKinds.Steps).ToList();
        foreach (var k in keys)
        {
            var item = new ListBoxItem { Content = k.Name, Tag = k, Padding = new Thickness(8, 6, 8, 6) };
            AutomationProperties.SetName(item, k.Name);
            _list.Items.Add(item);
        }
        _list.SelectionChanged += (_, e) =>
        {
            foreach (ListBoxItem i in e.RemovedItems) _picked.Remove((PadKey)i.Tag);
            foreach (ListBoxItem i in e.AddedItems) _picked.Add((PadKey)i.Tag);
            _order.Text = _picked.Count == 0 ? "Click the keys in the order they should open." : string.Join("  →  ", _picked.Select(k => k.Name));
        };
        _order.Text = "Click the keys in the order they should open.";
        foreach (var id in (edit?.Target ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (_list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ((PadKey)i.Tag).Id == id) is { } old) old.IsSelected = true;

        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 14) };
        panel.Children.Add(Ui.Label("Name"));
        panel.Children.Add(_name);
        panel.Children.Add(Ui.Label("Keys"));
        panel.Children.Add(_list);
        panel.Children.Add(_order);
        panel.Children.Add(LookWindow.Buttons(this, () =>
        {
            if (_picked.Count == 0 || KeyName.Length == 0) { _order.Text = "Give it a name and click at least one key."; return false; }
            return true;
        }));
        Content = panel;
    }
}

/// <summary>An emoji and a colour for a key.</summary>
internal sealed class LookWindow : Window
{
    private static readonly string[] Ideas = { "🚀", "💻", "🌐", "📁", "🎵", "🎬", "📷", "💬", "📧", "🏦", "🧮", "🛠", "🔥", "⭐", "❤️", "🎮" };
    private readonly TextBox _emoji = new() { Padding = new Thickness(6, 5, 6, 5), Width = 90, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly WrapPanel _colors = new();

    public string Emoji => _emoji.Text.Trim();
    public string Color { get; private set; }

    public LookWindow(PadKey key)
    {
        Ui.ApplyWindowDefaults(this);
        Title = "Look of " + key.Name;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Color = key.Color;
        _emoji.Text = key.Emoji;
        AutomationProperties.SetName(_emoji, "Emoji");
        var ideas = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var x in Ideas)
        {
            var b = Ui.FlatButton(new TextBlock { Text = x, FontSize = 18 }, Brushes.Transparent, Ui.HoverSoft, Ui.Text, 8, new Thickness(7, 4, 7, 4));
            AutomationProperties.SetName(b, "Emoji " + x);
            b.Click += (_, _) => _emoji.Text = x;
            ideas.Children.Add(b);
        }
        ShowColors();
        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 14) };
        panel.Children.Add(Ui.Label("Emoji (empty = the usual icon; Win + . shows them all; in colour on the iPhone)"));
        panel.Children.Add(_emoji);
        panel.Children.Add(ideas);
        panel.Children.Add(Ui.Label("Colour"));
        panel.Children.Add(_colors);
        panel.Children.Add(Buttons(this, () => true));
        Content = panel;
    }

    private void ShowColors()
    {
        _colors.Children.Clear();
        foreach (var (id, hex) in PadLooks.Colors.Prepend(("", "#ffffff")))
        {
            var fill = (Brush)new BrushConverter().ConvertFromString(hex)!;
            var b = Ui.FlatButton(new TextBlock { Text = Color == id ? Ui.GlyphFinished : " ", FontFamily = Ui.IconFont, FontSize = 14, Width = 16, Foreground = id == "" ? Ui.Text : Brushes.White }, id == "" ? Ui.Border : fill, id == "" ? Ui.Border : fill, Ui.Text, 10, new Thickness(9, 9, 9, 9));
            b.Margin = new Thickness(0, 4, 8, 4);
            b.ToolTip = id == "" ? "No colour" : id;
            AutomationProperties.SetName(b, id == "" ? "No colour" : "Colour " + id);
            b.Click += (_, _) => { Color = id; ShowColors(); };
            _colors.Children.Add(b);
        }
    }

    /// <summary>Cancel and Save. Save closes the window when the check says it's fine.</summary>
    public static StackPanel Buttons(Window w, Func<bool> check)
    {
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        var ok = Ui.DialogButton("Save", primary: true);
        ok.Click += (_, _) => { if (check()) w.DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        return buttons;
    }
}
