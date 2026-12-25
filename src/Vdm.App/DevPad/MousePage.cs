using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core;

namespace Vdm.App;

/// <summary>The Mouse + keyboard page: turn it on, connect the iPhone, and what the fingers do.</summary>
internal sealed class MousePage : UserControl
{
    private static readonly (string Do, string Result)[] Moves =
    {
        ("Slide one finger", "Moves the pointer"),
        ("Tap", "Click. Tap twice for a double click"),
        ("Tap, then slide at once", "Drags, or selects text"),
        ("Tap with two fingers", "Right-click"),
        ("Slide two fingers", "Scrolls, also sideways"),
        ("Pinch", "Zooms"),
        ("Tap with three fingers", "Middle click"),
        ("Three fingers up / down", "All open windows / the desktop"),
        ("Three fingers left / right", "Next or previous desktop"),
        ("Ctrl, Alt, Shift, Win", "Tap: held for the next key or click. Double tap: held until you tap again"),
    };

    public MousePage(AppHost host)
    {
        AutomationProperties.SetName(this, "Mouse + keyboard");
        Background = Brushes.White;
        var tool = ToolCatalog.All.First(t => t.Id == ToolCatalog.MouseKeyboard);
        var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 24) };
        panel.Children.Add(ToolPage.Heading(tool));
        panel.Children.Add(new PhoneCard(host, tool));

        var list = new Grid { Margin = new Thickness(0, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        list.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (what, result) in Moves)
        {
            int row = list.RowDefinitions.Count;
            list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var a = new TextBlock { Text = what, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, Margin = new Thickness(0, 5, 26, 5) };
            var b = new TextBlock { Text = result, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) };
            Grid.SetRow(a, row);
            Grid.SetRow(b, row);
            Grid.SetColumn(b, 1);
            list.Children.Add(a);
            list.Children.Add(b);
        }
        panel.Children.Add(list);
        var hint = Ui.Hint("Windows blocks this in programs that run as administrator and on the lock screen. While it is on, your connected iPhone can do on this PC what a real mouse and keyboard can.");
        hint.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(hint);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }
}
