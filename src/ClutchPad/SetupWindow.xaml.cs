using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClutchPad.Core;
using ClutchPad.Discord;
using ClutchPad.Server;
using QRCoder;

namespace ClutchPad;

/// <summary>The only window: one card for each thing to set up, each with its state.</summary>
public partial class SetupWindow : Window
{
    private const int UseDarkTitleBar = 20;
    private readonly App _app = App.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _pairing;
    private bool _discordOpen;
    private bool _busy;

    public SetupWindow()
    {
        InitializeComponent();
        AutostartBox.IsChecked = Autostart.Enabled;
        DemoBox.IsChecked = _app.DemoRunning;
        RedirectText.Text = DiscordVoice.RedirectAddress;
        AboutText.Text = $"Clutch Pad {GetType().Assembly.GetName().Version?.ToString(3)}. Free and open source.";

        _timer.Tick += (_, _) => Refresh();
        _app.Server.ClientsChanged += OnClientsChanged;
        Closed += (_, _) =>
        {
            _timer.Stop();
            _app.Server.ClientsChanged -= OnClientsChanged;
            _app.Pairing.EndCode();
        };
        Loaded += (_, _) =>
        {
            if (_app.Pairing.DeviceCount == 0)
            {
                ShowCode();
            }

            Refresh();
            _timer.Start();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int dark = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, UseDarkTitleBar, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private static Visibility If(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnClientsChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_app.Server.ConnectedTablets > 0)
        {
            _pairing = false; // the new tablet is in, so the code is not needed any more
        }

        Refresh();
    });

    private void Refresh()
    {
        RefreshTablet();
        RefreshGame();
        RefreshDiscord();
    }

    private void Mark(Ellipse dot, string color) => dot.Fill = (Brush)FindResource(color);

    // ---------- Tablet ----------

    private void RefreshTablet()
    {
        int connected = _app.Server.ConnectedTablets;
        bool open = _app.Server.OpenToNetwork;
        bool paired = _app.Pairing.DeviceCount > 0;
        Mark(TabletDot, _app.ServerProblem != null ? "Bad" : connected > 0 ? "Good" : "Wait");
        TabletText.Text = true switch
        {
            _ when _app.ServerProblem != null => _app.ServerProblem,
            _ when !open => "Your tablet reaches this PC over your own Wi-Fi. Windows asks once for permission. "
                + "Only devices in your network get in.",
            _ when connected == 1 => "One tablet is connected.",
            _ when connected > 1 => $"{connected} tablets are connected.",
            _ when paired => "Your tablet is paired. Open Clutch Pad on it.",
            _ => "The tablet has to be on the same network as this PC.",
        };
        AllowButton.Visibility = If(!open && _app.ServerProblem == null);
        PairPanel.Visibility = If(open && _pairing);
        PairedPanel.Visibility = If(open && !_pairing);
    }

    private void ShowCode()
    {
        string code = _app.Pairing.NewCode();
        string address = $"http://{LocalNetwork.Address()}:{_app.Server.Port}";
        AddressText.Text = address;
        CodeText.Text = $"{code[..3]} {code[3..]}";
        using var data = QRCodeGenerator.GenerateQrCode($"{address}/?c={code}", QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8, drawQuietZones: false);
        QrImage.Source = BitmapFrame.Create(
            new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        _pairing = true;
    }

    private async void OnAllow(object sender, RoutedEventArgs e)
    {
        AllowButton.IsEnabled = false;
        if (await LocalNetwork.OpenFirewall(_app.Server.Port))
        {
            await _app.StartServer();
            ShowCode();
        }

        AllowButton.IsEnabled = true;
        Refresh();
    }

    private void OnNewCode(object sender, RoutedEventArgs e) => ShowCode();

    private void OnConnectAnother(object sender, RoutedEventArgs e)
    {
        ShowCode();
        Refresh();
    }

    private void OnForgetTablets(object sender, RoutedEventArgs e)
    {
        _app.Pairing.ForgetAll();
        _app.Server.DisconnectAll();
        ShowCode();
        Refresh();
    }

    // ---------- Counter-Strike 2 ----------

    private void RefreshGame()
    {
        bool working = _app.PicturesProgress != null;
        string pictures = working ? $" Copying the map pictures from your game: {_app.PicturesProgress:0%}." : "";
        Mark(GameDot, _app.FeedReady && !_app.GameNeedsRestart ? "Good" : "Wait");
        GameText.Text = true switch
        {
            _ when _app.GameFolder == null => "CS2 was not found on this PC. Install it with Steam, then start Clutch Pad again.",
            _ when !_app.FeedReady => "The match feed could not be set up. The log says why.",
            _ when _app.GameNeedsRestart => "Almost ready. Close CS2 and start it again, once." + pictures,
            _ when _app.Match.Receiving => "Connected. Your matches show on the tablet by themselves." + pictures,
            _ => "Ready. Start CS2 as always, there is nothing to set up in the game." + pictures,
        };
    }

    // ---------- Discord ----------

    private void RefreshDiscord()
    {
        bool setUp = _app.Voice.IsSetUp;
        Mark(DiscordDot, !setUp ? "Edge" : _app.Voice.IsReady ? "Good" : "Wait");
        DiscordText.Text = _busy
            ? "Connecting. Choose Authorize in the window of Discord."
            : setUp
                ? _app.Voice.IsReady ? "Connected." : "Waiting for the Discord program on this PC."
                : "See who is talking, set the volume of each friend, mute and deafen, all from the tablet.";
        DiscordStart.Visibility = If(!setUp && !_discordOpen);
        DiscordForget.Visibility = If(setUp && !_busy);
        DiscordSteps.Visibility = If(!setUp && _discordOpen);
    }

    private void OnDiscordStart(object sender, RoutedEventArgs e)
    {
        _discordOpen = true;
        Refresh();
    }

    private void OnDeveloperPage(object sender, RoutedEventArgs e) => Shell.Open(DiscordVoice.DeveloperPage);

    private void OnCopyRedirect(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(DiscordVoice.RedirectAddress);
            ((Button)sender).Content = "Copied";
        }
        catch (COMException)
        {
            RedirectText.Focus();
            RedirectText.SelectAll(); // another program holds the clipboard
        }
    }

    private void OnKeysChanged(object sender, RoutedEventArgs e) =>
        DiscordConnect.IsEnabled = !_busy && ClientId.Text.Trim().Length > 15 && ClientSecret.Password.Trim().Length > 15;

    private async void OnDiscordConnect(object sender, RoutedEventArgs e)
    {
        _busy = true;
        DiscordConnect.IsEnabled = false;
        DiscordProblem.Visibility = Visibility.Collapsed;
        Refresh();

        string? problem = await _app.Voice.Connect(ClientId.Text.Trim(), ClientSecret.Password.Trim());
        _busy = false;
        if (problem == null)
        {
            _discordOpen = false;
            ClientId.Clear();
            ClientSecret.Clear();
        }
        else
        {
            DiscordProblem.Text = problem;
            DiscordProblem.Visibility = Visibility.Visible;
        }

        OnKeysChanged(sender, e);
        Refresh();
    }

    private void OnDiscordForget(object sender, RoutedEventArgs e)
    {
        _app.Voice.Forget();
        Refresh();
    }

    // ---------- Options ----------

    private void OnAutostart(object sender, RoutedEventArgs e) => Autostart.Enabled = AutostartBox.IsChecked == true;

    private void OnDemo(object sender, RoutedEventArgs e) => _app.DemoRunning = DemoBox.IsChecked == true;

    private void OnLogs(object sender, RoutedEventArgs e) => Shell.Open(AppData.Folder);
}
