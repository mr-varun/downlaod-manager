using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Vdm.Core;

namespace Vdm.App;

/// <summary>
/// Live view of one download: link, size, speed, time left, and a bar showing each part filling in.
/// </summary>
internal sealed class DetailsWindow : Window
{
    private readonly AppHost _host;
    private readonly DownloadItem _item;
    private readonly DispatcherTimer _timer;
    private readonly Canvas _parts = new() { Height = 22, Background = Ui.SidebarBg, ClipToBounds = true };
    private readonly TextBlock _status = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _downloaded = Value();
    private readonly TextBlock _speed = Value();
    private readonly TextBlock _left = Value();
    private readonly TextBlock _resume = Value();
    private readonly TextBlock _connections = Value();
    private readonly TextBlock _where = Value();
    private readonly ProgressBar _bar = new() { Height = 10, Maximum = 100, Foreground = Ui.Success, Background = Ui.SidebarBg, BorderThickness = new Thickness(0) };
    private readonly Button _toggle;

    private static TextBlock Value() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };

    public DetailsWindow(AppHost host, DownloadItem item)
    {
        _host = host;
        _item = item;
        Ui.ApplyWindowDefaults(this);
        Title = item.FileName + " - " + AppInfo.Name;
        Width = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        panel.Children.Add(new TextBlock { Text = item.FileName, FontSize = 13, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(_status);
        _bar.Margin = new Thickness(0, 10, 0, 12);
        panel.Children.Add(_bar);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string label, UIElement value)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Foreground = Ui.Muted, Margin = new Thickness(0, 3, 8, 3) };
            Grid.SetRow(l, r);
            Grid.SetRow(value, r);
            Grid.SetColumn(value, 1);
            grid.Children.Add(l);
            grid.Children.Add(value);
        }
        var link = new TextBox { Text = item.Url, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
        Row("Link", link);
        Row("Downloaded", _downloaded);
        Row("Speed", _speed);
        Row("Time left", _left);
        Row("Resume", _resume);
        Row("Connections", _connections);
        Row("Saved to", _where);
        panel.Children.Add(grid);

        panel.Children.Add(new TextBlock { Text = "Parts", Foreground = Ui.Muted, Margin = new Thickness(0, 12, 0, 4) });
        panel.Children.Add(new Border { BorderBrush = Ui.Border, BorderThickness = new Thickness(1), Child = _parts });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        _toggle = Ui.DialogButton("Pause", primary: true);
        _toggle.Click += (_, _) => Toggle();
        var folder = Ui.DialogButton("Show in folder");
        folder.Click += (_, _) =>
        {
            try { WindowsIntegration.ShowInFolder(_item.FilePath, _item.TargetFolder ?? DownloadEngine.ResolveFolder(_item, _host.Settings)); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name); }
        };
        var close = Ui.DialogButton("Close");
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        buttons.Children.Add(folder);
        buttons.Children.Add(close);
        buttons.Children.Add(_toggle);
        panel.Children.Add(buttons);
        Content = panel;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        _parts.SizeChanged += (_, _) => DrawParts();
        Loaded += (_, _) => Refresh();
    }

    private void Toggle()
    {
        if (_item.Status.IsActive() || _item.Status == DownloadStatus.Queued) _host.Manager.Pause(_item);
        else if (_item.Status == DownloadStatus.Completed)
        {
            try { WindowsIntegration.OpenFile(_item.FilePath!); } catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name); }
        }
        else _host.Manager.Resume(_item);
        Refresh();
    }

    private void Refresh()
    {
        _status.Text = _item.StatusText;
        _status.Foreground = (Brush)StatusBrushConverter.Instance.Convert(_item.Status, typeof(Brush), null!, System.Globalization.CultureInfo.CurrentCulture);
        _bar.Value = _item.Progress;
        _downloaded.Text = _item.TotalSize > 0
            ? $"{Format.Bytes(Math.Min(_item.Downloaded, _item.TotalSize))} of {Format.Bytes(_item.TotalSize)}  ({_item.ProgressText})"
            : Format.Bytes(_item.Downloaded);
        _speed.Text = _item.Status.IsActive() ? Format.Speed(_item.Speed) : "-";
        _left.Text = _item.Status.IsActive() ? (_item.TimeLeftText is { Length: > 0 } t ? t : "Working it out…") : "-";
        _resume.Text = !_item.Probed ? "Not checked yet" : _item.SupportsRange ? "Yes, pausing keeps what's downloaded" : "No, pausing restarts from the beginning";
        int parts;
        lock (_item.SyncRoot) parts = _item.Segments.Count;
        _connections.Text = _item.Status.IsActive() ? $"{_item.ActiveConnections} active, {parts} parts" : $"{parts} parts";
        _where.Text = _item.FilePath ?? _item.TargetFolder ?? DownloadEngine.ResolveFolder(_item, _host.Settings);
        _toggle.Content = _item.Status switch
        {
            DownloadStatus.Completed => "Open",
            DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Queued => "Pause",
            _ => "Resume",
        };
        DrawParts();
    }

    private void DrawParts()
    {
        _parts.Children.Clear();
        double width = _parts.ActualWidth;
        if (width <= 0) return;
        if (_item.Status == DownloadStatus.Completed)
        {
            AddRect(0, width, Ui.Success);
            return;
        }
        long total = _item.TotalSize;
        Segment[] segments;
        lock (_item.SyncRoot) segments = _item.Segments.Select(s => s.Clone()).ToArray();
        if (total <= 0 || segments.Length == 0) return;
        foreach (var s in segments)
        {
            double x = s.Start * width / total;
            double done = Math.Min(s.Downloaded, s.Length < 0 ? s.Downloaded : s.Length) * width / total;
            AddRect(x, done, Ui.Accent);
            // part boundary
            var line = new Rectangle { Width = 1, Height = 22, Fill = Brushes.White };
            Canvas.SetLeft(line, x);
            _parts.Children.Add(line);
        }
    }

    private void AddRect(double x, double w, Brush fill)
    {
        if (w <= 0) return;
        var r = new Rectangle { Width = Math.Max(1, w), Height = 22, Fill = fill };
        Canvas.SetLeft(r, x);
        _parts.Children.Add(r);
    }
}
