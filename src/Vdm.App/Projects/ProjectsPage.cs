using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vdm.Core;
using Vdm.Core.Projects;
using static Vdm.App.ProjectParts;

namespace Vdm.App;

/// <summary>The Projects page: every git project with its state. Only the Commit and Push buttons change something.</summary>
internal sealed class ProjectsPage : UserControl
{
    private sealed record Filter(string Name, ProjectNeed? Color, Func<Project, bool> Match, bool Always);

    private static bool Has(Project p, ProjectNeed need) => p.State?.Notes.Any(n => n.Need == need) == true;

    private static readonly Filter[] Filters =
    {
        new("All projects", null, _ => true, true),
        new("Not committed", ProjectNeed.NotCommitted, p => Has(p, ProjectNeed.NotCommitted), true),
        new("Not pushed", ProjectNeed.NotPushed, p => Has(p, ProjectNeed.NotPushed), true),
        new("No GitHub copy", ProjectNeed.NoOnlineCopy, p => Has(p, ProjectNeed.NoOnlineCopy), true),
        new("Newer on GitHub", ProjectNeed.NewerOnline, p => Has(p, ProjectNeed.NewerOnline), false),
        new("With a problem", ProjectNeed.Problem, p => Has(p, ProjectNeed.Problem), false),
        new("Not checked", ProjectNeed.NotChecked, p => p.State == null || Has(p, ProjectNeed.NotChecked), false),
        new("Safe", ProjectNeed.Clean, p => Has(p, ProjectNeed.Clean), true),
    };

    private readonly AppHost _host;
    private readonly ProjectService _service;
    private readonly ToolInfo _tool = ToolCatalog.All.First(t => t.Id == ToolCatalog.Projects);
    private readonly TextBlock _message = new() { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _tiles = new() { Margin = new Thickness(0, 18, 0, 0) };
    private readonly ProgressBar _progress = new() { Maximum = 1, Height = 3, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ui.Accent };
    private readonly TextBox _search = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 4, 0, 4) };
    private readonly ListBox _list = PlainList("Projects");
    private readonly TextBlock _none = Empty("");
    private readonly Dictionary<Project, ListBoxItem> _rows = new();
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly DockPanel _tools = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _refresh, _scan, _menu, _on;
    private readonly Grid _split = new();
    private readonly ProjectDetails _details;
    private readonly GridSplitter _splitter = new() { Background = Brushes.Transparent };
    private Filter _filter = Filters[0];
    private bool _showHidden, _filling;

    public ProjectsPage(AppHost host)
    {
        (_host, _service) = (host, host.Projects);
        AutomationProperties.SetName(this, "Projects");
        Background = Brushes.White;

        _refresh = Button("Refresh", () => _ = _service.RefreshAsync(), primary: true, tip: "Check every project again, also with GitHub (F5)", glyph: GlyphRefresh);
        _scan = Button("Check projects", Scan, tip: "Look for new and removed projects", glyph: Ui.GlyphSearch);
        _menu = Icon(GlyphMore, "More", b => OpenMenu(b, PageMenu()));
        _menu.Margin = new Thickness(6, 0, 0, 0);
        _on = Button("Turn on", TurnOn, primary: true);
        _details = new ProjectDetails(() => _list.SelectedItem = null, (b, p) => OpenMenu(b, RowMenu(p)), Commit, Push);

        var head = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        head.Children.Add(_actions);
        head.Children.Add(ToolPage.Heading(_tool));

        var searchBox = SearchBox();
        DockPanel.SetDock(searchBox, Dock.Left);
        _tools.Children.Add(searchBox);
        _message.Margin = new Thickness(14, 0, 0, 0);
        _tools.Children.Add(_message);

        var top = new StackPanel { Margin = new Thickness(24, 18, 24, 6) };
        top.Children.Add(head);
        top.Children.Add(_tiles);
        top.Children.Add(_tools);
        _progress.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(_progress);

        var lists = new Grid { Margin = new Thickness(14, 0, 6, 0) };
        lists.Children.Add(_list);
        lists.Children.Add(_none);
        _split.Children.Add(lists);
        _split.Children.Add(_details);
        _split.Children.Add(_splitter);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_split);
        Content = root;

        _list.SelectionChanged += (_, _) => { if (!_filling) ShowDetails(); };
        _split.SizeChanged += (_, _) => Arrange();
        PreviewKeyDown += (_, e) =>
        {
            if (!IsOn) return;
            if (e.Key == Key.F5) { _ = _service.RefreshAsync(); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }
            else if (e.Key == Key.Escape && _list.SelectedItem != null) { _list.SelectedItem = null; e.Handled = true; }
        };
        Loaded += (_, _) =>
        {
            _service.Changed += OnService;
            _service.ProjectRead += OnRead;
            Fill();
            bool old = _service.RefreshedAt is not { } at || DateTime.Now - at > TimeSpan.FromMinutes(2);
            if (IsOn && old && !_service.Busy && _service.List.Projects.Count > 0) _ = _service.RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            _service.Changed -= OnService;
            _service.ProjectRead -= OnRead;
            _details.Stop();
        };
    }

    private bool IsOn => _host.Settings.IsToolOn(_tool.Id);
    private Project? Chosen => (_list.SelectedItem as ListBoxItem)?.Tag as Project;

    private FrameworkElement SearchBox()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = Ui.GlyphSearch, FontFamily = Ui.IconFont, FontSize = 13, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var placeholder = new TextBlock { Text = "Search projects", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(2, 0, 0, 0) };
        AutomationProperties.SetName(_search, "Search projects");
        Grid.SetColumn(_search, 1);
        Grid.SetColumn(placeholder, 1);
        g.Children.Add(_search);
        g.Children.Add(placeholder);
        _search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        };
        return new Border { Width = 260, CornerRadius = new CornerRadius(8), BorderBrush = Ui.Border, BorderThickness = new Thickness(1), Padding = new Thickness(10, 3, 10, 3), Child = g };
    }

    // ------------------------------------------------------------------ actions

    private void TurnOn()
    {
        _host.SetTool(_tool.Id, true);
        Fill();
        if (_service.List.Roots.Count == 0) ChoosePlaces();
        else if (!_service.Busy) _ = _service.RefreshAsync();
    }

    private void Scan()
    {
        if (_service.List.Roots.Count == 0) ChoosePlaces();
        else _ = _service.ScanAsync();
    }

    private void ChoosePlaces()
    {
        var w = new PlacesWindow(_service.List.Roots) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() != true) return;
        _service.List.SetRoots(w.Places);
        _ = _service.ScanAsync();
    }

    private IEnumerable<(string, Action)> PageMenu()
    {
        yield return ("Where to look…", ChoosePlaces);
        int hidden = _service.List.Projects.Count(p => p.Hidden);
        if (hidden > 0) yield return (_showHidden ? "Don't show hidden projects" : $"Show hidden projects ({hidden})", () => { _showHidden = !_showHidden; Fill(); });
        yield return ("-", () => { });
        yield return ("Turn off Projects", () => { _host.SetTool(_tool.Id, false); Fill(); });
    }

    private IEnumerable<(string, Action)> RowMenu(Project p)
    {
        if (CanCommit(p)) yield return ("Commit…", () => Commit(p));
        if (CanPush(p)) yield return ("Push…", () => Push(p));
        if (CanCommit(p) || CanPush(p)) yield return ("-", () => { });
        yield return ("Open folder", () => OpenFolder(p));
        if (VsCode != null) yield return ("Open in VS Code", () => OpenCode(p));
        if (p.State?.Web != null) yield return ("Open on GitHub", () => OpenWeb(p));
        yield return ("Copy path", () => Clipboard.SetDataObject(p.Path, true));
        yield return ("-", () => { });
        yield return ("Change name…", () => Rename(p));
        yield return (p.Hidden ? "Show again" : "Hide", () => Hide(p));
    }

    private void Commit(Project p)
    {
        var w = new CommitWindow(p) { Owner = Window.GetWindow(this) };
        w.ShowDialog();
        if (w.Changed) _ = _service.AfterActionAsync(p, w.Result, online: false);
    }

    private void Push(Project p)
    {
        var w = new PushWindow(p) { Owner = Window.GetWindow(this) };
        w.ShowDialog();
        if (w.Changed) _ = _service.AfterActionAsync(p, w.Result, online: true);
    }

    private void Rename(Project p)
    {
        var w = new AskWindow("Name - " + AppInfo.Name, new[] { ("Name in this list", p.Name) }, _ => null, "Only for this list: the folder and GitHub keep their names. Leave it empty for the folder's name.") { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() != true) return;
        _service.List.SetLabel(p, w.Values[0]);
        Fill();
    }

    private void Hide(Project p)
    {
        _service.List.SetHidden(p, !p.Hidden);
        if (Chosen == p) _list.SelectedItem = null;
        Fill();
        if (!p.Hidden) _ = _service.RefreshAsync();
    }

    // ------------------------------------------------------------------ the list

    private void OnService() => Dispatcher.BeginInvoke(() => { if (IsLoaded) Fill(); });

    private void OnRead(Project p) => Dispatcher.BeginInvoke(() =>
    {
        // Only this row changes while the check runs; the list is sorted again at its end, so nothing jumps.
        if (!IsLoaded) return;
        _progress.Value = _service.Progress;
        if (_rows.TryGetValue(p, out var row)) FillRow(row, p);
        FillTiles();
    });

    private void Fill()
    {
        bool on = IsOn, busy = _service.Busy;
        _actions.Children.Clear();
        foreach (var b in on ? new[] { _scan, _refresh, _menu } : new[] { _on }) _actions.Children.Add(b);
        _refresh.IsEnabled = _scan.IsEnabled = !busy;
        _progress.Value = _service.Progress;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        _tiles.Visibility = _tools.Visibility = _split.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { _details.Show(null); return; }

        var all = _service.List.Projects;
        if (!all.Any(p => p.Hidden)) _showHidden = false;
        FillTiles();
        _message.Text = _service.Message.Length > 0 ? _service.Message : _service.RefreshedAt is { } at ? "Checked with GitHub " + When(at).ToLowerInvariant() : "";

        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var order = all.Where(p => (!p.Hidden || _showHidden) && _filter.Match(p)
                                   && words.All(w => p.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || p.Path.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(Group).ThenBy(p => p.State?.Need ?? ProjectNeed.NotChecked).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var chosen = Chosen;
        _filling = true;
        try
        {
            _list.Items.Clear();
            var known = all.ToHashSet();
            foreach (var gone in _rows.Keys.Where(p => !known.Contains(p)).ToList()) _rows.Remove(gone);
            int group = -1;
            foreach (var p in order)
            {
                if (Group(p) != group)
                {
                    group = Group(p);
                    var name = group switch { 0 => "Needs work", 1 => "Safe", _ => "Hidden" };
                    _list.Items.Add(ProjectDetails.Heading($"{name} ({order.Count(x => Group(x) == group)})", first: _list.Items.Count == 0));
                }
                if (!_rows.TryGetValue(p, out var row)) row = _rows[p] = NewRow(p);
                FillRow(row, p);
                _list.Items.Add(row);
            }
            if (chosen != null && order.Contains(chosen)) _list.SelectedItem = _rows[chosen];
        }
        finally { _filling = false; }

        _none.Visibility = order.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _none.Text = busy && all.Count == 0 ? "Looking for your projects…" : all.Count == 0 ? "No projects yet. Press Check projects to look for them."
            : words.Length > 0 ? $"No project found for \"{_search.Text.Trim()}\"." : "No project here.";
        ShowDetails();

        static int Group(Project p) => p.Hidden ? 2 : p.State?.NeedsWork == true ? 0 : 1;
    }

    private void FillTiles()
    {
        var shown = _service.List.Projects.Where(p => !p.Hidden).ToList();
        _tiles.Children.Clear();
        foreach (var f in Filters)
        {
            int n = shown.Count(f.Match);
            if (!f.Always && n == 0 && _filter != f) continue;
            bool on = f == _filter;
            var color = f.Color is { } need && n > 0 ? Colors(need) : (Text: Ui.Text, Soft: Ui.Page, Dot: Ui.Muted);
            var inside = new StackPanel { MinWidth = 104 };
            inside.Children.Add(new TextBlock { Text = n.ToString(), FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = n == 0 ? Ui.Muted : color.Text });
            inside.Children.Add(new TextBlock { Text = f.Name, FontSize = 12, Foreground = n == 0 ? Ui.Muted : Ui.Text });
            var b = Ui.FlatButton(new Border { BorderThickness = new Thickness(1.5), BorderBrush = on ? Ui.Accent : Ui.Border, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 14, 9), Child = inside },
                n > 0 ? color.Soft : Brushes.White, Ui.HoverSoft, Ui.Text, 10, new Thickness(0), HorizontalAlignment.Stretch);
            b.Margin = new Thickness(0, 0, 10, 6);
            b.ToolTip = on && f != Filters[0] ? "Click again to show all" : null;
            b.Click += (_, _) => { _filter = on ? Filters[0] : f; Fill(); };
            _tiles.Children.Add(Named(b, $"{f.Name}: {n}"));
        }
    }

    private ListBoxItem NewRow(Project p)
    {
        var row = new ListBoxItem { Tag = p };
        row.ContextMenuOpening += (_, _) => row.ContextMenu = ProjectParts.Menu(RowMenu(p));
        row.ContextMenu = new ContextMenu(); // without one the event above doesn't come
        row.MouseDoubleClick += (_, _) => { if (VsCode != null) OpenCode(p); else OpenFolder(p); };
        return row;
    }

    private void FillRow(ListBoxItem row, Project p)
    {
        var g = new Grid { Opacity = p.Hidden ? 0.6 : 1, MinHeight = 44 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(5, GridUnitType.Star), new GridLength(6, GridUnitType.Star), new GridLength(104), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });

        var tile = Tile(p, 34);
        tile.Margin = new Thickness(0, 0, 12, 0);
        g.Children.Add(tile);

        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        name.Children.Add(Line(p.Name, Ui.Text, bold: true, size: 13.5));
        name.Children.Add(Line(p.Path, Ui.Muted, size: 11.5));
        Grid.SetColumn(name, 1);
        g.Children.Add(name);

        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var pills = new WrapPanel();
        foreach (var n in p.State?.Notes ?? new[] { new ProjectNote(ProjectNeed.NotChecked, "Not read yet") }) pills.Children.Add(Pill(n));
        middle.Children.Add(pills);
        if (p.State is { LastSubject: { } subject } s)
        {
            var last = Line($"{(s.LastDate is { } d ? When(d.LocalDateTime) + "  ·  " : "")}{subject}", Ui.Muted, size: 11.5);
            last.ToolTip = $"Last commit on {s.Branch}: {subject}";
            last.Margin = new Thickness(2, 2, 0, 0);
            middle.Children.Add(last);
        }
        Grid.SetColumn(middle, 2);
        g.Children.Add(middle);

        var quick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        quick.Children.Add(Icon(GlyphFolder, "Open the folder of " + p.Name, _ => OpenFolder(p)));
        if (VsCode != null) quick.Children.Add(Icon(GlyphCode, $"Open {p.Name} in VS Code", _ => OpenCode(p)));
        var web = Icon(GlyphWeb, $"Open {p.Name} on GitHub", _ => OpenWeb(p));
        if (p.State?.Web == null || p.State.Online == OnlineState.NotFound) web.Visibility = Visibility.Hidden; // keeps the icons in line
        quick.Children.Add(web);
        Grid.SetColumn(quick, 4);
        if (CanCommit(p) || CanPush(p))
        {
            bool commit = CanCommit(p);
            var act = Ui.FlatButton(Ui.IconLabel(commit ? GlyphCommit : GlyphPush, commit ? "Commit" : "Push", Ui.Accent, Ui.Text, 12), Brushes.White, Ui.AccentSoft, Ui.Text, 7, new Thickness(10, 5, 11, 5));
            (act.VerticalAlignment, act.Margin) = (VerticalAlignment.Center, new Thickness(8, 0, 0, 0));
            act.Click += (_, _) => { if (commit) Commit(p); else Push(p); };
            Named(act, (commit ? "Commit " : "Push ") + p.Name);
            var edge = new Border { BorderBrush = Ui.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Child = act };
            act.Margin = new Thickness(0);
            Grid.SetColumn(edge, 3);
            g.Children.Add(edge);
        }
        g.Children.Add(quick);
        row.Content = g;
        Named(row, $"{p.Name}: {string.Join(", ", p.State?.Notes.Select(n => n.Text) ?? new[] { "not read yet" })}");
    }

    // ------------------------------------------------------------------ the chosen project

    private bool? _beside;

    private void ShowDetails()
    {
        var p = IsOn ? Chosen : null;
        bool opens = p != null && _beside == null;
        _details.Show(p);
        Arrange();
        if (opens) Dispatcher.BeginInvoke(() => { if (_list.SelectedItem is { } row) _list.ScrollIntoView(row); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>The details stand beside the list, or under it in a narrow window.</summary>
    private void Arrange()
    {
        bool open = Chosen != null && IsOn;
        bool? beside = open ? _split.ActualWidth >= 980 : null;
        if (beside == _beside && _split.RowDefinitions.Count > 0) return;
        _beside = beside;
        _split.RowDefinitions.Clear();
        _split.ColumnDefinitions.Clear();
        _details.Visibility = _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _split.RowDefinitions.Add(new RowDefinition { MinHeight = 90 });
        _split.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 320 });
        foreach (var e in new UIElement[] { _details, _splitter }) { Grid.SetRow(e, 0); Grid.SetColumn(e, 0); }
        if (beside == true)
        {
            _split.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
            _split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 340 });
            foreach (var e in new UIElement[] { _details, _splitter }) Grid.SetColumn(e, 1);
            _details.BorderThickness = new Thickness(1, 1, 0, 0);
            (_splitter.Width, _splitter.Height, _splitter.HorizontalAlignment, _splitter.VerticalAlignment) = (6, double.NaN, HorizontalAlignment.Left, VerticalAlignment.Stretch);
        }
        else if (beside == false)
        {
            _split.RowDefinitions.Add(new RowDefinition { MinHeight = 200, Height = new GridLength(1.4, GridUnitType.Star) });
            foreach (var e in new UIElement[] { _details, _splitter }) Grid.SetRow(e, 1);
            _details.BorderThickness = new Thickness(0, 1, 0, 0);
            (_splitter.Width, _splitter.Height, _splitter.HorizontalAlignment, _splitter.VerticalAlignment) = (double.NaN, 6, HorizontalAlignment.Stretch, VerticalAlignment.Top);
        }
    }
}
