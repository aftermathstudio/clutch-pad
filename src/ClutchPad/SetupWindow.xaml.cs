using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClutchPad.Core;
using ClutchPad.Discord;
using ClutchPad.Game;
using ClutchPad.Server;
using QRCoder;

namespace ClutchPad;

/// <summary>The only window: the tablet on the coloured side, and everything else to set up beside it.</summary>
public partial class SetupWindow : Window
{
    private readonly App _app = App.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _pairing;
    private bool _discordOpen;
    private bool _busy;

    public SetupWindow()
    {
        InitializeComponent();
        IpadChoice.IsChecked = true;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        StateChanged += (_, _) => Root.Margin = new Thickness(WindowState == WindowState.Maximized ? 7 : 0);
        AutostartBox.IsChecked = Autostart.Enabled;
        DemoBox.IsChecked = _app.DemoRunning;
        ProBox.IsChecked = AppData.Settings.ProTheme;
        UpdatesBox.IsChecked = AppData.Settings.CheckUpdates;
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
        RefreshUpdate();
    }

    private Brush Color(string name) => (Brush)FindResource(name);

    private void Mark(TextBlock state, string words, string color)
    {
        state.Text = words;
        state.Foreground = Color(color);
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    // ---------- Tablet ----------

    private void RefreshTablet()
    {
        int connected = _app.Server.ConnectedTablets;
        bool open = _app.Server.OpenToNetwork;
        bool showCode = open && _pairing;
        Side.Background = Color(
            _app.ServerProblem != null ? "Bad" : showCode || !open ? "Wait" : connected > 0 ? "Good" : "Calm");
        CountText.Text = connected > 0 ? connected.ToString() : "Paired";
        CountText.FontSize = connected > 0 ? 230 : 96;
        CountText.LineHeight = connected > 0 ? 176 : 80;
        CountText.Visibility = If(open && !_pairing && _app.ServerProblem == null);
        QrImage.Visibility = If(showCode);
        TabletText.Text = true switch
        {
            _ when _app.ServerProblem != null => _app.ServerProblem,
            _ when !open => "Your tablet reaches this PC over your own Wi-Fi. Windows asks once for permission. "
                + "Only devices in your network get in.",
            _ when showCode => "Scan this with the camera of your tablet. It has to be on the same network as this PC.",
            _ when connected == 1 => "tablet is connected.",
            _ when connected > 1 => "tablets are connected.",
            _ => "Open Clutch Pad on your tablet.",
        };
        AllowButton.Visibility = If(!open && _app.ServerProblem == null);
        PairPanel.Visibility = If(showCode);
        PairedPanel.Visibility = If(open && !_pairing);
    }

    private void ShowCode()
    {
        string code = _app.Pairing.NewCode();
        string address = $"http://{LocalNetwork.Address()}:{_app.Server.Port}";
        AddressText.Text = address;
        CodeText.Text = $"{code[..3]} {code[3..]}";
        using var data = QRCodeGenerator.GenerateQrCode($"{address}/?c={code}", QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8, [0x10, 0x12, 0x14, 255], [0, 0, 0, 0], drawQuietZones: false);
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

    private void OnTabletKind(object sender, RoutedEventArgs e)
    {
        IpadSteps.Visibility = If(IpadChoice.IsChecked == true);
        AndroidSteps.Visibility = If(AndroidChoice.IsChecked == true);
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
        bool ready = _app.FeedReady && !_app.GameNeedsRestart;
        Mark(GameState, _app.Match.Receiving ? "Connected" : ready ? "Ready" : "Needs you", ready ? "Good" : "Wait");
        SeasonText.Text = "Premier maps this season: " + string.Join(", ", _app.Season.Select(Names.Map)) + ".";
        SeasonText.Visibility = If(_app.Season.Count > 0);
        RefreshExtras();
        GameText.Text = true switch
        {
            _ when _app.GameFolder == null => "CS2 was not found on this PC. Install it with Steam, then start Clutch Pad again.",
            _ when !_app.FeedReady => "The match feed could not be set up. The log says why.",
            _ when _app.GameNeedsRestart => "Almost ready. Close CS2 and start it again, once." + pictures,
            _ when _app.Match.Receiving => "Your matches show on the tablet by themselves." + pictures,
            _ => "Start CS2 as always, there is nothing to set up in the game." + pictures,
        };
    }

    private void RefreshExtras()
    {
        bool on = _app.Console.Active;
        ExtrasText.Text = on
            ? "Match found alerts and damage per round are on."
            : "Optional: for a match found alert on the tablet and your damage per round, add -condebug to the "
              + "launch options of CS2 in Steam (right-click CS2, Properties). It only makes the game write its console to a file.";
        CopyOption.Visibility = If(!on);
    }

    private void OnCopyOption(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText("-condebug");
        CopyOption.Content = "Copied";
    }

    private void OnCards(object sender, RoutedEventArgs e) =>
        Shell.Open(Directory.Exists(MatchCard.PicturesPath) ? MatchCard.PicturesPath : MatchCard.FolderPath);

    // ---------- Discord ----------

    private void RefreshDiscord()
    {
        bool setUp = _app.Voice.IsSetUp;
        bool talking = setUp && _app.Voice.IsReady;
        Mark(DiscordState, !setUp ? "Optional" : talking ? "Connected" : "Waiting", !setUp ? "Soft" : talking ? "Good" : "Wait");
        DiscordText.Text = _busy
            ? "Connecting. Choose Authorize in the window of Discord."
            : setUp
                ? talking ? "Your voice call shows on the tablet." : "Waiting for the Discord program on this PC."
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

    // ---------- New version ----------

    private void RefreshUpdate()
    {
        var updates = _app.Host.Updates;
        UpdateBar.Visibility = If(updates.Available != null);
        if (updates.Available == null)
        {
            return;
        }

        bool working = updates.Progress != null;
        UpdateText.Text = working
            ? $"Downloading version {updates.Available}: {updates.Progress:0%}"
            : $"Version {updates.Available} is out. You have {Host.Version}.";
        UpdateMore.Text = updates.Problem
            ?? "Takes a few seconds. Clutch Pad starts again by itself; your tablet reconnects.";
        UpdateButton.IsEnabled = !working;
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        if (await _app.Host.Updates.Install())
        {
            Application.Current.Shutdown();
            return;
        }

        Refresh();
    }

    private void OnUpdateNotes(object sender, RoutedEventArgs e) =>
        Shell.Open($"{Updater.ReleasesPage}/tag/v{_app.Host.Updates.Available}");

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        await _app.Host.SetCheckUpdates(UpdatesBox.IsChecked == true);
        Refresh();
    }

    // ---------- Options ----------

    private void OnAutostart(object sender, RoutedEventArgs e) => Autostart.Enabled = AutostartBox.IsChecked == true;

    private void OnProTheme(object sender, RoutedEventArgs e) => _app.Host.SetProTheme(ProBox.IsChecked == true);

    private void OnDemo(object sender, RoutedEventArgs e) => _app.DemoRunning = DemoBox.IsChecked == true;

    private void OnCoffee(object sender, RoutedEventArgs e) => Shell.Open(Support.Page);

    private void OnLogs(object sender, RoutedEventArgs e) => Shell.Open(AppData.Folder);
}
