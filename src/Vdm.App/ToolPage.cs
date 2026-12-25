using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core;

namespace Vdm.App;

/// <summary>The page of a tool that isn't built yet: what it will do. Shown in place of the download list.</summary>
internal sealed class ToolPage : UserControl
{
    public ToolPage(ToolInfo tool)
    {
        AutomationProperties.SetName(this, tool.Name);
        var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 24), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };

        panel.Children.Add(Heading(tool));

        var list = new StackPanel();
        list.Children.Add(new TextBlock { Text = tool.Ready ? "What it does" : "What it will do", FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, Margin = new Thickness(0, 0, 0, 6) });
        foreach (var f in tool.Features)
        {
            var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            row.Children.Add(new TextBlock { Text = Ui.GlyphFinished, FontFamily = Ui.IconFont, FontSize = 13, Foreground = Ui.Success, Margin = new Thickness(0, 2, 10, 0) });
            row.Children.Add(new TextBlock { Text = f, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap });
            list.Children.Add(row);
        }
        panel.Children.Add(new Border
        {
            Background = Ui.Page, BorderBrush = Ui.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 12), Margin = new Thickness(0, 20, 0, 0), Child = list,
        });
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Background = Brushes.White;
    }

    /// <summary>Icon, name and one line about a tool, at the top of its page.</summary>
    public static FrameworkElement Heading(ToolInfo tool)
    {
        var head = new DockPanel();
        head.Children.Add(new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(13), Background = Ui.ToolBrush(tool.Id), Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock { Text = Ui.ToolGlyph(tool.Id), FontFamily = Ui.IconFont, FontSize = 24, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Text = tool.Name, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text });
        if (!tool.Ready)
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Background = Ui.AccentSoft, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(12, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "Coming soon", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Accent },
            });
        names.Children.Add(titleRow);
        names.Children.Add(new TextBlock { Text = tool.Summary, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(names);
        return head;
    }
}
