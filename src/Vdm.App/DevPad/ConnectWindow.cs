using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using Vdm.Core;

namespace Vdm.App;

/// <summary>Two QR codes: join the PC's Wi-Fi, then open the page. A phone can only be paired while this is open.</summary>
internal sealed class ConnectWindow : Window
{
    private readonly PhoneLink _link;
    private readonly Image _pageQr = new() { Width = 220, Height = 220 };
    private readonly TextBlock _code = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _address = Ui.Hint("");
    private readonly TextBlock _status = new() { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _ask = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private TaskCompletionSource<bool>? _answer;
    private string? _shownUrl;
    private bool _done;
    // A code stops working after a while: show a new one before that, as long as nobody is using it.
    private readonly System.Windows.Threading.DispatcherTimer _renew = new() { Interval = PhonePairing.CodeLife - TimeSpan.FromMinutes(1) };

    public ConnectWindow(PhoneLink link)
    {
        _link = link;
        Ui.ApplyWindowDefaults(this);
        Title = "Connect iPhone - " + AppInfo.Name;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;

        var wifiQr = new Image { Width = 220, Height = 220, Source = Qr($"WIFI:T:WPA;S:{link.Ssid};P:{link.Password};;") };
        AutomationProperties.SetName(wifiQr, "Wi-Fi code");
        AutomationProperties.SetName(_pageQr, "Page code");
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 20, 24, 8) };
        steps.Children.Add(Step("1. Join the Wi-Fi", "Scan with the iPhone camera and tap Join.", wifiQr,
            new TextBlock { Text = link.Ssid, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) },
            Center(Ui.Hint("Password: " + link.Password))));
        steps.Children.Add(new Border { Width = 1, Background = Ui.Border, Margin = new Thickness(22, 0, 22, 0) });
        steps.Children.Add(Step("2. Open Saathi on the iPhone", "After it has joined, scan this one.", _pageQr, _code, Center(_address)));

        var allow = Ui.DialogButton("Allow", primary: true);
        allow.IsDefault = false; // never by an Enter that was meant for something else
        allow.Click += (_, _) => Answer(true);
        var refuse = Ui.DialogButton("Don't allow");
        refuse.Click += (_, _) => Answer(false);
        _ask.Children.Add(refuse);
        _ask.Children.Add(allow);
        var foot = new DockPanel { Margin = new Thickness(24, 12, 24, 14), MinHeight = 32 };
        DockPanel.SetDock(_ask, Dock.Right);
        foot.Children.Add(_ask);
        foot.Children.Add(_status);

        var root = new StackPanel();
        root.Children.Add(steps);
        root.Children.Add(new Border { Background = Ui.Page, BorderBrush = Ui.Border, BorderThickness = new Thickness(0, 1, 0, 0), Child = foot });
        Content = root;

        link.Pairing.Approve = ApproveAsync;
        link.Pairing.Changed += OnPaired;
        link.Changed += OnLink;
        _renew.Tick += (_, _) => { if (!_done && _ask.Visibility != Visibility.Visible) NewCode(); };
        _renew.Start();
        Closed += (_, _) =>
        {
            _renew.Stop();
            link.Pairing.EndCode();
            link.Pairing.Approve = _ => Task.FromResult(false);
            link.Pairing.Changed -= OnPaired;
            link.Changed -= OnLink;
            _answer?.TrySetResult(false);
        };
        Refresh();
    }

    private static TextBlock Center(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; return t; }

    private static StackPanel Step(string title, string text, params UIElement[] parts)
    {
        var p = new StackPanel { Width = 250 };
        p.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text });
        p.Children.Add(new TextBlock { Text = text, Foreground = Ui.Muted, Margin = new Thickness(0, 2, 0, 10), TextWrapping = TextWrapping.Wrap });
        foreach (var e in parts) p.Children.Add(e);
        return p;
    }

    private static BitmapSource Qr(string text)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(new PngByteQRCode(data).GetGraphic(8));
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void OnLink() => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        if (!IsLoaded && _shownUrl != null) return;
        var url = _link.Url;
        if (url == _shownUrl) return;
        _shownUrl = url;
        if (url == null)
        {
            _pageQr.Source = null;
            _code.Text = "";
            _status.Text = "The Wi-Fi is not ready yet…";
            return;
        }
        NewCode();
        _status.Text = "Waiting for the iPhone. \"No internet\" on this Wi-Fi is normal.";
    }

    private void NewCode()
    {
        if (_shownUrl == null) return;
        var code = _link.Pairing.BeginCode();
        _pageQr.Source = Qr(_shownUrl + "#p=" + code);
        _code.Text = code;
        _address.Text = _shownUrl;
    }

    private Task<bool> ApproveAsync(string name) => Dispatcher.InvokeAsync(() =>
    {
        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _status.Text = $"{name} wants to connect. Is it yours?" + (_link.Pairing.HasPhone ? " It will replace the one connected before." : "");
        _status.Foreground = Ui.Text;
        _ask.Visibility = Visibility.Visible;
        Activate();
        return _answer.Task;
    }).Task.Unwrap();

    private void Answer(bool yes)
    {
        _ask.Visibility = Visibility.Collapsed;
        _status.Foreground = Ui.Muted;
        _answer?.TrySetResult(yes);
        if (yes) return;
        NewCode();
        _status.Text = "It was not allowed. Scan the new code to try again.";
    }

    private void OnPaired(string? hash, string? name) => Dispatcher.BeginInvoke(() =>
    {
        if (hash == null) return;
        _done = true;
        _status.Text = $"{name} is connected. You can close this window.";
        _status.Foreground = Ui.Success;
        _pageQr.Opacity = 0.25;
        _code.Text = "Done";
    });
}
