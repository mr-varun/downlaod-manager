using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Vdm.Core;

namespace Vdm.App;

/// <summary>The main window: toolbar, category list on the left, download list, status bar.</summary>
internal sealed class MainWindow : Window
{
    private readonly AppHost _host;
    private readonly ObservableCollection<DownloadItem> _items = new();
    private readonly Dictionary<string, DownloadItem> _byId = new();
    private readonly ListCollectionView _view;
    private readonly DataGrid _grid;
    private readonly ListBox _filters;
    private readonly TextBlock _statusLeft;
    private readonly TextBlock _statusRight;
    private readonly List<(ListBoxItem Item, TextBlock Count, Func<DownloadItem, bool> Match, string Name)> _filterDefs = new();
    private Func<DownloadItem, bool> _filter = _ => true;
    private HwndSource? _hwndSource;

    private DownloadManager Manager => _host.Manager;

    public MainWindow(AppHost host)
    {
        _host = host;
        Ui.ApplyWindowDefaults(this);
        Title = AppInfo.FullName;
        Width = 1120;
        Height = 660;
        MinWidth = 760;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;
        TaskbarItemInfo = new TaskbarItemInfo();
        AllowDrop = true;

        _view = new ListCollectionView(_items) { Filter = o => o is DownloadItem d && _filter(d) };
        _view.IsLiveFiltering = true;
        _view.LiveFilteringProperties.Add(nameof(DownloadItem.Status));
        _view.LiveFilteringProperties.Add(nameof(DownloadItem.Category));

        var root = new DockPanel();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var statusBar = new Border
        {
            Background = Ui.ToolbarBg,
            BorderBrush = Ui.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 5, 12, 5),
        };
        var statusGrid = new Grid();
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition());
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _statusLeft = new TextBlock { Foreground = Ui.Muted };
        _statusRight = new TextBlock { Foreground = Ui.Muted };
        Grid.SetColumn(_statusRight, 1);
        statusGrid.Children.Add(_statusLeft);
        statusGrid.Children.Add(_statusRight);
        statusBar.Child = statusGrid;
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190), MinWidth = 140 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        _filters = BuildFilters();
        var sidebar = new Border { Background = Ui.SidebarBg, Child = _filters };
        body.Children.Add(sidebar);
        var splitter = new GridSplitter { Width = 1, Background = Ui.Border, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);
        _grid = BuildGrid();
        Grid.SetColumn(_grid, 2);
        body.Children.Add(_grid);
        root.Children.Add(body);
        Content = root;

        Manager.ItemAdded += item => Dispatcher.BeginInvoke(() => AddRow(item));
        Manager.ItemRemoved += item => Dispatcher.BeginInvoke(() => RemoveRow(item));

        Closing += OnClosing;
        SourceInitialized += (_, _) => HookClipboard();
        DragOver += OnDragOver;
        Drop += OnDrop;
        PreviewKeyDown += OnKeyDown;
        UpdateCounts();
        UpdateStatusBar(0);
    }

    // ------------------------------------------------------------------ layout

    private Border BuildToolbar()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };
        panel.Children.Add(Ui.ToolButton(Ui.GlyphAdd, "Add URL", (_, _) => _host.ShowAddDialog(AppHost.ClipboardUrl(), null, null, null), "Add a download (Ctrl+N)"));
        panel.Children.Add(Separator());
        panel.Children.Add(Ui.ToolButton(Ui.GlyphPlay, "Resume", (_, _) => ForSelected(Manager.Resume)));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphPause, "Pause", (_, _) => ForSelected(Manager.Pause)));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphDelete, "Delete", (_, _) => DeleteSelected(), "Delete selected (Del)"));
        panel.Children.Add(Separator());
        panel.Children.Add(Ui.ToolButton(Ui.GlyphPlay, "Resume all", (_, _) => Manager.ResumeAll()));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphPause, "Pause all", (_, _) => Manager.PauseAll()));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphClear, "Clear done", (_, _) => Manager.ClearCompleted(), "Remove finished downloads from the list (files stay)"));
        panel.Children.Add(Separator());
        panel.Children.Add(Ui.ToolButton(Ui.GlyphOpen, "Open", (_, _) => OpenSelected()));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphFolder, "Folder", (_, _) => ShowSelectedInFolder()));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphInfo, "Details", (_, _) => ShowDetails()));
        panel.Children.Add(Separator());
        panel.Children.Add(Ui.ToolButton(Ui.GlyphOrganize, "Organise", (_, _) => _host.ShowOrganizer(), "Sort the files of a folder into Video, Documents, Compressed…"));
        panel.Children.Add(Ui.ToolButton(Ui.GlyphSettings, "Settings", (_, _) => _host.ShowSettings()));
        return new Border
        {
            Background = Ui.ToolbarBg,
            BorderBrush = Ui.Border,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
    }

    private static FrameworkElement Separator() =>
        new Border { Width = 1, Background = Ui.Border, Margin = new Thickness(6, 8, 6, 8) };

    private ListBox BuildFilters()
    {
        var list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 8, 6, 8),
        };
        void Add(string glyph, string name, Func<DownloadItem, bool> match, bool indent = false)
        {
            var row = new Grid { Margin = new Thickness(indent ? 14 : 0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 14, Foreground = Ui.Accent, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            var count = new TextBlock { Foreground = Ui.Muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
            Grid.SetColumn(label, 1);
            Grid.SetColumn(count, 2);
            row.Children.Add(icon);
            row.Children.Add(label);
            row.Children.Add(count);
            var item = new ListBoxItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 2, 6, 2) };
            list.Items.Add(item);
            _filterDefs.Add((item, count, match, name));
        }
        Add(Ui.GlyphAll, "All downloads", _ => true);
        foreach (var c in Categories.All)
        {
            var cat = c;
            Add(Ui.CategoryGlyph(cat), cat, d => d.Category == cat, indent: true);
        }
        Add(Ui.GlyphUnfinished, "Unfinished", d => d.Status != DownloadStatus.Completed);
        Add(Ui.GlyphFinished, "Finished", d => d.Status == DownloadStatus.Completed);
        list.SelectedIndex = 0;
        list.SelectionChanged += (_, _) =>
        {
            var def = _filterDefs.FirstOrDefault(f => f.Item == list.SelectedItem);
            _filter = def.Match ?? (_ => true);
            _view.Refresh();
        };
        return list;
    }

    private DataGrid BuildGrid()
    {
        var grid = new DataGrid
        {
            ItemsSource = _view,
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            RowHeight = 30,
            BorderThickness = new Thickness(0),
            Background = Brushes.White,
            RowBackground = Brushes.White,
            AlternatingRowBackground = Ui.RowAlt,
            AlternationCount = 2,
            VerticalGridLinesBrush = Ui.Border,
            EnableRowVirtualization = true,
        };
        grid.Columns.Add(new NameColumn { Header = "File name", Width = new DataGridLength(2.4, DataGridLengthUnitType.Star), SortMemberPath = nameof(DownloadItem.FileName), CanUserSort = true });
        grid.Columns.Add(TextColumn("Size", nameof(DownloadItem.SizeText), 90, nameof(DownloadItem.TotalSize)));
        grid.Columns.Add(new ProgressColumn { Header = "Progress", Width = new DataGridLength(150), SortMemberPath = nameof(DownloadItem.Progress), CanUserSort = true });
        grid.Columns.Add(TextColumn("Speed", nameof(DownloadItem.SpeedText), 95, nameof(DownloadItem.Speed)));
        grid.Columns.Add(TextColumn("Time left", nameof(DownloadItem.TimeLeftText), 85, null));
        grid.Columns.Add(new StatusColumn { Header = "Status", Width = new DataGridLength(1.3, DataGridLengthUnitType.Star), SortMemberPath = nameof(DownloadItem.Status), CanUserSort = true });
        grid.Columns.Add(TextColumn("Resume", nameof(DownloadItem.ResumeText), 65, null));
        grid.Columns.Add(TextColumn("Added", nameof(DownloadItem.AddedText), 130, nameof(DownloadItem.AddedAt)));

        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, Ui.ToolbarBg));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Ui.Muted));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Ui.Border));
        headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        grid.ColumnHeaderStyle = headerStyle;

        var cellStyle = new Style(typeof(DataGridCell));
        cellStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        cellStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        var selected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, Ui.AccentSoft));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, Ui.Text));
        cellStyle.Triggers.Add(selected);
        grid.CellStyle = cellStyle;

        grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) is { Item: DownloadItem item }) DoubleClicked(item);
        };
        grid.ContextMenu = BuildContextMenu();
        return grid;
    }

    private static DataGridTextColumn TextColumn(string header, string path, double width, string? sortPath)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(6, 0, 4, 0)));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return new DataGridTextColumn
        {
            Header = header,
            Binding = Ui.Bind(path),
            Width = new DataGridLength(width),
            ElementStyle = style,
            SortMemberPath = sortPath ?? path,
            CanUserSort = sortPath != null,
        };
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, string? glyph = null)
        {
            var mi = new MenuItem { Header = header };
            if (glyph != null) mi.Icon = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 13, Foreground = Ui.Accent };
            mi.Click += (_, _) => action();
            return mi;
        }
        menu.Items.Add(Item("Open", OpenSelected, Ui.GlyphOpen));
        menu.Items.Add(Item("Show in folder", ShowSelectedInFolder, Ui.GlyphFolder));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Resume", () => ForSelected(Manager.Resume), Ui.GlyphPlay));
        menu.Items.Add(Item("Pause", () => ForSelected(Manager.Pause), Ui.GlyphPause));
        menu.Items.Add(Item("Download again", () => ForSelected(Manager.Restart), Ui.GlyphRefresh));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy link", CopyLink));
        menu.Items.Add(Item("Details…", ShowDetails, Ui.GlyphInfo));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete", DeleteSelected, Ui.GlyphDelete));
        return menu;
    }

    // ------------------------------------------------------------------ list sync

    private void AddRow(DownloadItem item)
    {
        if (_byId.ContainsKey(item.Id)) return;
        _byId[item.Id] = item;
        _items.Add(item);
        UpdateCounts();
    }

    private void RemoveRow(DownloadItem item)
    {
        if (!_byId.Remove(item.Id)) return;
        _items.Remove(item);
        UpdateCounts();
    }

    public void OnTick(double totalSpeed)
    {
        UpdateCounts();
        UpdateStatusBar(totalSpeed);
        UpdateTaskbar();
    }

    private void UpdateCounts()
    {
        var all = _items.ToList();
        foreach (var f in _filterDefs)
        {
            int n = all.Count(f.Match);
            f.Count.Text = n > 0 ? n.ToString() : "";
        }
    }

    private void UpdateStatusBar(double totalSpeed)
    {
        int running = _items.Count(i => i.Status.IsActive());
        int queued = _items.Count(i => i.Status == DownloadStatus.Queued);
        _statusLeft.Text = running == 0 && queued == 0
            ? $"{_items.Count} downloads"
            : $"{running} downloading" + (queued > 0 ? $", {queued} waiting" : "") + (totalSpeed > 0 ? $"  ·  {Format.Speed(totalSpeed)}" : "");
        var s = _host.Settings;
        _statusRight.Text = $"{s.ConnectionsPerDownload} parts per file  ·  {s.MaxConcurrentDownloads} at once" +
                            (s.SpeedLimitKBps > 0 ? $"  ·  limit {s.SpeedLimitKBps} KB/s" : "");
    }

    private void UpdateTaskbar()
    {
        if (TaskbarItemInfo == null) return;
        var active = _items.Where(i => i.Status.IsActive() && i.TotalSize > 0).ToList();
        if (active.Count == 0)
        {
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
            return;
        }
        long total = active.Sum(i => i.TotalSize);
        long done = active.Sum(i => Math.Min(i.Downloaded, i.TotalSize));
        TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
        TaskbarItemInfo.ProgressValue = total > 0 ? (double)done / total : 0;
    }

    // ------------------------------------------------------------------ actions

    private List<DownloadItem> Selected() => _grid.SelectedItems.OfType<DownloadItem>().ToList();

    private void ForSelected(Action<DownloadItem> action)
    {
        foreach (var i in Selected()) action(i);
    }

    private void DoubleClicked(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Completed) OpenItem(item);
        else ShowDetails(item);
    }

    private void OpenSelected()
    {
        var item = Selected().FirstOrDefault();
        if (item != null) OpenItem(item);
    }

    private void OpenItem(DownloadItem item)
    {
        if (item.Status != DownloadStatus.Completed || item.FilePath == null)
        {
            MessageBox.Show(this, "This download hasn't finished yet.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { WindowsIntegration.OpenFile(item.FilePath); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ShowSelectedInFolder()
    {
        var item = Selected().FirstOrDefault();
        if (item == null) return;
        try { WindowsIntegration.ShowInFolder(item.FilePath, item.TargetFolder ?? DownloadEngine.ResolveFolder(item, _host.Settings)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ShowDetails() => ShowDetails(Selected().FirstOrDefault());

    private void ShowDetails(DownloadItem? item)
    {
        if (item == null) return;
        new DetailsWindow(_host, item) { Owner = this }.Show();
    }

    private void CopyLink()
    {
        var links = string.Join(Environment.NewLine, Selected().Select(i => i.Url));
        if (links.Length == 0) return;
        _host.IgnoreClipboardText(links);
        try { Clipboard.SetText(links); } catch (System.Runtime.InteropServices.COMException) { }
    }

    private async void DeleteSelected()
    {
        var items = Selected();
        if (items.Count == 0) return;
        bool anyFinished = items.Any(i => i.Status == DownloadStatus.Completed);
        bool deleteFiles = false;
        if (anyFinished)
        {
            var r = MessageBox.Show(this,
                $"Remove {(items.Count == 1 ? "this download" : items.Count + " downloads")} from the list?\n\n" +
                "Yes: also delete the downloaded files from disk\nNo: remove from the list only, keep the files",
                AppInfo.Name, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (r == MessageBoxResult.Cancel) return;
            deleteFiles = r == MessageBoxResult.Yes;
        }
        else
        {
            var r = MessageBox.Show(this,
                $"Delete {(items.Count == 1 ? "this unfinished download" : items.Count + " unfinished downloads")}? The partly downloaded data will be removed.",
                AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
        }
        foreach (var i in items)
        {
            try { await Manager.RemoveAsync(i, deleteFiles); }
            catch (Exception ex) { WindowsIntegration.Log(ex, "Delete"); }
        }
    }

    // ------------------------------------------------------------------ window events

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_host.ShouldHideInsteadOfClose())
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!_host.IsExiting && !_host.ConfirmExit())
        {
            e.Cancel = true;
            return;
        }
        UnhookClipboard();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _host.OnMainWindowClosed();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _grid.IsKeyboardFocusWithin) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { _host.ShowAddDialog(AppHost.ClipboardUrl(), null, null, null); e.Handled = true; }
        else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && AppHost.ClipboardUrl() is { } url)
        {
            _host.ShowAddDialog(url, null, null, null);
            e.Handled = true;
        }
    }

    private static string? DroppedUrl(IDataObject data)
    {
        foreach (var format in new[] { "UniformResourceLocatorW", DataFormats.UnicodeText, DataFormats.Text })
        {
            try
            {
                if (!data.GetDataPresent(format)) continue;
                var value = data.GetData(format);
                string? text = value as string;
                if (value is System.IO.MemoryStream ms)
                    text = System.Text.Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0');
                text = text?.Trim().Split('\n')[0].Trim();
                if (AppHost.IsHttpUrl(text)) return text;
            }
            catch (Exception) { }
        }
        return null;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedUrl(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var url = DroppedUrl(e.Data);
        if (url != null) _host.ShowAddDialog(url, null, null, null);
    }

    // ------------------------------------------------------------------ clipboard hook

    /// <summary>Creates the window handle without showing it, so clipboard watching works from the tray.</summary>
    public void EnsureHandleForClipboard()
    {
        new WindowInteropHelper(this).EnsureHandle();
        HookClipboard();
    }

    private void HookClipboard()
    {
        if (_hwndSource != null) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        WindowsIntegration.AddClipboardFormatListener(handle);
    }

    private void UnhookClipboard()
    {
        if (_hwndSource == null) return;
        WindowsIntegration.RemoveClipboardFormatListener(_hwndSource.Handle);
        _hwndSource.RemoveHook(WndProc);
        _hwndSource = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowsIntegration.WM_CLIPBOARDUPDATE)
        {
            // Let the copying app finish before reading.
            Dispatcher.BeginInvoke(_host.OnClipboardChanged, System.Windows.Threading.DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current != null)
        {
            if (current is T t) return t;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}
