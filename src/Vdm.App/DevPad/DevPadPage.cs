using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>The Dev Pad page: turn it on, connect the iPhone, and choose the keys.</summary>
internal sealed class DevPadPage : UserControl
{
    private readonly AppHost _host;
    private readonly PhoneLink _link;
    private readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 10, Height = 10, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _state = new() { FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _tabs = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _keys = new();
    private readonly TextBlock _none = new() { Text = "No keys on this page yet. Press Add key.", Foreground = Ui.Muted, Margin = new Thickness(4, 18, 0, 18) };
    private string? _pageId;
    private LinkState? _shownState;

    public DevPadPage(AppHost host)
    {
        _host = host;
        _link = host.Link;
        AutomationProperties.SetName(this, "Dev Pad");
        Background = Brushes.White;
        var tool = ToolCatalog.All.First(t => t.Id == ToolCatalog.DevPad);
        var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 24) };
        panel.Children.Add(ToolPage.Heading(tool));

        var card = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        card.Children.Add(_actions);
        card.Children.Add(_dot);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        words.Children.Add(_state);
        words.Children.Add(_detail);
        card.Children.Add(words);
        panel.Children.Add(new Border
        {
            Background = Ui.Page, BorderBrush = Ui.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 14, 14), Margin = new Thickness(0, 20, 0, 0), MinHeight = 66, Child = card,
        });

        var bar = new DockPanel { Margin = new Thickness(0, 22, 0, 10) };
        var add = Ui.FlatButton(Ui.IconLabel(Ui.GlyphAdd, "Add key", Brushes.White, Brushes.White, 13), Ui.Accent, Ui.AccentHover, Brushes.White, 8, new Thickness(14, 8, 14, 8));
        AutomationProperties.SetName(add, "Add key");
        add.VerticalAlignment = VerticalAlignment.Top;
        add.Click += (_, _) => Menu(add, ("App…", AddApps), ("File or program…", AddFile), ("Folder…", AddFolder), ("Website…", AddSite));
        DockPanel.SetDock(add, Dock.Right);
        bar.Children.Add(add);
        bar.Children.Add(_tabs);
        panel.Children.Add(bar);
        panel.Children.Add(_none);
        panel.Children.Add(_keys);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        Loaded += (_, _) => { _link.Changed += OnLink; _link.Pad.Changed += OnPad; ShowState(); ShowKeys(); };
        Unloaded += (_, _) => { _link.Changed -= OnLink; _link.Pad.Changed -= OnPad; };
    }

    private void OnLink() => Dispatcher.BeginInvoke(ShowState);
    private void OnPad() => Dispatcher.BeginInvoke(ShowKeys);

    // ------------------------------------------------------------------ connection

    private void ShowState()
    {
        var state = _link.State;
        bool has = _link.Pairing.HasPhone;
        var name = _link.PhoneName ?? "iPhone";
        (_state.Text, _detail.Text, _dot.Fill) = state switch
        {
            LinkState.Off => ("Dev Pad is off", "Turn it on to make this PC's own Wi-Fi for your iPhone.", Ui.Muted),
            LinkState.NeedsPermission => ("One permission is missing", _link.Message, Ui.Warning),
            LinkState.Starting => ("Starting…", _link.Message, Ui.Warning),
            LinkState.Connected => (name + " is connected", "Wi-Fi " + _link.Ssid, Ui.Success),
            LinkState.Waiting when has => ("Waiting for your " + name, $"On the {name} join the Wi-Fi {_link.Ssid} and open Saathi.", Ui.Accent),
            LinkState.Waiting => ("Ready to connect", "Press Connect iPhone and scan the two codes.", Ui.Accent),
            _ => ("There is a problem", _link.Message + " Saathi tries again by itself.", Ui.Danger),
        };
        _shownState = state;
        _actions.Children.Clear();
        void Button(string text, Action action, bool primary = false)
        {
            var b = primary
                ? Ui.FlatButton(text, Ui.Accent, Ui.AccentHover, Brushes.White, 8, new Thickness(14, 8, 14, 8))
                : Ui.FlatButton(text, Ui.HoverSoft, Ui.Border, Ui.Text, 8, new Thickness(14, 8, 14, 8));
            b.Margin = new Thickness(8, 0, 0, 0);
            AutomationProperties.SetName(b, text);
            b.Click += (_, _) => action();
            _actions.Children.Add(b);
        }
        if (state == LinkState.Off) { Button("Turn on", () => _host.SetTool(ToolCatalog.DevPad, true), primary: true); return; }
        if (state == LinkState.NeedsPermission) Button("Allow", Allow, primary: true);
        if (state == LinkState.Problem) Button("Try again", _link.Retry, primary: true);
        if (state is LinkState.Waiting or LinkState.Connected)
        {
            if (has) Button("Forget " + name, Forget);
            Button(has ? "Connect again" : "Connect iPhone", Connect, primary: !has);
        }
        Button("Turn off", () => _host.SetTool(ToolCatalog.DevPad, false));
    }

    private async void Allow()
    {
        if (await FirewallRule.AllowAsync()) _link.Retry();
        else if (_shownState == LinkState.NeedsPermission) _detail.Text = "It was not allowed, so the iPhone can't connect. Press Allow and answer Yes.";
    }

    private void Connect() => new ConnectWindow(_link) { Owner = Window.GetWindow(this) }.ShowDialog();

    private void Forget()
    {
        if (MessageBox.Show(Window.GetWindow(this)!, "Forget this phone? It can't use Dev Pad until you connect it again.", AppInfo.Name,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) _link.Forget();
    }

    // ------------------------------------------------------------------ pages and keys

    private static void Menu(FrameworkElement at, params (string Text, Action? Action)[] items)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (text, action) in items)
        {
            if (text == "-") { menu.Items.Add(new Separator()); continue; }
            var m = new MenuItem { Header = text.Replace("_", "__"), IsEnabled = action != null };
            m.Click += (_, _) => action?.Invoke();
            menu.Items.Add(m);
        }
        menu.IsOpen = true;
    }

    private void ShowKeys()
    {
        var pages = _link.Pad.Pages;
        var page = pages.FirstOrDefault(p => p.Id == _pageId) ?? pages[0];
        _pageId = page.Id;

        _tabs.Children.Clear();
        foreach (var p in pages)
        {
            bool on = p.Id == page.Id;
            var b = Ui.FlatButton(p.Name, on ? Ui.AccentSoft : Brushes.Transparent, on ? Ui.AccentSoft : Ui.HoverSoft, on ? Ui.Accent : Ui.Text, 8, new Thickness(14, 8, 14, 8));
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            b.ToolTip = on ? "Click again to rename, move or delete this page" : null;
            AutomationProperties.SetName(b, "Page " + p.Name);
            b.Click += (_, _) => { if (on) PageMenu(b, p, pages); else { _pageId = p.Id; ShowKeys(); } };
            b.ContextMenuOpening += (_, e) => e.Handled = true;
            _tabs.Children.Add(b);
        }
        var more = Ui.FlatButton(new TextBlock { Text = Ui.GlyphAdd, FontFamily = Ui.IconFont, FontSize = 13, Foreground = Ui.Muted }, Brushes.Transparent, Ui.HoverSoft, Ui.Muted, 8, new Thickness(11, 10, 11, 10));
        more.ToolTip = "Add a page";
        AutomationProperties.SetName(more, "Add page");
        more.Click += (_, _) => AddPage();
        _tabs.Children.Add(more);

        _none.Visibility = page.Keys.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _keys.Children.Clear();
        foreach (var k in page.Keys) _keys.Children.Add(Tile(k, page, pages));
    }

    private Button Tile(PadKey key, PadPage page, List<PadPage> pages)
    {
        var face = new Grid { Width = 48, Height = 48 };
        if (_link.IconOf(key) is { } png)
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(png));
            image.EndInit();
            var view = new Image { Source = image };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            face.Children.Add(view);
        }
        else
        {
            face.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11), Background = Ui.Accent,
                Child = new TextBlock { Text = System.Globalization.StringInfo.GetNextTextElement(key.Name).ToUpperInvariant(), FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        }
        var content = new StackPanel { Width = 88 };
        content.Children.Add(face);
        content.Children.Add(new TextBlock { Text = key.Name, FontSize = 12, Foreground = Ui.Text, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Height = 34, Margin = new Thickness(0, 8, 0, 0) });
        var b = Ui.FlatButton(content, Ui.Page, Ui.HoverSoft, Ui.Text, 12, new Thickness(8, 14, 8, 6));
        b.Margin = new Thickness(0, 0, 10, 10);
        b.ToolTip = key.Name + "\n" + key.Target;
        AutomationProperties.SetName(b, "Key " + key.Name);
        int at = page.Keys.FindIndex(k => k.Id == key.Id);
        b.Click += (_, _) =>
        {
            var items = new List<(string, Action?)>
            {
                ("Open now", async () =>
                {
                    var (ok, message) = await KeyLauncher.OpenAsync(key);
                    if (!ok) MessageBox.Show(message, AppInfo.Name);
                }),
                ("Rename…", () => Rename("Rename key", key.Name, n => _link.Pad.Update(p => Key(p, key.Id, k => k.Name = n)))),
                ("Move left", at > 0 ? () => Move(key.Id, -1) : null),
                ("Move right", at < page.Keys.Count - 1 ? () => Move(key.Id, 1) : null),
            };
            foreach (var other in pages.Where(p => p.Id != page.Id))
                items.Add(("Move to " + other.Name, () => _link.Pad.Update(all =>
                {
                    var from = all.FirstOrDefault(p => p.Keys.Any(k => k.Id == key.Id));
                    var to = all.FirstOrDefault(p => p.Id == other.Id);
                    if (from == null || to == null) return;
                    var k = from.Keys.First(x => x.Id == key.Id);
                    from.Keys.Remove(k);
                    to.Keys.Add(k);
                })));
            items.Add(("-", null));
            items.Add(("Delete key", () => _link.Pad.Update(p => { foreach (var x in p) x.Keys.RemoveAll(k => k.Id == key.Id); })));
            Menu(b, items.ToArray());
        };
        return b;
    }

    private static void Key(List<PadPage> pages, string id, Action<PadKey> change)
    {
        foreach (var k in pages.SelectMany(p => p.Keys).Where(k => k.Id == id)) change(k);
    }

    private void Move(string id, int by) => _link.Pad.Update(pages =>
    {
        var page = pages.FirstOrDefault(p => p.Keys.Any(k => k.Id == id));
        if (page == null) return;
        int i = page.Keys.FindIndex(k => k.Id == id), to = i + by;
        if (to < 0 || to >= page.Keys.Count) return;
        (page.Keys[i], page.Keys[to]) = (page.Keys[to], page.Keys[i]);
    });

    private void Rename(string title, string now, Action<string> save)
    {
        var ask = new AskWindow(title, new[] { ("Name", now) }, v => v[0].Length == 0 ? "Type a name." : null) { Owner = Window.GetWindow(this) };
        if (ask.ShowDialog() == true) save(ask.Values[0]);
    }

    private void AddPage() => Rename("New page", "", name =>
    {
        var page = new PadPage { Name = name };
        _pageId = page.Id;
        _link.Pad.Update(p => p.Add(page));
    });

    private void PageMenu(Button at, PadPage page, List<PadPage> pages)
    {
        int i = pages.FindIndex(p => p.Id == page.Id);
        void Shift(int by) => _link.Pad.Update(all =>
        {
            int from = all.FindIndex(p => p.Id == page.Id), to = from + by;
            if (from >= 0 && to >= 0 && to < all.Count) (all[from], all[to]) = (all[to], all[from]);
        });
        Menu(at,
            ("Rename…", () => Rename("Rename page", page.Name, n => _link.Pad.Update(all => { foreach (var p in all.Where(p => p.Id == page.Id)) p.Name = n; }))),
            ("Move left", i > 0 ? () => Shift(-1) : null),
            ("Move right", i < pages.Count - 1 ? () => Shift(1) : null),
            ("-", null),
            ("Delete page", pages.Count > 1 ? () => DeletePage(page) : null));
    }

    private void DeletePage(PadPage page)
    {
        if (page.Keys.Count > 0 && MessageBox.Show(Window.GetWindow(this)!, $"Delete the page \"{page.Name}\" and its {page.Keys.Count} keys?", AppInfo.Name,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _link.Pad.Update(all => all.RemoveAll(p => p.Id == page.Id));
    }

    private void Add(IEnumerable<PadKey> keys) => _link.Pad.Update(pages => (pages.FirstOrDefault(p => p.Id == _pageId) ?? pages[0]).Keys.AddRange(keys));

    private void AddApps()
    {
        var pick = new AppPickerWindow { Owner = Window.GetWindow(this) };
        if (pick.ShowDialog() == true)
            Add(pick.Picked.Select(a => new PadKey { Name = a.Name, Kind = PadKinds.App, Target = a.Id, Program = a.Program }));
    }

    private void AddFile()
    {
        // A shortcut stays a shortcut (it can carry arguments), so links aren't followed.
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a file or program", DereferenceLinks = false, Multiselect = true };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
            Add(dlg.FileNames.Select(f => new PadKey { Name = Path.GetFileNameWithoutExtension(f), Kind = PadKinds.File, Target = f }));
    }

    private void AddFolder()
    {
        using var dlg = new Forms.FolderBrowserDialog { Description = "Choose a folder", UseDescriptionForTitle = true };
        if (dlg.ShowDialog() == Forms.DialogResult.OK)
            Add(new[] { new PadKey { Name = Path.GetFileName(dlg.SelectedPath.TrimEnd('\\')) is { Length: > 0 } n ? n : dlg.SelectedPath, Kind = PadKinds.Folder, Target = dlg.SelectedPath } });
    }

    private void AddSite()
    {
        static string Full(string s) => s.Contains("://") ? s : "https://" + s;
        var ask = new AskWindow("Add website", new[] { ("Address", ""), ("Name", "") },
            v => PadKinds.IsWebAddress(Full(v[0])) ? null : "Type a web address, like example.com.") { Owner = Window.GetWindow(this) };
        if (ask.ShowDialog() != true) return;
        var url = Full(ask.Values[0]);
        Add(new[] { new PadKey { Name = ask.Values[1].Length > 0 ? ask.Values[1] : new Uri(url).Host, Kind = PadKinds.Web, Target = url } });
    }
}
