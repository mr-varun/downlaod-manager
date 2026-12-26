using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core;
using Vdm.Core.Projects;

namespace Vdm.App;

/// <summary>The small pieces the project list and the details are made of.</summary>
internal static class ProjectParts
{
    public const string GlyphFolder = "\uE8B7", GlyphCode = "\uE943", GlyphWeb = "\uE774", GlyphMore = "\uE712", GlyphBranch = "\uE8AD", GlyphClose = "\uE711", GlyphRefresh = "\uE72C", GlyphCommit = "\uE74E", GlyphPush = "\uE898";

    public static bool CanCommit(Project p) => p.State is { Error: null, Changed: > 0 };
    public static bool CanPush(Project p) => p.State is { Error: null, Unpushed: > 0, Online: not (OnlineState.NoAddress or OnlineState.NotFound) };

    private static Brush Color(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>Text, soft background and dot of a state. The text colours are dark enough to read on their background.</summary>
    private static readonly (Brush Text, Brush Soft, Brush Dot)
        Red = (Color("#B91C1C"), Color("#FEECEC"), Ui.Danger), Amber = (Color("#92400E"), Color("#FEF3C7"), Ui.Warning),
        Purple = (Color("#6D28D9"), Color("#F3E8FF"), Color("#7C3AED")), Blue = (Color("#1D4ED8"), Ui.AccentSoft, Ui.Accent),
        Green = (Color("#166534"), Color("#E7F7ED"), Ui.Success), Grey = (Color("#4B5563"), Ui.HoverSoft, Color("#94A3B8"));

    public static (Brush Text, Brush Soft, Brush Dot) Colors(ProjectNeed need) => need switch
    {
        ProjectNeed.Problem or ProjectNeed.NotCommitted => Red,
        ProjectNeed.NotPushed => Amber,
        ProjectNeed.NoOnlineCopy => Purple,
        ProjectNeed.NewerOnline => Blue,
        ProjectNeed.Clean => Green,
        _ => Grey,
    };

    public static FrameworkElement Pill(ProjectNote n)
    {
        var (text, soft, dot) = Colors(n.Need);
        // A DockPanel lets a long text shrink; in a list one label that can't shrink makes every row too wide.
        var row = new DockPanel();
        row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = dot, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = n.Text, Foreground = text, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        return new Border { ToolTip = n.Text, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(11), Background = soft, Padding = new Thickness(9, 3, 10, 3), Margin = new Thickness(0, 2, 6, 2), Child = row };
    }

    /// <summary>A coloured tile with the language of the project.</summary>
    public static FrameworkElement Tile(Project p, double size)
    {
        var language = p.State?.Language;
        var back = Color(language switch
        {
            "C#" => "#6D28D9", "PHP" => "#4F5B93", "JS" or "TS" => "#A16207", "PY" => "#1D6FA5", "Java" or "KT" => "#C2410C", "VB" => "#0E7490",
            "PS" => "#1E40AF", "WEB" => "#BE185D", "C" or "C++" => "#0F766E", _ => "#64748B",
        });
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 4), Background = back, VerticalAlignment = VerticalAlignment.Center,
            Child = language == null
                ? new TextBlock { Text = GlyphFolder, FontFamily = Ui.IconFont, FontSize = size * 0.42, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new TextBlock { Text = language, FontSize = language.Length > 2 ? size * 0.3 : size * 0.36, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    public static string When(DateTime t) =>
        t.Date == DateTime.Today ? "Today " + t.ToString("HH:mm") : t.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : t.ToString(t.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy");

    public static TextBlock Line(string text, Brush brush, bool bold = false, double size = 13) => new()
    {
        Text = text, Foreground = brush, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = text.Length > 0 ? text : null,
    };

    public static TextBlock Empty(string text) => new() { Text = text, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8, 10, 8), VerticalAlignment = VerticalAlignment.Top };

    public static T Named<T>(T item, string name) where T : DependencyObject { AutomationProperties.SetName(item, name); return item; }

    public static Button Button(string text, Action action, bool primary = false, string? tip = null, string? glyph = null)
    {
        object content = glyph == null ? text : Ui.IconLabel(glyph, text, primary ? Brushes.White : Ui.Accent, primary ? Brushes.White : Ui.Text, 13);
        var b = primary
            ? Ui.FlatButton(content, Ui.Accent, Ui.AccentHover, Brushes.White, 8, new Thickness(14, 8, 14, 8))
            : Ui.FlatButton(content, Ui.HoverSoft, Ui.Border, Ui.Text, 8, new Thickness(12, 8, 12, 8));
        b.Margin = new Thickness(8, 0, 0, 0);
        b.ToolTip = tip;
        b.Click += (_, _) => action();
        return Named(b, text);
    }

    /// <summary>A small button with only an icon.</summary>
    public static Button Icon(string glyph, string name, Action<Button> action)
    {
        var b = Ui.FlatButton(new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 14, Foreground = Ui.Muted }, Brushes.Transparent, Ui.Border, Ui.Muted, 7, new Thickness(8, 7, 8, 7));
        b.ToolTip = name;
        b.VerticalAlignment = VerticalAlignment.Center;
        b.Click += (_, e) => { e.Handled = true; action(b); };
        return Named(b, name);
    }

    public static ListBox PlainList(string name)
    {
        var bd = new FrameworkElementFactory(typeof(Border), "bd");
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.PaddingProperty, new Thickness(10, 6, 10, 6));
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = bd };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, Ui.HoverSoft, "bd"));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, Ui.AccentSoft, "bd"));
        template.Triggers.Add(over);
        template.Triggers.Add(selected);
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, ItemContainerStyle = style, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        return Named(list, name);
    }

    public static ContextMenu Menu(IEnumerable<(string Text, Action Action)> items)
    {
        var menu = new ContextMenu();
        foreach (var (text, action) in items)
        {
            if (text == "-") { menu.Items.Add(new Separator()); continue; }
            var m = new MenuItem { Header = text.Replace("_", "__") };
            m.Click += (_, _) => action();
            menu.Items.Add(m);
        }
        return menu;
    }

    public static void OpenMenu(FrameworkElement at, IEnumerable<(string, Action)> items)
    {
        var menu = Menu(items);
        (menu.PlacementTarget, menu.Placement) = (at, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ opening a project elsewhere

    public static readonly string? VsCode = new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFiles }
        .Select(f => Path.Combine(Environment.GetFolderPath(f), f == Environment.SpecialFolder.LocalApplicationData ? "Programs" : "", "Microsoft VS Code", "Code.exe")).FirstOrDefault(File.Exists);

    public static void OpenFolder(Project p) => Try(() => WindowsIntegration.ShowInFolder(null, p.Path));
    public static void OpenCode(Project p) => Try(() => Process.Start(new ProcessStartInfo(VsCode!) { ArgumentList = { p.Path }, UseShellExecute = false })?.Dispose());
    public static void OpenWeb(Project p) { if (p.State?.Web is { } web) Try(() => WindowsIntegration.OpenUrl(web)); }

    private static void Try(Action open)
    {
        try { open(); }
        catch (Exception e) { MessageBox.Show("Couldn't open it: " + e.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
