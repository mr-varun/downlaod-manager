using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Turns a phone tool on and off and shows the connection to the phone, at the top of the tool's page.</summary>
internal sealed class PhoneCard : Border
{
    private readonly AppHost _host;
    private readonly PhoneLink _link;
    private readonly ToolInfo _tool;
    private readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 10, Height = 10, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _state = new() { FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private LinkState _shown;

    public PhoneCard(AppHost host, ToolInfo tool)
    {
        (_host, _link, _tool) = (host, host.Link, tool);
        var card = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        card.Children.Add(_actions);
        card.Children.Add(_dot);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        words.Children.Add(_state);
        words.Children.Add(_detail);
        card.Children.Add(words);
        Background = Ui.Page;
        BorderBrush = Ui.Border;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(18, 14, 14, 14);
        Margin = new Thickness(0, 20, 0, 0);
        MinHeight = 66;
        Child = card;
        Loaded += (_, _) => { _link.Changed += OnLink; ShowState(); };
        Unloaded += (_, _) => _link.Changed -= OnLink;
    }

    private void OnLink() => Dispatcher.BeginInvoke(ShowState);

    private void ShowState()
    {
        var state = _host.Settings.IsToolOn(_tool.Id) ? _link.State : LinkState.Off;
        bool has = _link.Pairing.HasPhone;
        var name = _link.PhoneName ?? "iPhone";
        (_state.Text, _detail.Text, _dot.Fill) = state switch
        {
            LinkState.Off => (_tool.Name + " is off", "Turn it on to use it from your iPhone, over this PC's own Wi-Fi.", Ui.Muted),
            LinkState.NeedsPermission => ("One permission is missing", _link.Message, Ui.Warning),
            LinkState.Starting => ("Starting…", _link.Message, Ui.Warning),
            LinkState.Connected => (name + " is connected", "Wi-Fi " + _link.Ssid, Ui.Success),
            LinkState.Waiting when has => ("Waiting for your " + name, $"On the {name} join the Wi-Fi {_link.Ssid} and open Saathi.", Ui.Accent),
            LinkState.Waiting => ("Ready to connect", "Press Connect iPhone and scan the two codes.", Ui.Accent),
            _ => ("There is a problem", _link.Message + " Saathi tries again by itself.", Ui.Danger),
        };
        _shown = state;
        _actions.Children.Clear();
        void Button(string text, Action action, bool primary = false)
        {
            var b = primary
                ? Ui.FlatButton(text, Ui.Accent, Ui.AccentHover, Brushes.White, 8, new Thickness(14, 8, 14, 8))
                : Ui.FlatButton(text, Ui.HoverSoft, Ui.Border, Ui.Text, 8, new Thickness(14, 8, 14, 8));
            b.Margin = new Thickness(8, 0, 0, 0);
            AutomationProperties.SetName(b, text);
            b.Click += (_, _) => action();
            _actions.Children.Add(b);
        }
        if (state == LinkState.Off) { Button("Turn on", () => _host.SetTool(_tool.Id, true), primary: true); return; }
        if (state == LinkState.NeedsPermission) Button("Allow", Allow, primary: true);
        if (state == LinkState.Problem) Button("Try again", _link.Retry, primary: true);
        if (state is LinkState.Waiting or LinkState.Connected)
        {
            if (has) Button("Forget " + name, Forget);
            Button(has ? "Connect again" : "Connect iPhone", Connect, primary: !has);
        }
        Button("Turn off", () => _host.SetTool(_tool.Id, false));
    }

    private async void Allow()
    {
        if (await FirewallRule.AllowAsync()) _link.Retry();
        else if (_shown == LinkState.NeedsPermission) _detail.Text = "It was not allowed, so the iPhone can't connect. Press Allow and answer Yes.";
    }

    private void Connect() => new ConnectWindow(_link) { Owner = Window.GetWindow(this) }.ShowDialog();

    private void Forget()
    {
        if (MessageBox.Show(Window.GetWindow(this)!, "Forget this phone? It can't use Saathi's tools until you connect it again.", AppInfo.Name,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) _link.Forget();
    }
}
