using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vdm.Core;
using Vdm.Core.Projects;
using static Vdm.App.ProjectParts;

namespace Vdm.App;

/// <summary>Commits the ticked files with a message, and pushes when asked.</summary>
internal sealed class CommitWindow : Window
{
    private readonly Project _project;
    private readonly bool _canPush;
    private readonly TextBox _message = new() { Padding = new Thickness(8, 6, 8, 6), Height = 66, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ListBox _files = PlainList("Files to commit");
    private readonly List<(CheckBox Box, FileChange File)> _boxes = new();
    private readonly CheckBox _all = new() { Content = "All files", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = Ui.Hint("");
    private readonly TextBox _output = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), FontSize = 12,
        Background = ProjectParts.Colors(ProjectNeed.NotCommitted).Soft, BorderThickness = new Thickness(0), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _commit = Ui.DialogButton("Commit"), _both = Ui.DialogButton("Commit and push", primary: true), _cancel = Ui.DialogButton("Cancel");
    private readonly CancellationTokenSource _stop = new();
    private bool _working, _setting;

    /// <summary>Something was committed or pushed, so the project must be read again.</summary>
    public bool Changed { get; private set; }
    public string Result { get; private set; } = "";

    public CommitWindow(Project project)
    {
        _project = project;
        _canPush = project.State is { Online: not (OnlineState.NoAddress or OnlineState.NotFound) };
        Ui.ApplyWindowDefaults(this);
        Title = "Commit - " + project.Name;
        (Width, Height, MinWidth, MinHeight) = (680, 620, 480, 420);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Named(_message, "What did you change?");
        Named(_output, "What git said");
        _both.Visibility = _canPush ? Visibility.Visible : Visibility.Collapsed;
        if (!_canPush) { _commit.IsDefault = true; }

        var bottom = new StackPanel();
        bottom.Children.Add(_hint);
        bottom.Children.Add(_output);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var b in new[] { _cancel, _commit, _both }) buttons.Children.Add(b);
        bottom.Children.Add(buttons);

        var top = new StackPanel();
        top.Children.Add(Ui.Label("What did you change?"));
        top.Children.Add(_message);
        _all.Margin = new Thickness(10, 14, 0, 6);
        top.Children.Add(_all);

        var root = new DockPanel { Margin = new Thickness(18, 6, 18, 16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new Border { BorderBrush = Ui.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = _files });
        Content = root;

        _all.Click += (_, _) => { bool on = _all.IsChecked == true; _setting = true; foreach (var (b, _) in _boxes) b.IsChecked = on; _setting = false; Count(); };
        _message.TextChanged += (_, _) => Count();
        _cancel.Click += (_, _) => Close();
        _commit.Click += (_, _) => _ = RunAsync(push: false);
        _both.Click += (_, _) => _ = RunAsync(push: true);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !_working) Close(); };
        Closing += (_, e) =>
        {
            // Ending git in the middle could leave its lock behind, so the window waits.
            if (_working) e.Cancel = true; else _stop.Cancel();
        };
        Loaded += (_, _) => { _message.Focus(); _ = LoadAsync(); };
        Count();
    }

    private async Task LoadAsync()
    {
        try
        {
            foreach (var f in await Task.Run(() => ProjectReader.ChangedFilesAsync(_project.Path, _stop.Token)))
            {
                var why = ProjectActions.WhyCareful(_project.Path, f);
                var box = new CheckBox { IsChecked = why == null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                box.IsEnabled = f.Kind != "Conflict";
                Named(box, f.Path);
                box.Checked += (_, _) => Count();
                box.Unchecked += (_, _) => Count();
                var row = new DockPanel();
                row.Children.Add(box);
                row.Children.Add(new TextBlock { Text = f.Kind, Width = 66, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ProjectParts.Colors(f.Kind switch { "New" => ProjectNeed.Clean, "Deleted" or "Conflict" => ProjectNeed.NotCommitted, _ => ProjectNeed.NewerOnline }).Text });
                if (why != null)
                {
                    var pill = Pill(new ProjectNote(ProjectNeed.NotPushed, why));
                    DockPanel.SetDock(pill, Dock.Right);
                    row.Children.Add(pill);
                }
                row.Children.Add(Line(f.Path, Ui.Text));
                _files.Items.Add(new ListBoxItem { Content = row, Focusable = false });
                _boxes.Add((box, f));
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { ShowOutput("Couldn't read the changes: " + e.Message); }
        Count();
    }

    private List<FileChange> Ticked => _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.File).ToList();

    private void Count()
    {
        if (_setting) return;
        int n = Ticked.Count;
        _all.IsChecked = n == 0 ? false : n == _boxes.Count ? true : null;
        _all.Content = $"{n} of {_boxes.Count} files ticked";
        int careful = _boxes.Count(b => ProjectActions.WhyCareful(_project.Path, b.File) != null);
        if (!_working) _hint.Text = careful > 0 ? $"{careful} file{(careful == 1 ? " has" : "s have")} a note and started without a tick. Tick {(careful == 1 ? "it" : "them")} only if you are sure." : "";
        _commit.IsEnabled = _both.IsEnabled = !_working && n > 0 && _message.Text.Trim().Length > 0;
        _cancel.IsEnabled = _message.IsEnabled = _files.IsEnabled = _all.IsEnabled = !_working;
    }

    private void ShowOutput(string text)
    {
        _output.Text = text;
        _output.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunAsync(bool push)
    {
        if (_working) return;
        var (files, message) = (Ticked, _message.Text);
        _working = true;
        ShowOutput("");
        Count();
        bool done = false;
        try
        {
            _hint.Text = "Committing. The project's own checks can take a moment…";
            var r = await Task.Run(() => ProjectActions.CommitAsync(_project.Path, files, message, CancellationToken.None));
            if (!r.Ok) { ShowOutput("Nothing was committed.\n\n" + r.Text); return; }
            Changed = true;
            Result = $"{_project.Name}: {r.Text}";
            if (push)
            {
                _hint.Text = "Committed. Pushing to GitHub…";
                var sent = await Task.Run(() => ProjectActions.PushAsync(_project.Path, CancellationToken.None));
                if (!sent.Ok)
                {
                    Result += " Not pushed.";
                    MessageBox.Show(this, "The commit is saved on this PC, but it was not pushed.\n\n" + sent.Text, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else Result += " " + sent.Text;
            }
            done = true;
        }
        catch (Exception e)
        {
            WindowsIntegration.Log(e, "Commit");
            ShowOutput(e.Message);
        }
        finally
        {
            _working = false;
            Count();
            if (done) Close();
        }
    }
}

/// <summary>Shows what a push sends, and sends it.</summary>
internal sealed class PushWindow : Window
{
    private bool _working;
    public string Result { get; private set; } = "";
    public bool Changed { get; private set; }

    public PushWindow(Project project)
    {
        Ui.ApplyWindowDefaults(this);
        Title = "Push - " + project.Name;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var title = Ui.Label("Reading the commits…");
        var list = PlainList("Commits to push");
        list.MaxHeight = 260;
        var hint = Ui.Hint($"To {project.State?.Web ?? "its remote"}, branch {project.State?.Branch}. If this project has a live website, a push can change it.");
        hint.Margin = new Thickness(0, 10, 0, 0);
        var output = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), FontSize = 12,
            Background = ProjectParts.Colors(ProjectNeed.NotCommitted).Soft, BorderThickness = new Thickness(0), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        Named(output, "What git said");
        var cancel = Ui.DialogButton("Cancel");
        cancel.IsCancel = true;
        var push = Ui.DialogButton("Push now", primary: true);
        push.IsEnabled = false;
        push.Click += async (_, _) =>
        {
            _working = true;
            push.IsEnabled = cancel.IsEnabled = false;
            output.Visibility = Visibility.Collapsed;
            title.Text = "Pushing to GitHub…";
            ActionResult r;
            try { r = await Task.Run(() => ProjectActions.PushAsync(project.Path, CancellationToken.None)); }
            catch (Exception e) { WindowsIntegration.Log(e, "Push"); r = new ActionResult(false, e.Message); }
            _working = false;
            Changed = true;
            if (r.Ok) { Result = $"{project.Name}: {r.Text}"; Close(); return; }
            title.Text = "Not pushed";
            output.Text = r.Text;
            output.Visibility = Visibility.Visible;
            push.IsEnabled = cancel.IsEnabled = true;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(push);
        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 16) };
        foreach (var e in new UIElement[] { title, list, hint, output, buttons }) panel.Children.Add(e);
        Content = panel;
        Closing += (_, e) => e.Cancel = _working;
        Loaded += async (_, _) =>
        {
            try
            {
                var commits = await Task.Run(() => ProjectActions.ToPushAsync(project.Path, CancellationToken.None));
                title.Text = commits.Count switch { 0 => "Nothing to push", 1 => "Push this commit?", _ => $"Push these {commits.Count} commits?" };
                foreach (var c in commits)
                {
                    var row = new DockPanel();
                    row.Children.Add(new TextBlock { Text = When(c.Date.LocalDateTime), Width = 92, Foreground = Ui.Muted });
                    row.Children.Add(Line(c.Subject, Ui.Text));
                    list.Items.Add(Named(new ListBoxItem { Content = row, Focusable = false }, c.Subject));
                }
                push.IsEnabled = commits.Count > 0;
            }
            catch (Exception e) { title.Text = "Couldn't read the commits"; output.Text = e.Message; output.Visibility = Visibility.Visible; }
        };
    }
}
