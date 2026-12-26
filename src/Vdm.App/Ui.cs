using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Shared look: colours, icon font, small control builders.</summary>
internal static class Ui
{
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    public static readonly Brush Accent = Frozen(Color.FromRgb(0x25, 0x63, 0xEB));
    public static readonly Brush AccentSoft = Frozen(Color.FromRgb(0xE8, 0xF0, 0xFE));
    public static readonly Brush Success = Frozen(Color.FromRgb(0x16, 0xA3, 0x4A));
    public static readonly Brush Warning = Frozen(Color.FromRgb(0xD9, 0x77, 0x06));
    public static readonly Brush Danger = Frozen(Color.FromRgb(0xDC, 0x26, 0x26));
    public static readonly Brush Muted = Frozen(Color.FromRgb(0x6B, 0x72, 0x80));
    public static readonly Brush Text = Frozen(Color.FromRgb(0x11, 0x18, 0x27));
    public static readonly Brush ToolbarBg = Frozen(Color.FromRgb(0xF8, 0xFA, 0xFC));
    public static readonly Brush SidebarBg = Frozen(Color.FromRgb(0xF3, 0xF4, 0xF6));
    public static readonly Brush Border = Frozen(Color.FromRgb(0xE5, 0xE7, 0xEB));
    public static readonly Brush RowAlt = Frozen(Color.FromRgb(0xFA, 0xFB, 0xFC));
    public static readonly Brush AccentHover = Frozen(Color.FromRgb(0x1D, 0x4E, 0xD8));
    public static readonly Brush Page = Frozen(Color.FromRgb(0xF8, 0xFA, 0xFC));
    public static readonly Brush HoverSoft = Frozen(Color.FromRgb(0xF1, 0xF5, 0xF9));

    // Dark sidebar
    public static readonly Brush SideBg = Frozen(Color.FromRgb(0x0F, 0x17, 0x2A));
    public static readonly Brush SideHover = Frozen(Color.FromRgb(0x1E, 0x29, 0x3B));
    public static readonly Brush SideSelected = Frozen(Color.FromRgb(0x1E, 0x40, 0xAF));
    public static readonly Brush SideText = Frozen(Color.FromRgb(0xE2, 0xE8, 0xF0));
    public static readonly Brush SideMuted = Frozen(Color.FromRgb(0x94, 0xA3, 0xB8));

    public static Brush CategoryBrush(string category) => category switch
    {
        Categories.Compressed => CatCompressed,
        Categories.Documents => CatDocuments,
        Categories.Music => CatMusic,
        Categories.Programs => CatPrograms,
        Categories.Video => CatVideo,
        Categories.Images => CatImages,
        _ => CatOther,
    };
    private static readonly Brush CatCompressed = Frozen(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly Brush CatDocuments = Frozen(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly Brush CatMusic = Frozen(Color.FromRgb(0xDB, 0x27, 0x77));
    private static readonly Brush CatPrograms = Frozen(Color.FromRgb(0x7C, 0x3A, 0xED));
    private static readonly Brush CatVideo = Frozen(Color.FromRgb(0xDC, 0x26, 0x26));
    private static readonly Brush CatImages = Frozen(Color.FromRgb(0x05, 0x96, 0x69));
    private static readonly Brush CatOther = Frozen(Color.FromRgb(0x64, 0x74, 0x8B));

    // Segoe Fluent / MDL2 glyphs
    public const string GlyphAdd = "\uE710";
    public const string GlyphPlay = "\uE768";
    public const string GlyphPause = "\uE769";
    public const string GlyphDelete = "\uE74D";
    public const string GlyphOpen = "\uE8E5";
    public const string GlyphFolder = "\uE838";
    public const string GlyphSettings = "\uE713";
    public const string GlyphDownload = "\uE896";
    public const string GlyphRefresh = "\uE72C";
    public const string GlyphInfo = "\uE946";
    public const string GlyphClear = "\uE894";
    public const string GlyphAll = "\uE8FD";
    public const string GlyphZip = "\uF012";
    public const string GlyphDoc = "\uE8A5";
    public const string GlyphMusic = "\uE8D6";
    public const string GlyphApp = "\uE7AC";
    public const string GlyphVideo = "\uE714";
    public const string GlyphImage = "\uEB9F";
    public const string GlyphOther = "\uE7C3";
    public const string GlyphUnfinished = "\uE916";
    public const string GlyphFinished = "\uE73E";
    public const string GlyphOrganize = "\uE8CB";
    public const string GlyphSearch = "\uE721";

    public static string ToolGlyph(string id) => id switch
    {
        ToolCatalog.DevPad => "\uE71D",
        ToolCatalog.MouseKeyboard => "\uE765",
        ToolCatalog.Voice => "\uE720",
        ToolCatalog.Projects => "\uE943",
        _ => GlyphApp,
    };

    /// <summary>Tile colour of a tool, from the same set as the file categories.</summary>
    public static Brush ToolBrush(string id) => id switch
    {
        ToolCatalog.DevPad => CatPrograms,
        ToolCatalog.MouseKeyboard => CatImages,
        ToolCatalog.Voice => CatMusic,
        ToolCatalog.Projects => CatCompressed,
        _ => CatOther,
    };

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static string CategoryGlyph(string category) => category switch
    {
        Categories.Compressed => GlyphZip,
        Categories.Documents => GlyphDoc,
        Categories.Music => GlyphMusic,
        Categories.Programs => GlyphApp,
        Categories.Video => GlyphVideo,
        Categories.Images => GlyphImage,
        _ => GlyphOther,
    };

    private static ImageSource? _icon;

    public static ImageSource? AppIcon
    {
        get
        {
            if (_icon != null) return _icon;
            try
            {
                using var s = typeof(Ui).Assembly.GetManifestResourceStream("vdm.ico");
                if (s == null) return null;
                var ms = new MemoryStream();
                s.CopyTo(ms);
                ms.Position = 0;
                var decoder = new IconBitmapDecoder(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                BitmapFrame best = decoder.Frames[0];
                foreach (var f in decoder.Frames) if (f.PixelWidth > best.PixelWidth) best = f;
                best.Freeze();
                _icon = best;
            }
            catch (Exception) { _icon = null; }
            return _icon;
        }
    }

    public static System.Drawing.Icon TrayIcon()
    {
        using var s = typeof(Ui).Assembly.GetManifestResourceStream("vdm.ico");
        if (s == null) return System.Drawing.SystemIcons.Application;
        return new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
    }

    public static Button ToolButton(string glyph, string label, RoutedEventHandler onClick, string? tooltip = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = glyph, FontFamily = IconFont, FontSize = 20, Foreground = Accent,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 3)
        });
        panel.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center });
        var b = new Button
        {
            Content = panel,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(1, 0, 1, 0),
            MinWidth = 64,
            ToolTip = tooltip ?? label,
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
        };
        b.Click += onClick;
        return b;
    }

    /// <summary>A flat button with rounded corners and a hover colour (no Windows chrome).</summary>
    public static Button FlatButton(object content, Brush background, Brush hover, Brush foreground, double radius = 6,
        Thickness? padding = null, HorizontalAlignment align = HorizontalAlignment.Center)
    {
        var border = new FrameworkElementFactory(typeof(System.Windows.Controls.Border), "bd");
        border.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetBinding(System.Windows.Controls.Border.BackgroundProperty, new Binding(nameof(Control.Background)) { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(System.Windows.Controls.Border.PaddingProperty, new Binding(nameof(Control.Padding)) { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, align);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(System.Windows.Controls.Border.BackgroundProperty, hover, "bd"));
        template.Triggers.Add(over);
        var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
        template.Triggers.Add(off);
        return new Button
        {
            Template = template,
            Content = content,
            Background = background,
            Foreground = foreground,
            Padding = padding ?? new Thickness(10, 6, 10, 6),
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            HorizontalContentAlignment = align,
        };
    }

    /// <summary>Icon and label side by side, for flat buttons.</summary>
    public static StackPanel IconLabel(string glyph, string label, Brush iconBrush, Brush textBrush, double iconSize = 15)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        System.Windows.Automation.AutomationProperties.SetName(p, label);
        p.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = iconSize, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        p.Children.Add(new TextBlock { Text = label, Foreground = textBrush, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    /// <summary>Compact toolbar button: icon and label in one line, light hover.</summary>
    public static Button BarButton(string glyph, string label, RoutedEventHandler onClick, string? tooltip = null)
    {
        var b = FlatButton(IconLabel(glyph, label, Accent, Text, 14), Brushes.Transparent, HoverSoft, Text, 6, new Thickness(9, 6, 10, 6));
        b.ToolTip = tooltip ?? label;
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        b.Margin = new Thickness(0, 0, 2, 0);
        b.Click += onClick;
        return b;
    }

    public static Button DialogButton(string text, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            MinWidth = 96,
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = primary,
        };
        if (primary)
        {
            b.Background = Accent;
            b.Foreground = Brushes.White;
            b.BorderBrush = Accent;
            b.IsEnabledChanged += (_, _) => b.Foreground = b.IsEnabled ? Brushes.White : Muted; // white can't be read on the grey of a disabled button
        }
        return b;
    }

    public static TextBlock Label(string text, double top = 10) =>
        new() { Text = text, Margin = new Thickness(0, top, 0, 4), Foreground = Text, FontWeight = FontWeights.SemiBold };

    public static TextBlock Hint(string text) =>
        new() { Text = text, Margin = new Thickness(0, 2, 0, 0), Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };

    public static TextBlock SectionTitle(string text) =>
        new() { Text = text, Margin = new Thickness(0, 16, 0, 2), Foreground = Accent, FontSize = 14, FontWeight = FontWeights.SemiBold };

    /// <summary>
    /// Thin rounded scroll bars without arrows. A bar with nothing to scroll is not drawn.
    /// (Parsed from text: the parts of a Track can't be set by a code template.)
    /// </summary>
    public static Style SlimScrollBars(string thumb, string thumbHover) => (Style)System.Windows.Markup.XamlReader.Parse($$"""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
          <Style.Resources>
            <Style x:Key="Side" TargetType="RepeatButton">
              <Setter Property="Focusable" Value="False"/><Setter Property="IsTabStop" Value="False"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></Setter.Value></Setter>
            </Style>
            <Style x:Key="Slim" TargetType="Thumb">
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Thumb">
                <Border Background="Transparent"><Border x:Name="b" Background="{{thumb}}" CornerRadius="3" Margin="2"/></Border>
                <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="{{thumbHover}}"/></Trigger></ControlTemplate.Triggers>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
          </Style.Resources>
          <Setter Property="Width" Value="10"/><Setter Property="MinWidth" Value="10"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
            <Track x:Name="PART_Track" IsDirectionReversed="True">
              <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource Side}" Command="ScrollBar.PageUpCommand"/></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style="{StaticResource Slim}" MinHeight="30"/></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource Side}" Command="ScrollBar.PageDownCommand"/></Track.IncreaseRepeatButton>
            </Track>
          </ControlTemplate></Setter.Value></Setter>
          <Style.Triggers>
            <Trigger Property="Orientation" Value="Horizontal">
              <Setter Property="Width" Value="Auto"/><Setter Property="MinWidth" Value="0"/><Setter Property="Height" Value="10"/><Setter Property="MinHeight" Value="10"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
                <Track x:Name="PART_Track">
                  <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource Side}" Command="ScrollBar.PageLeftCommand"/></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style="{StaticResource Slim}" MinWidth="30"/></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource Side}" Command="ScrollBar.PageRightCommand"/></Track.IncreaseRepeatButton>
                </Track>
              </ControlTemplate></Setter.Value></Setter>
            </Trigger>
          </Style.Triggers>
        </Style>
        """);

    public static void ApplyWindowDefaults(Window w)
    {
        w.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = SlimScrollBars("#CBD5E1", "#94A3B8");
        w.FontFamily = TextFont;
        w.FontSize = 13;
        w.Icon = AppIcon;
        w.UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
    }

    public static Binding Bind(string path) => new(path) { Mode = BindingMode.OneWay };
}

/// <summary>A slim rounded progress bar coloured by state, with the percentage beside it.</summary>
internal sealed class ProgressColumn : DataGridColumn
{
    private static ControlTemplate? _barTemplate;

    private static ControlTemplate BarTemplate()
    {
        if (_barTemplate != null) return _barTemplate;
        var root = new FrameworkElementFactory(typeof(Grid));
        var track = new FrameworkElementFactory(typeof(Border), "PART_Track");
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        track.SetValue(Border.BackgroundProperty, Ui.Border);
        var indicator = new FrameworkElementFactory(typeof(Border), "PART_Indicator");
        indicator.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        indicator.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        indicator.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Foreground)) { RelativeSource = RelativeSource.TemplatedParent });
        root.AppendChild(track);
        root.AppendChild(indicator);
        return _barTemplate = new ControlTemplate(typeof(ProgressBar)) { VisualTree = root };
    }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var grid = new Grid { Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        var bar = new ProgressBar { Maximum = 100, Height = 6, Template = BarTemplate(), VerticalAlignment = VerticalAlignment.Center };
        bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, Ui.Bind(nameof(DownloadItem.Progress)));
        bar.SetBinding(Control.ForegroundProperty, new Binding(nameof(DownloadItem.Status)) { Mode = BindingMode.OneWay, Converter = StatusBrushConverter.Instance });
        var text = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Ui.Muted };
        text.SetBinding(TextBlock.TextProperty, Ui.Bind(nameof(DownloadItem.ProgressText)));
        Grid.SetColumn(text, 1);
        grid.Children.Add(bar);
        grid.Children.Add(text);
        return grid;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}

/// <summary>Coloured tile for the file type, the file name, and the site it comes from underneath.</summary>
internal sealed class NameColumn : DataGridColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var grid = new Grid { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var tile = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 10, 0) };
        tile.SetBinding(Border.BackgroundProperty, new Binding(nameof(DownloadItem.Category)) { Mode = BindingMode.OneWay, Converter = CategoryBrushConverter.Instance });
        var glyph = new TextBlock { FontFamily = Ui.IconFont, FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetBinding(TextBlock.TextProperty, new Binding(nameof(DownloadItem.Category)) { Mode = BindingMode.OneWay, Converter = CategoryGlyphConverter.Instance });
        tile.Child = glyph;
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text };
        name.SetBinding(TextBlock.TextProperty, Ui.Bind(nameof(DownloadItem.FileName)));
        name.SetBinding(FrameworkElement.ToolTipProperty, Ui.Bind(nameof(DownloadItem.FileName)));
        var host = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11.5, Foreground = Ui.Muted };
        host.SetBinding(TextBlock.TextProperty, new Binding(nameof(DownloadItem.Url)) { Mode = BindingMode.OneWay, Converter = UrlHostConverter.Instance });
        host.SetBinding(FrameworkElement.ToolTipProperty, Ui.Bind(nameof(DownloadItem.Url)));
        lines.Children.Add(name);
        lines.Children.Add(host);
        Grid.SetColumn(lines, 1);
        grid.Children.Add(tile);
        grid.Children.Add(lines);
        return grid;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}

/// <summary>Status with a coloured dot.</summary>
internal sealed class StatusColumn : DataGridColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var panel = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding(nameof(DownloadItem.Status)) { Mode = BindingMode.OneWay, Converter = StatusBrushConverter.Instance });
        var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Text };
        t.SetBinding(TextBlock.TextProperty, Ui.Bind(nameof(DownloadItem.StatusText)));
        t.SetBinding(FrameworkElement.ToolTipProperty, Ui.Bind(nameof(DownloadItem.StatusText)));
        panel.Children.Add(dot);
        panel.Children.Add(t);
        return panel;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}

internal sealed class CategoryBrushConverter : IValueConverter
{
    public static readonly CategoryBrushConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Ui.CategoryBrush(value as string ?? "");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal sealed class UrlHostConverter : IValueConverter
{
    public static readonly UrlHostConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Uri.TryCreate(value as string, UriKind.Absolute, out var u) ? u.Host : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal sealed class CategoryGlyphConverter : IValueConverter
{
    public static readonly CategoryGlyphConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Ui.CategoryGlyph(value as string ?? "");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal sealed class StatusBrushConverter : IValueConverter
{
    public static readonly StatusBrushConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        DownloadStatus.Completed => Ui.Success,
        DownloadStatus.Failed => Ui.Danger,
        DownloadStatus.Downloading or DownloadStatus.Connecting => Ui.Accent,
        DownloadStatus.Paused or DownloadStatus.Cancelled => Ui.Warning,
        _ => Ui.Muted,
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
