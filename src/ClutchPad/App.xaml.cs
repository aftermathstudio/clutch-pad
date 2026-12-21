using System.Runtime;
using System.Windows;
using System.Windows.Threading;
using ClutchPad.Audio;
using ClutchPad.Core;
using ClutchPad.Discord;
using ClutchPad.Game;
using ClutchPad.Server;
using Forms = System.Windows.Forms;

namespace ClutchPad;

/// <summary>Puts the parts together, and keeps the app in the tray while you play.</summary>
public partial class App : Application
{
    private const string MatchesFile = "matches.json";
    private const string DevicesFile = "devices.json";
    private const string WakeName = @"Local\ClutchPad.Show";

    private readonly CancellationTokenSource _stop = new();
    private readonly object _preparing = new();
    private EventWaitHandle? _wake;
    private Forms.NotifyIcon? _tray;
    private SetupWindow? _window;
    private Demo? _demo;

    public static new App Current => (App)Application.Current;

    public GameArt Art { get; } = new(AppData.ArtFolder);
    public DiscordVoice Voice { get; } = new();
    public ConsoleLog Console { get; } = new();
    public SteamInfo Steam { get; } = new();
    public MatchTracker Match { get; private set; } = null!;
    public Pairing Pairing { get; private set; } = null!;
    public PadServer Server { get; private set; } = null!;

    /// <summary>The maps of the current Premier season, empty when they are not known.</summary>
    public IReadOnlyList<string> Season { get; private set; } = [];

    public string? GameFolder { get; private set; }
    public bool FeedReady { get; private set; }

    /// <summary>CS2 was already open when the feed was set up, so it has to be started again once.</summary>
    public bool GameNeedsRestart { get; private set; }

    /// <summary>From 0 to 1 while the pictures are copied, else null.</summary>
    public double? PicturesProgress { get; private set; }

    public string? ServerProblem { get; private set; }

    public bool DemoRunning
    {
        get => _demo != null;
        set
        {
            if (value == DemoRunning)
            {
                return;
            }

            var ended = _demo;
            _demo = value ? new Demo(Art, Season) : null;
            if (_demo != null)
            {
                _demo.Sources.Match.MatchFinished += m => MakeCard(_demo.Sources.Match, m, toPictures: false);
            }

            Server.Sources = _demo?.Sources ?? RealSources;
            ended?.Dispose();
        }
    }

    private PadSources RealSources => new(Match, Voice, new Mixer());

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName, out bool first);
        if (!first)
        {
            _wake.Set(); // already running: show its window instead
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnProblem;
        AppData.Load();
        AppData.Log($"Started, version {GetType().Assembly.GetName().Version?.ToString(3)}");

        Match = new MatchTracker(AppData.Read<List<SavedMatch>>(MatchesFile) ?? [], Art);
        Match.MatchSaved += matches => AppData.Write(MatchesFile, matches);
        Match.MatchFinished += m => MakeCard(Match, m, toPictures: true);
        Console.MatchFound += () => Match.ReportMatchFound();
        Console.DamageReported += given => Match.ReportDamage(given);
        Pairing = new Pairing(AppData.Read<List<string>>(DevicesFile) ?? []);
        Pairing.DevicesChanged += devices => AppData.Write(DevicesFile, devices);
        Server = new PadServer(Art, Pairing, Match, RealSources, Steam) { ProTheme = AppData.Settings.ProTheme };

        AddTrayIcon();
        _ = Task.Run(WaitForSecondStart);
        Voice.Start();
        await StartServer();
        DemoRunning = e.Args.Contains("--demo");
        if (!e.Args.Contains("--tray"))
        {
            ShowWindow();
        }

        _ = Task.Run(WatchGame);
        _ = Task.Run(FollowConsole);
        _ = Task.Run(FollowSteam);
        _ = Task.Run(PrepareGame);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        _demo?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Opens the port to the home network once the firewall allows it.</summary>
    public async Task StartServer()
    {
        try
        {
            bool open = await Task.Run(() => LocalNetwork.FirewallIsOpen(Server.Port));
            await Server.Start(open);
            ServerProblem = null;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException)
        {
            ServerProblem = $"Another program on this PC uses port {Server.Port}.";
            AppData.Log("Server: " + e.Message);
        }
    }

    public void ShowWindow()
    {
        if (_window == null)
        {
            _window = new SetupWindow();
            _window.Closed += (_, _) =>
            {
                _window = null;
                ShowTrayHint();
            };
        }

        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void AddTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Clutch Pad", null, (_, _) => ShowWindow());
        menu.Items.Add("Quit", null, (_, _) => Shutdown());
        using var icon = GetResourceStream(new Uri("Assets/ClutchPad.ico", UriKind.Relative)).Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize),
            Text = "Clutch Pad",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, click) =>
        {
            if (click.Button == Forms.MouseButtons.Left)
            {
                ShowWindow();
            }
        };
    }

    private void ShowTrayHint()
    {
        if (AppData.Settings.TrayHintShown || _stop.IsCancellationRequested)
        {
            return;
        }

        AppData.Settings.TrayHintShown = true;
        AppData.Save();
        _tray?.ShowBalloonTip(5000, "Clutch Pad is still running", "Find it here, beside the clock.", Forms.ToolTipIcon.None);
    }

    private void WaitForSecondStart()
    {
        while (_wake!.WaitOne())
        {
            Dispatcher.BeginInvoke(ShowWindow);
        }
    }

    private async Task WatchGame()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            bool running = GameFiles.IsRunning();
            if (running && !Match.GameRunning)
            {
                _ = Task.Run(PrepareGame); // Steam may have updated the game: new pictures, or a new season
            }

            GameNeedsRestart &= running;
            Match.SetGameRunning(running);
        }
        while (await timer.WaitForNextTickAsync(_stop.Token));
    }

    /// <summary>The console log of the game, twice a second while it runs.</summary>
    private async Task FollowConsole()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(_stop.Token))
        {
            bool running = Match.GameRunning;
            if (running || Console.Active)
            {
                Console.Poll(GameFolder, running);
            }
        }
    }

    private async Task FollowSteam()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            await Steam.Poll(GameFolder);
        }
        while (await timer.WaitForNextTickAsync(_stop.Token));
    }

    /// <summary>The picture of a finished match, drawn on the window's thread.</summary>
    private void MakeCard(MatchTracker tracker, SavedMatch match, bool toPictures)
    {
        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                int onMap = tracker.CountOn(match.MapId);
                string card = MatchCard.Save(match, Art.Find("map", match.MapId), onMap, toPictures);
                tracker.SetCard(match.At, card);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                          or NotSupportedException)
            {
                AppData.Log("Match card: " + e.Message);
            }
        });
    }

    private void PrepareGame()
    {
        if (!Monitor.TryEnter(_preparing))
        {
            return;
        }

        try
        {
            GameFolder = GameFiles.Find();
            if (GameFolder == null)
            {
                return;
            }

            FeedReady = GameFiles.InstallFeed(
                GameFolder, Server.Port, AppData.Settings.GameToken, out bool changed);
            GameNeedsRestart |= changed && GameFiles.IsRunning();
            Season = AppData.Settings.PremierMaps ?? PremierMaps.Read(GameFolder);
            SteamInfo.NoteSeason(Season);
            Match.SetPremierMaps(Season);
            _demo?.SetPremierMaps(Season);
            AppData.Log("Premier maps: " + (Season.Count > 0 ? string.Join(", ", Season) : "not found"));
            Art.Refresh(GameFolder, new PictureProgress(this));
        }
        catch (Exception e)
        {
            AppData.Log("Preparing the game: " + e.Message);
        }
        finally
        {
            PicturesProgress = null;

            // The list of the game's files is large and only needed once, so give the memory back before a match.
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Monitor.Exit(_preparing);
        }
    }

    private void OnProblem(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppData.Log("Problem: " + e.Exception);
        e.Handled = true;
    }

    private sealed class PictureProgress(App app) : IProgress<double>
    {
        public void Report(double value) => app.PicturesProgress = value;
    }
}
