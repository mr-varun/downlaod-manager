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
    private readonly WrapPanel _tabs = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _keys = new();
    private readonly TextBlock _none = new() { Text = "No keys on this page yet. Press Add key.", Foreground = Ui.Muted, Margin = new Thickness(4, 18, 0, 18) };
    private string? _pageId;

    public DevPadPage(AppHost host)
    {
        _host = host;
        _link = host.Link;
        AutomationProperties.SetName(this, "Dev Pad");
        Background = Brushes.White;
        var tool = ToolCatalog.All.First(t => t.Id == ToolCatalog.DevPad);
        var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 24) };
        panel.Children.Add(ToolPage.Heading(tool));

        panel.Children.Add(new PhoneCard(host, tool));

        var bar = new DockPanel { Margin = new Thickness(0, 22, 0, 10) };
        var add = Ui.FlatButton(Ui.IconLabel(Ui.GlyphAdd, "Add key", Brushes.White, Brushes.White, 13), Ui.Accent, Ui.AccentHover, Brushes.White, 8, new Thickness(14, 8, 14, 8));
        AutomationProperties.SetName(add, "Add key");
        add.VerticalAlignment = VerticalAlignment.Top;
        add.Click += (_, _) => Menu(add, ("App…", AddApps), ("File or program…", AddFile), ("Folder…", AddFolder), ("Website…", () => Site(null)),
            ("-", null), ("Shortcut keys…", () => Shortcut(null)), ("Text…", () => Snippet(null)), ("Command…", () => Command(null)), ("PC action…", () => AddAction(add)), ("Several keys in one…", () => Steps(null)));
        DockPanel.SetDock(add, Dock.Right);
        bar.Children.Add(add);
        bar.Children.Add(_tabs);
        panel.Children.Add(bar);
        panel.Children.Add(_none);
        panel.Children.Add(_keys);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        Loaded += (_, _) => { _link.Pad.Changed += OnPad; ShowKeys(); };
        Unloaded += (_, _) => _link.Pad.Changed -= OnPad;
    }

    private void OnPad() => Dispatcher.BeginInvoke(ShowKeys);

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
        if (PadLooks.Emoji(key) is { } emoji)
        {
            face.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11), Background = Fill(key) ?? Ui.HoverSoft,
                Child = new TextBlock { Text = emoji, FontSize = 24, Foreground = key.Color.Length > 0 ? Brushes.White : Ui.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        }
        else if (_link.IconOf(key) is { } png)
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(png));
            image.EndInit();
            var view = new Image { Source = image };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            if (Fill(key) is { } fill) { face.Children.Add(new Border { CornerRadius = new CornerRadius(11), Background = fill }); view.Margin = new Thickness(8); }
            face.Children.Add(view);
        }
        else
        {
            face.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11), Background = Fill(key) ?? Ui.Accent,
                Child = new TextBlock { Text = System.Globalization.StringInfo.GetNextTextElement(key.Name).ToUpperInvariant(), FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        }
        var content = new StackPanel { Width = 88 };
        content.Children.Add(face);
        content.Children.Add(new TextBlock { Text = key.Name, FontSize = 12, Foreground = Ui.Text, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Height = 34, Margin = new Thickness(0, 8, 0, 0) });
        var b = Ui.FlatButton(content, Ui.Page, Ui.HoverSoft, Ui.Text, 12, new Thickness(8, 14, 8, 6));
        b.Margin = new Thickness(0, 0, 10, 10);
        if (key.GKey > 0)
            face.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Background = Ui.Accent, Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, -8, -16, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = "G" + key.GKey, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
            });
        b.ToolTip = key.Name + "\n" + About(key) + (key.GKey > 0 ? $"\nG{key.GKey} on the keyboard ({GKeys.Combination(key.GKey)})" : "");
        AutomationProperties.SetName(b, "Key " + key.Name + (key.GKey > 0 ? ", G" + key.GKey : ""));
        int at = page.Keys.FindIndex(k => k.Id == key.Id);
        b.Click += (_, _) =>
        {
            var items = new List<(string, Action?)>
            {
                ("Open now", async () =>
                {
                    var (ok, message) = await _link.Runner.RunAsync(key);
                    if (!ok) MessageBox.Show(message, AppInfo.Name);
                }),
                ("Edit…", Editor(key)),
                ("Emoji and colour…", () => Look(key)),
                ("Rename…", () => Rename("Rename key", key.Name, n => _link.Pad.Update(p => Key(p, key.Id, k => k.Name = n)))),
                (key.GKey > 0 ? $"Keyboard key: G{key.GKey}…" : "Keyboard key…", () => GKeyMenu(b, key, pages)),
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
            items.RemoveAll(i => i is { Item1: "Edit…", Item2: null });
            Menu(b, items.ToArray());
        };
        // Drag a key onto another one to put it there.
        Point? from = null;
        b.PreviewMouseLeftButtonDown += (_, e) => from = e.GetPosition(this);
        b.PreviewMouseLeftButtonUp += (_, _) => from = null;
        b.PreviewMouseMove += (_, e) =>
        {
            if (from is not { } start || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
            var at = e.GetPosition(this);
            if (Math.Abs(at.X - start.X) < 8 && Math.Abs(at.Y - start.Y) < 8) return;
            from = null;
            b.ReleaseMouseCapture();
            DragDrop.DoDragDrop(b, new DataObject("saathi-key", key.Id), DragDropEffects.Move);
        };
        b.AllowDrop = true;
        b.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("saathi-key") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        b.Drop += (_, e) => { if (e.Data.GetData("saathi-key") is string id) { e.Handled = true; Put(id, key.Id); } };
        return b;
    }

    /// <summary>Which G key of the keyboard opens this too.</summary>
    private void GKeyMenu(Button at, PadKey key, List<PadPage> pages)
    {
        void Set(int g) => _link.Pad.Update(all =>
        {
            foreach (var k in all.SelectMany(p => p.Keys)) if (k.GKey == g) k.GKey = 0; // it moves here
            Key(all, key.Id, k => k.GKey = g);
        });
        var taken = _host.GKeys.Taken;
        var items = new List<(string, Action?)> { ("In your keyboard's program, set G1 to " + GKeys.Combination(1) + ", G2 to " + GKeys.Combination(2) + " and so on", null), ("-", null) };
        for (int n = 1; n <= PadLayout.GKeys; n++)
        {
            int g = n;
            var used = pages.SelectMany(p => p.Keys).FirstOrDefault(k => k.GKey == g);
            items.Add(($"G{g}" + (used == null ? "" : used.Id == key.Id ? "  (this one)" : $"  (now {used.Name})") + (taken.Contains(g) ? "  - another program uses it" : ""), () => Set(g)));
        }
        if (key.GKey > 0) { items.Add(("-", null)); items.Add(("No keyboard key", () => _link.Pad.Update(all => Key(all, key.Id, k => k.GKey = 0)))); }
        Menu(at, items.ToArray());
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

    /// <summary>Puts a key where another one is now.</summary>
    private void Put(string id, string place) => _link.Pad.Update(pages =>
    {
        if (id == place) return;
        var page = pages.FirstOrDefault(p => p.Keys.Any(k => k.Id == id));
        if (page == null || page.Keys.All(k => k.Id != place)) return;
        int from = page.Keys.FindIndex(k => k.Id == id), to = page.Keys.FindIndex(k => k.Id == place);
        var key = page.Keys[from];
        page.Keys.RemoveAt(from);
        page.Keys.Insert(to, key);
    });

    private static Brush? Fill(PadKey k) => PadLooks.Hex(k.Color) is { } hex ? (Brush)new BrushConverter().ConvertFromString(hex)! : null;

    private string About(PadKey k) => k.Kind switch
    {
        PadKinds.Action => PcActions.Find(k.Target)?.Name ?? "",
        PadKinds.Steps => string.Join(" → ", k.Target.Split(' ').Select(id => _link.Pad.Find(id)?.Name).OfType<string>()),
        PadKinds.Command when k.Folder.Length > 0 => k.Target + "\nin " + k.Folder,
        _ => k.Target.Length > 200 ? k.Target[..200] + "…" : k.Target,
    };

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

    // ------------------------------------------------------------------ keys with something typed in: the same window adds and edits

    private Action? Editor(PadKey key) => key.Kind switch
    {
        PadKinds.Web => () => Site(key),
        PadKinds.Keys => () => Shortcut(key),
        PadKinds.Text => () => Snippet(key),
        PadKinds.Command => () => Command(key),
        PadKinds.Steps => () => Steps(key),
        _ => null,
    };

    private void Save(PadKey? edit, string kind, string name, string target, string folder = "")
    {
        if (edit == null) Add(new[] { new PadKey { Name = name, Kind = kind, Target = target, Folder = folder } });
        else _link.Pad.Update(p => Key(p, edit.Id, k => (k.Name, k.Target, k.Folder) = (name, target, folder)));
    }

    private string[]? Ask(string title, (string, string)[] fields, Func<string[], string?> check, string? hint = null, int tall = -1)
    {
        var ask = new AskWindow(title, fields, check, hint, tall) { Owner = Window.GetWindow(this) };
        return ask.ShowDialog() == true ? ask.Values : null;
    }

    private void Site(PadKey? edit)
    {
        static string Full(string s) => s.Contains("://") ? s : "https://" + s;
        if (Ask("Website", new[] { ("Address", edit?.Target ?? ""), ("Name", edit?.Name ?? "") },
                v => PadKinds.IsWebAddress(Full(v[0])) ? null : "Type a web address, like example.com.") is not { } v) return;
        var url = Full(v[0]);
        Save(edit, PadKinds.Web, v[1].Length > 0 ? v[1] : new Uri(url).Host, url);
    }

    private void Shortcut(PadKey? edit)
    {
        static string Nice(string s) => string.Join("+", s.Split('+').Select(p => p.Trim()).Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
        if (Ask("Shortcut keys", new[] { ("Keys", edit?.Target ?? ""), ("Name", edit?.Name ?? "") },
                v => PhoneKeys.Parse(v[0]) == null ? "Type keys with + between them, like Ctrl+Shift+P." : null,
                "For example Ctrl+Shift+P, Alt+F4, Win+E or F5. They go to the window that is in front.") is not { } v) return;
        Save(edit, PadKinds.Keys, v[1].Length > 0 ? v[1] : Nice(v[0]), Nice(v[0]));
    }

    private void Snippet(PadKey? edit)
    {
        if (Ask("Text", new[] { ("Name", edit?.Name ?? ""), ("Text", edit?.Target ?? "") },
                v => v[0].Length == 0 ? "Type a name." : v[1].Length == 0 ? "Type the text." : v[1].Length > PadKinds.MaxText ? $"The text can have {PadKinds.MaxText} letters at most." : null,
                "It is typed into the window that is in front. Don't save passwords here: the text is kept in a normal file.", tall: 1) is not { } v) return;
        Save(edit, PadKinds.Text, v[0], v[1]);
    }

    private void Command(PadKey? edit)
    {
        if (Ask("Command", new[] { ("Name", edit?.Name ?? ""), ("Command", edit?.Target ?? ""), ("Folder", edit?.Folder ?? "") },
                v => v[0].Length == 0 ? "Type a name." : v[1].Length == 0 ? "Type a command." : v[1].Length > PadKinds.MaxText ? "The command is too long." : v[2].Length > 0 && !Directory.Exists(v[2]) ? "This folder doesn't exist." : null,
                "It runs in a command window that stays open. For example npm run dev, or git status.") is not { } v) return;
        Save(edit, PadKinds.Command, v[0], v[1], v[2]);
    }

    private void Steps(PadKey? edit)
    {
        var w = new StepsWindow(_link.Pad.Pages, edit) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() == true) Save(edit, PadKinds.Steps, w.KeyName, w.Target);
    }

    private void AddAction(Button at) => Dispatcher.BeginInvoke(() =>
        Menu(at, PcActions.All.Select<PcAction, (string, Action?)>(a => (a.Name, () => Save(null, PadKinds.Action, a.Name, a.Id))).ToArray()));

    private void Look(PadKey key)
    {
        var w = new LookWindow(key) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() == true) _link.Pad.Update(p => Key(p, key.Id, k => (k.Emoji, k.Color) = (w.Emoji, w.Color)));
    }
}
