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
        }
        return b;
    }

    public static TextBlock Label(string text, double top = 10) =>
        new() { Text = text, Margin = new Thickness(0, top, 0, 4), Foreground = Text, FontWeight = FontWeights.SemiBold };

    public static TextBlock Hint(string text) =>
        new() { Text = text, Margin = new Thickness(0, 2, 0, 0), Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };

    public static TextBlock SectionTitle(string text) =>
        new() { Text = text, Margin = new Thickness(0, 16, 0, 2), Foreground = Accent, FontSize = 14, FontWeight = FontWeights.SemiBold };

    public static void ApplyWindowDefaults(Window w)
    {
        w.FontFamily = TextFont;
        w.FontSize = 13;
        w.Icon = AppIcon;
        w.UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
    }

    public static Binding Bind(string path) => new(path) { Mode = BindingMode.OneWay };
}

/// <summary>A list column that shows a progress bar with the percentage on top.</summary>
internal sealed class ProgressColumn : DataGridColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var grid = new Grid { Margin = new Thickness(4, 4, 4, 4) };
        var bar = new ProgressBar { Maximum = 100, Height = 16, Foreground = Ui.Success, Background = Ui.SidebarBg, BorderThickness = new Thickness(0) };
        bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, Ui.Bind(nameof(DownloadItem.Progress)));
        var text = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Ui.Text };
        text.SetBinding(TextBlock.TextProperty, Ui.Bind(nameof(DownloadItem.ProgressText)));
        grid.Children.Add(bar);
        grid.Children.Add(text);
        return grid;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}

/// <summary>File name with a small icon for its category.</summary>
internal sealed class NameColumn : DataGridColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        var icon = new TextBlock { FontFamily = Ui.IconFont, FontSize = 14, Foreground = Ui.Accent, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetBinding(TextBlock.TextProperty, new Binding(nameof(DownloadItem.Category)) { Mode = BindingMode.OneWay, Converter = CategoryGlyphConverter.Instance });
        var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetBinding(TextBlock.TextProperty, Ui.Bind(nameof(DownloadItem.FileName)));
        name.SetBinding(FrameworkElement.ToolTipProperty, Ui.Bind(nameof(DownloadItem.Url)));
        panel.Children.Add(icon);
        panel.Children.Add(name);
        return panel;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}

/// <summary>Status text coloured by state.</summary>
internal sealed class StatusColumn : DataGridColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetBinding(TextBlock.TextProperty, Ui.Bind(nameof(DownloadItem.StatusText)));
        t.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(DownloadItem.Status)) { Mode = BindingMode.OneWay, Converter = StatusBrushConverter.Instance });
        t.SetBinding(FrameworkElement.ToolTipProperty, Ui.Bind(nameof(DownloadItem.StatusText)));
        return t;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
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
