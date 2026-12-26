using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core.Projects;
using static Vdm.App.ProjectParts;

namespace Vdm.App;

/// <summary>The chosen project: its state, changed files and history.</summary>
internal sealed class ProjectDetails : Border
{
    private const int HistoryStep = 100;
    private readonly Action _close;
    private readonly Action<Button, Project> _more;
    private readonly Action<Project> _commit, _push;
    private CancellationTokenSource _reading = new();
    private Project? _shown;
    private string _key = "";
    private bool _history;

    public ProjectDetails(Action close, Action<Button, Project> more, Action<Project> commit, Action<Project> push)
    {
        (_close, _more, _commit, _push) = (close, more, commit, push);
        Background = Brushes.White;
        BorderBrush = Ui.Border;
    }

    /// <summary>What the details show. They are only filled again when it changes, so a refresh doesn't disturb reading.</summary>
    private static string KeyOf(Project p) => $"{p.Name} {p.Hidden} {p.State?.Web} {p.State?.Branch} {string.Join('|', p.State?.Notes.Select(n => n.Text) ?? Array.Empty<string>())} {p.State?.LastDate} {p.State?.LastSubject}";

    public void Stop() => _reading.Cancel();

    public void Show(Project? p)
    {
        if (p != null && p == _shown && KeyOf(p) == _key) return;
        if (p != null && p != _shown) _history = p.State is not { Changed: > 0 };
        (_shown, _key) = (p, p == null ? "" : KeyOf(p));
        Fill();
    }

    private void Fill()
    {
        _reading.Cancel();
        _reading = new CancellationTokenSource();
        if (_shown is not { } p) { Child = null; return; }
        var ct = _reading.Token;

        var head = new StackPanel { Margin = new Thickness(20, 14, 14, 0) };
        var title = new DockPanel();
        var corner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        corner.Children.Add(Icon(GlyphMore, "More", b => _more(b, p)));
        corner.Children.Add(Icon(GlyphClose, "Close", _ => _close()));
        DockPanel.SetDock(corner, Dock.Right);
        title.Children.Add(corner);
        var tile = Tile(p, 40);
        tile.Margin = new Thickness(0, 0, 12, 0);
        title.Children.Add(tile);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Line(p.Name, Ui.Text, bold: true, size: 16));
        names.Children.Add(Line(p.Path, Ui.Muted, size: 11.5));
        title.Children.Add(names);
        head.Children.Add(title);

        var pills = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var n in p.State?.Notes ?? Array.Empty<ProjectNote>()) pills.Children.Add(Pill(n));
        head.Children.Add(pills);
        if (Advice(p.State) is { } advice) head.Children.Add(Ui.Hint(advice));

        var open = new WrapPanel { Margin = new Thickness(-8, 8, 0, 0) };
        if (CanCommit(p)) open.Children.Add(Button("Commit…", () => _commit(p), primary: true, glyph: GlyphCommit));
        if (CanPush(p)) open.Children.Add(Button("Push…", () => _push(p), primary: !CanCommit(p), glyph: GlyphPush));
        open.Children.Add(Button("Folder", () => OpenFolder(p), glyph: GlyphFolder));
        if (VsCode != null) open.Children.Add(Button("VS Code", () => OpenCode(p), glyph: GlyphCode));
        if (p.State?.Web is { } web && p.State.Online != OnlineState.NotFound) open.Children.Add(Button("GitHub", () => OpenWeb(p), tip: web, glyph: GlyphWeb));
        head.Children.Add(open);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 6) };
        tabs.Children.Add(Tab(p.State is { Changed: > 0 } s ? $"Changed files ({s.Changed})" : "Changed files", !_history, () => { _history = false; Fill(); }));
        tabs.Children.Add(Tab("History", _history, () => { _history = true; Fill(); }));
        head.Children.Add(tabs);

        var body = new Grid { Margin = new Thickness(10, 0, 8, 8) };
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(body);
        Child = root;
        if (_history) FillHistory(body, p, ct);
        else _ = FillFilesAsync(body, "Changed files", t => ProjectReader.ChangedFilesAsync(p.Path, t), "Everything is committed.", ct);
    }

    /// <summary>What a state means, in plain words.</summary>
    private static string? Advice(ProjectState? s) => s?.Need switch
    {
        _ when s?.Online == OnlineState.NotFound => "The GitHub repository was deleted or renamed, or this PC's sign-in can't see it. The history may exist only on this PC.",
        _ when s?.Online == OnlineState.NoAddress => "This project was never put on GitHub, so it exists only on this PC.",
        _ when s?.Online == OnlineState.SignIn => "Git on this PC has no sign-in for this repository.",
        ProjectNeed.NotCommitted => "These changes are only on this PC, and not in the history yet.",
        ProjectNeed.NotPushed => "The commits are only on this PC until you push them.",
        ProjectNeed.NewerOnline => "Someone pushed from another PC. Pull before you go on working here.",
        _ => null,
    };

    private static async Task FillFilesAsync(Panel place, string name, Func<CancellationToken, Task<IReadOnlyList<FileChange>>> read, string none, CancellationToken ct)
    {
        place.Children.Clear();
        place.Children.Add(Empty("Reading…"));
        FrameworkElement result;
        try
        {
            var files = await Task.Run(() => read(ct), ct);
            if (files.Count == 0) result = Empty(none);
            else
            {
                var list = PlainList(name);
                foreach (var f in files.Take(1000))
                {
                    var row = new DockPanel();
                    var need = f.Kind switch { "New" => ProjectNeed.Clean, "Deleted" or "Conflict" => ProjectNeed.NotCommitted, _ => ProjectNeed.NewerOnline };
                    row.Children.Add(new TextBlock { Text = f.Kind, Width = 66, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Colors(need).Text, VerticalAlignment = VerticalAlignment.Center });
                    row.Children.Add(Line(f.Path, Ui.Text));
                    list.Items.Add(Named(new ListBoxItem { Content = row }, $"{f.Kind} {f.Path}"));
                }
                if (files.Count > 1000) list.Items.Add(new ListBoxItem { Content = Line($"and {files.Count - 1000} more files", Ui.Muted), IsEnabled = false });
                result = list;
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { result = Empty("Couldn't read it: " + e.Message); }
        if (ct.IsCancellationRequested) return;
        place.Children.Clear();
        place.Children.Add(result);
    }

    private static void FillHistory(Grid body, Project p, CancellationToken ct)
    {
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        var filesRow = new RowDefinition { Height = new GridLength(0) };
        body.RowDefinitions.Add(filesRow);
        var commits = PlainList("History");
        var files = new Grid();
        var below = new Border { BorderBrush = Ui.Border, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(0, 6, 0, 0), Child = files };
        Grid.SetRow(below, 1);
        body.Children.Add(commits);
        body.Children.Add(below);
        CancellationTokenSource? one = null;
        commits.SelectionChanged += (_, _) =>
        {
            if ((commits.SelectedItem as ListBoxItem)?.Tag is not CommitInfo c) return;
            one?.Cancel();
            one = CancellationTokenSource.CreateLinkedTokenSource(ct);
            filesRow.Height = new GridLength(2, GridUnitType.Star);
            _ = FillFilesAsync(files, "Files of the commit", t => ProjectReader.CommitFilesAsync(p.Path, c.Hash, t), "This commit changed no files.", one.Token);
        };
        int count = 0;
        string day = "";
        _ = MoreAsync();

        async Task MoreAsync()
        {
            IReadOnlyList<CommitInfo> next;
            try { next = await Task.Run(() => ProjectReader.HistoryAsync(p.Path, count, HistoryStep, ct), ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { commits.Items.Add(new ListBoxItem { Content = Empty("Couldn't read the history: " + e.Message), IsEnabled = false }); return; }
            if (ct.IsCancellationRequested) return;
            count += next.Count;
            foreach (var c in next)
            {
                var date = c.Date.LocalDateTime;
                var name = date.Date == DateTime.Today ? "Today" : date.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : date.ToString("dddd, d MMMM yyyy");
                if (name != day) commits.Items.Add(Heading(day = name, first: commits.Items.Count == 0));
                var row = new DockPanel();
                row.Children.Add(new TextBlock { Text = date.ToString("HH:mm"), Foreground = Ui.Muted, Width = 46, VerticalAlignment = VerticalAlignment.Center });
                if (!c.Pushed && p.State?.Online != OnlineState.NoAddress)
                {
                    var here = Pill(new ProjectNote(ProjectNeed.NotPushed, "Not pushed"));
                    here.Margin = new Thickness(8, 0, 0, 0);
                    DockPanel.SetDock(here, Dock.Right);
                    row.Children.Add(here);
                }
                row.Children.Add(Line(c.Subject, Ui.Text));
                commits.Items.Add(Named(new ListBoxItem { Content = row, Tag = c, ToolTip = $"{c.Subject}\n{c.Author}, {date:g}, {c.Short}" }, $"{c.Subject}, {When(date)}{(c.Pushed ? "" : ", not pushed")}"));
            }
            if (count == 0) commits.Items.Add(new ListBoxItem { Content = Empty("No commits yet."), IsEnabled = false });
            if (next.Count < HistoryStep) return;
            var more = Button("Show older commits", () => { });
            var item = new ListBoxItem { Content = more, Focusable = false };
            more.Click += (_, _) => { commits.Items.Remove(item); _ = MoreAsync(); };
            commits.Items.Add(item);
        }
    }

    public static ListBoxItem Heading(string text, bool first) => Named(new ListBoxItem
    {
        Content = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, Margin = new Thickness(0, first ? 0 : 8, 0, 0) },
        IsEnabled = false, Focusable = false, IsHitTestVisible = false,
    }, text);

    private static Button Tab(string text, bool on, Action action)
    {
        var b = Ui.FlatButton(text, on ? Ui.AccentSoft : Brushes.Transparent, on ? Ui.AccentSoft : Ui.HoverSoft, on ? Colors(ProjectNeed.NewerOnline).Text : Ui.Text, 8, new Thickness(12, 7, 12, 7));
        b.Click += (_, _) => action();
        return Named(b, text);
    }
}
