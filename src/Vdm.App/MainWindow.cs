using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Vdm.Core;

namespace Vdm.App;

/// <summary>The main window: downloads and tools on the left; the download list or one tool's page on the right.</summary>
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
    private readonly TextBlock _title = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, Text = "All downloads" };
    private readonly TextBlock _subtitle = new() { FontSize = 12.5, Foreground = Ui.Muted, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _speed = new() { Foreground = Ui.Accent, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 4, 0, 4) };
    private readonly FrameworkElement _empty;
    private string _searchText = "";
    private readonly ContentControl _toolHost = new() { Visibility = Visibility.Collapsed, Focusable = false };
    private readonly Dictionary<ListBoxItem, ToolInfo> _tools = new();
    private readonly DockPanel _downloads;
    private readonly List<(ListBoxItem Item, TextBlock Count, Func<DownloadItem, bool> Match, string Name)> _filterDefs = new();
    private Func<DownloadItem, bool> _filter = _ => true;
    private HwndSource? _hwndSource;

    private DownloadManager Manager => _host.Manager;

    public MainWindow(AppHost host)
    {
        _host = host;
        Ui.ApplyWindowDefaults(this);
        Title = AppInfo.FullName;
        Width = 1180;
        Height = 760;
        MinWidth = 900;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;
        TaskbarItemInfo = new TaskbarItemInfo();
        AllowDrop = true;

        _view = new ListCollectionView(_items) { Filter = o => o is DownloadItem d && _filter(d) && MatchesSearch(d) };
        _view.IsLiveFiltering = true;
        _view.LiveFilteringProperties.Add(nameof(DownloadItem.Status));
        _view.LiveFilteringProperties.Add(nameof(DownloadItem.Category));

        // Dark sidebar on the left; header, toolbar, list and status bar on the right.
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(228) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        _filters = BuildFilters();
        root.Children.Add(BuildSidebar(_filters));

        var main = _downloads = new DockPanel { Background = Brushes.White };
        Grid.SetColumn(main, 1);
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        main.Children.Add(header);
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        main.Children.Add(toolbar);

        var statusBar = new Border
        {
            Background = Ui.Page,
            BorderBrush = Ui.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 6, 20, 6),
        };
        var statusGrid = new Grid();
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition());
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _statusLeft = new TextBlock { Foreground = Ui.Muted, FontSize = 12 };
        _statusRight = new TextBlock { Foreground = Ui.Muted, FontSize = 12 };
        Grid.SetColumn(_statusRight, 1);
        statusGrid.Children.Add(_statusLeft);
        statusGrid.Children.Add(_statusRight);
        statusBar.Child = statusGrid;
        DockPanel.SetDock(statusBar, Dock.Bottom);
        main.Children.Add(statusBar);

        var listArea = new Grid();
        _grid = BuildGrid();
        _empty = BuildEmptyState();
        listArea.Children.Add(_grid);
        listArea.Children.Add(_empty);
        main.Children.Add(listArea);
        root.Children.Add(main);
        Grid.SetColumn(_toolHost, 1);
        root.Children.Add(_toolHost);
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

    private Border BuildSidebar(ListBox filters)
    {
        var dock = new DockPanel();

        var logo = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 18, 18, 16) };
        logo.Children.Add(new Image { Source = Ui.AppIcon, Width = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0) });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = AppInfo.Name, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        names.Children.Add(new TextBlock { Text = "Personal hub", FontSize = 11, Foreground = Ui.SideMuted });
        logo.Children.Add(names);
        DockPanel.SetDock(logo, Dock.Top);
        dock.Children.Add(logo);

        var add = Ui.FlatButton(Ui.IconLabel(Ui.GlyphAdd, "Add URL", Brushes.White, Brushes.White, 14), Ui.Accent, Ui.AccentHover,
            Brushes.White, 8, new Thickness(12, 9, 12, 9));
        add.Margin = new Thickness(14, 0, 14, 14);
        add.FontWeight = FontWeights.SemiBold;
        add.ToolTip = "Add a download (Ctrl+N)";
        AutomationProperties.SetName(add, "Add URL");
        add.Click += (_, _) => _host.ShowAddDialog(AppHost.ClipboardUrl(), null, null, null);
        DockPanel.SetDock(add, Dock.Top);
        dock.Children.Add(add);

        var bottom = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        bottom.Children.Add(new Border { Height = 1, Background = Ui.SideHover, Margin = new Thickness(14, 4, 14, 8) });
        Button Nav(string glyph, string label, Action action, string tip)
        {
            var b = Ui.FlatButton(Ui.IconLabel(glyph, label, Ui.SideMuted, Ui.SideText, 14), Brushes.Transparent, Ui.SideHover, Ui.SideText,
                6, new Thickness(12, 8, 12, 8), HorizontalAlignment.Left);
            b.Margin = new Thickness(10, 1, 10, 1);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.ToolTip = tip;
            AutomationProperties.SetName(b, label);
            b.Click += (_, _) => action();
            return b;
        }
        bottom.Children.Add(Nav(Ui.GlyphOrganize, "Organise files", _host.ShowOrganizer, "Sort the files of a folder into Video, Documents, Compressed…"));
        bottom.Children.Add(Nav(Ui.GlyphSettings, "Settings", _host.ShowSettings, "Settings"));
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        dock.Children.Add(filters);
        return new Border { Background = Ui.SideBg, Child = dock };
    }

    private Border BuildHeader()
    {
        var dock = new DockPanel { Margin = new Thickness(24, 18, 20, 8) };

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var pill = new Border { CornerRadius = new CornerRadius(14), Background = Ui.AccentSoft, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 12, 0), Child = _speed };
        right.Children.Add(pill);

        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition());
        searchGrid.Children.Add(new TextBlock { Text = Ui.GlyphSearch, FontFamily = Ui.IconFont, FontSize = 13, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var placeholder = new TextBlock { Text = "Search downloads", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(2, 0, 0, 0) };
        Grid.SetColumn(placeholder, 1);
        Grid.SetColumn(_search, 1);
        searchGrid.Children.Add(_search);
        searchGrid.Children.Add(placeholder);
        _search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchText = _search.Text.Trim();
            RefreshView();
        };
        right.Children.Add(new Border
        {
            Width = 260, CornerRadius = new CornerRadius(8), BorderBrush = Ui.Border, BorderThickness = new Thickness(1),
            Background = Brushes.White, Padding = new Thickness(10, 3, 10, 3), Child = searchGrid,
        });
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_title);
        left.Children.Add(_subtitle);
        dock.Children.Add(left);
        return new Border { Background = Brushes.White, Child = dock };
    }

    private Border BuildToolbar()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 18, 8) };
        panel.Children.Add(Ui.BarButton(Ui.GlyphPlay, "Resume", (_, _) => ForSelected(Manager.Resume)));
        panel.Children.Add(Ui.BarButton(Ui.GlyphPause, "Pause", (_, _) => ForSelected(Manager.Pause)));
        panel.Children.Add(Ui.BarButton(Ui.GlyphDelete, "Delete", (_, _) => DeleteSelected(), "Delete selected (Del)"));
        panel.Children.Add(Separator());
        panel.Children.Add(Ui.BarButton(Ui.GlyphPlay, "Resume all", (_, _) => Manager.ResumeAll()));
        panel.Children.Add(Ui.BarButton(Ui.GlyphPause, "Pause all", (_, _) => Manager.PauseAll()));
        panel.Children.Add(Ui.BarButton(Ui.GlyphClear, "Clear done", (_, _) => Manager.ClearCompleted(), "Remove finished downloads from the list (files stay)"));
        panel.Children.Add(Separator());
        panel.Children.Add(Ui.BarButton(Ui.GlyphOpen, "Open", (_, _) => OpenSelected()));
        panel.Children.Add(Ui.BarButton(Ui.GlyphFolder, "Folder", (_, _) => ShowSelectedInFolder()));
        panel.Children.Add(Ui.BarButton(Ui.GlyphInfo, "Details", (_, _) => ShowDetails()));
        return new Border
        {
            Background = Brushes.White,
            BorderBrush = Ui.Border,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
    }

    private static FrameworkElement BuildEmptyState()
    {
        var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(0, 30, 0, 0) };
        p.Children.Add(new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Background = Ui.AccentSoft, HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = Ui.GlyphDownload, FontFamily = Ui.IconFont, FontSize = 28, Foreground = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        p.Children.Add(new TextBlock { Text = "Nothing here yet", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 4) });
        p.Children.Add(new TextBlock
        {
            Text = "Click Add URL, copy a link, or drag one onto this window. Downloads caught in your browser appear here too.",
            Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 380,
        });
        return p;
    }

    private bool MatchesSearch(DownloadItem d) =>
        _searchText.Length == 0 ||
        d.FileName.Contains(_searchText, StringComparison.OrdinalIgnoreCase) ||
        d.Url.Contains(_searchText, StringComparison.OrdinalIgnoreCase);

    private void RefreshView()
    {
        _view.Refresh();
        UpdateEmpty();
    }

    private void UpdateEmpty()
    {
        _empty.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        int shown = _view.Count;
        _subtitle.Text = _searchText.Length > 0 ? $"{shown} found for \"{_searchText}\"" : $"{shown} download{(shown == 1 ? "" : "s")}";
    }

    private static FrameworkElement Separator() =>
        new Border { Width = 1, Background = Ui.Border, Margin = new Thickness(6, 8, 6, 8) };

    private ListBox BuildFilters()
    {
        var list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 0, 0, 4),
            Foreground = Ui.SideText,
            ItemContainerStyle = SidebarItemStyle(),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(list, false);
        list.Resources[typeof(ScrollBar)] = Ui.SlimScrollBars("#334155", "#475569");
        void Add(string glyph, string name, Func<DownloadItem, bool> match, Brush iconBrush, bool indent = false)
        {
            var row = new Grid { Margin = new Thickness(indent ? 12 : 0, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 14, Foreground = iconBrush, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = name, Foreground = Ui.SideText, VerticalAlignment = VerticalAlignment.Center };
            var count = new TextBlock { Foreground = Ui.SideMuted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(label, 1);
            Grid.SetColumn(count, 2);
            row.Children.Add(icon);
            row.Children.Add(label);
            row.Children.Add(count);
            var item = new ListBoxItem { Content = row };
            AutomationProperties.SetName(item, name);
            list.Items.Add(item);
            _filterDefs.Add((item, count, match, name));
        }
        void Heading(string text, double top)
        {
            var h = new ListBoxItem
            {
                Content = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.SideMuted },
                IsEnabled = false, Focusable = false, IsHitTestVisible = false, Margin = new Thickness(10, top, 10, 0),
            };
            AutomationProperties.SetName(h, text);
            list.Items.Add(h);
        }
        void AddTool(ToolInfo tool)
        {
            var row = new DockPanel();
            row.Children.Add(new TextBlock { Text = Ui.ToolGlyph(tool.Id), FontFamily = Ui.IconFont, FontSize = 14, Foreground = Ui.SideText, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            if (!tool.Ready)
            {
                var soon = new TextBlock { Text = "Soon", Foreground = Ui.SideMuted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(soon, Dock.Right);
                row.Children.Add(soon);
            }
            row.Children.Add(new TextBlock { Text = tool.Name, Foreground = Ui.SideText, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row };
            AutomationProperties.SetName(item, tool.Name);
            list.Items.Add(item);
            _tools[item] = tool;
        }
        Heading("Downloads", 0);
        Add(Ui.GlyphAll, "All downloads", _ => true, Ui.SideText);
        foreach (var c in Categories.All)
        {
            var cat = c;
            Add(Ui.CategoryGlyph(cat), cat, d => d.Category == cat, Ui.CategoryBrush(cat), indent: true);
        }
        Add(Ui.GlyphUnfinished, "Unfinished", d => d.Status != DownloadStatus.Completed, Ui.SideText);
        Add(Ui.GlyphFinished, "Finished", d => d.Status == DownloadStatus.Completed, Ui.SideText);
        Heading("Tools", 8);
        foreach (var t in ToolCatalog.All) AddTool(t);
        list.SelectedItem = _filterDefs[0].Item;
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem picked && _tools.TryGetValue(picked, out var tool))
            {
                _toolHost.Content = tool.Id switch { ToolCatalog.DevPad => new DevPadPage(_host), ToolCatalog.MouseKeyboard => new MousePage(_host), ToolCatalog.Projects => new ProjectsPage(_host), _ => new ToolPage(tool) };
                _toolHost.Visibility = Visibility.Visible;
                _downloads.Visibility = Visibility.Collapsed;
                return;
            }
            _toolHost.Visibility = Visibility.Collapsed;
            _toolHost.Content = null;
            _downloads.Visibility = Visibility.Visible;
            var def = _filterDefs.FirstOrDefault(f => f.Item == list.SelectedItem);
            _filter = def.Match ?? (_ => true);
            _title.Text = def.Name ?? "All downloads";
            RefreshView();
        };
        return list;
    }

    private static Style SidebarItemStyle()
    {
        var bd = new FrameworkElementFactory(typeof(Border), "bd");
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.PaddingProperty, new Thickness(10, 7, 10, 7));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        bd.AppendChild(cp);
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = bd };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, Ui.SideHover, "bd"));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, Ui.SideSelected, "bd"));
        template.Triggers.Add(over);
        template.Triggers.Add(selected);
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(10, 1, 10, 1)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        return style;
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
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = Ui.HoverSoft,
            RowHeight = 52,
            BorderThickness = new Thickness(0),
            Background = Brushes.White,
            RowBackground = Brushes.White,
            Padding = new Thickness(10, 0, 10, 0),
            EnableRowVirtualization = true,
        };
        grid.Columns.Add(new NameColumn { Header = "File name", Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 220, SortMemberPath = nameof(DownloadItem.FileName), CanUserSort = true });
        grid.Columns.Add(TextColumn("Size", nameof(DownloadItem.SizeText), 90, nameof(DownloadItem.TotalSize)));
        grid.Columns.Add(new ProgressColumn { Header = "Progress", Width = new DataGridLength(170), SortMemberPath = nameof(DownloadItem.Progress), CanUserSort = true });
        grid.Columns.Add(TextColumn("Speed", nameof(DownloadItem.SpeedText), 95, nameof(DownloadItem.Speed)));
        grid.Columns.Add(TextColumn("Time left", nameof(DownloadItem.TimeLeftText), 85, null));
        grid.Columns.Add(new StatusColumn { Header = "Status", Width = new DataGridLength(170), SortMemberPath = nameof(DownloadItem.Status), CanUserSort = true });
        grid.Columns.Add(TextColumn("Added", nameof(DownloadItem.AddedText), 130, nameof(DownloadItem.AddedAt)));

        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Ui.Muted));
        headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 10, 8, 8)));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Ui.Border));
        headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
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

        var rowStyle = new Style(typeof(DataGridRow));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Ui.Page));
        rowStyle.Triggers.Add(hover);
        grid.RowStyle = rowStyle;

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
        UpdateEmpty();
    }

    private void UpdateStatusBar(double totalSpeed)
    {
        int running = _items.Count(i => i.Status.IsActive());
        int queued = _items.Count(i => i.Status == DownloadStatus.Queued);
        _statusLeft.Text = running == 0 && queued == 0
            ? $"{_items.Count} downloads"
            : $"{running} downloading" + (queued > 0 ? $", {queued} waiting" : "") + (totalSpeed > 0 ? $"  ·  {Format.Speed(totalSpeed)}" : "");
        _speed.Text = totalSpeed > 0 ? "\u2193 " + Format.Speed(totalSpeed) : running > 0 ? "Connecting…" : "Idle";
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
