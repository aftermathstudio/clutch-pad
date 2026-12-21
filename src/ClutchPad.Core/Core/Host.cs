using System.Runtime;
using ClutchPad.Audio;
using ClutchPad.Discord;
using ClutchPad.Game;
using ClutchPad.Server;

namespace ClutchPad.Core;

/// <summary>
/// Puts the parts together: the game, the tablet server, Discord and the demo. The same on Windows and Linux;
/// only the window around it differs.
/// </summary>
public sealed class Host(IMixer mixer) : IDisposable
{
    private const string MatchesFile = "matches.json";
    private const string DevicesFile = "devices.json";

    private readonly CancellationTokenSource _stop = new();
    private readonly object _preparing = new();
    private Demo? _demo;

    public GameArt Art { get; } = new(AppData.ArtFolder);
    public DiscordVoice Voice { get; } = new();
    public ConsoleLog Console { get; } = new();
    public SteamInfo Steam { get; } = new();
    public Updater Updates { get; } = new();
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

    public static string Version => typeof(Host).Assembly.GetName().Version?.ToString(3) ?? "";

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
                var demoMatch = _demo.Sources.Match;
                demoMatch.MatchFinished += m => MakeCard(demoMatch, m, toPictures: false);
            }

            Server.Sources = _demo?.Sources ?? RealSources;
            ended?.Dispose();
        }
    }

    private PadSources RealSources => new(Match, Voice, mixer);

    /// <summary>Loads what was saved and starts the server and the watchers.</summary>
    public async Task Start(bool demo, Action<Microsoft.AspNetCore.Builder.WebApplication>? routes = null)
    {
        AppData.Load();
        AppData.Log($"Started, version {Version} on {(OperatingSystem.IsWindows() ? "Windows" : "Linux")}");

        Match = new MatchTracker(AppData.Read<List<SavedMatch>>(MatchesFile) ?? [], Art);
        Match.MatchSaved += matches => AppData.Write(MatchesFile, matches);
        Match.MatchFinished += m => MakeCard(Match, m, toPictures: true);
        Console.MatchFound += () => Match.ReportMatchFound();
        Console.MatchAccepted += () => Match.ReportMatchAccepted();
        Console.DamageReported += given => Match.ReportDamage(given);
        Pairing = new Pairing(AppData.Read<List<string>>(DevicesFile) ?? []);
        Pairing.DevicesChanged += devices => AppData.Write(DevicesFile, devices);
        Server = new PadServer(Art, Pairing, Match, RealSources, Steam) { ProTheme = AppData.Settings.ProTheme, MoreRoutes = routes };

        Voice.Start();
        await StartServer();
        DemoRunning = demo;

        _ = Task.Run(WatchGame);
        _ = Task.Run(FollowConsole);
        _ = Task.Run(FollowSteam);
        _ = Task.Run(FollowReleases);
        _ = Task.Run(PrepareGame);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _demo?.Dispose();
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
            ServerProblem = $"Another program on this computer uses port {Server.Port}.";
            AppData.Log("Server: " + e.Message);
        }
    }

    public async Task SetCheckUpdates(bool on)
    {
        AppData.Settings.CheckUpdates = on;
        AppData.Save();
        await Updates.Check();
    }

    public void SetProTheme(bool on)
    {
        AppData.Settings.ProTheme = on;
        AppData.Save();
        Server.ProTheme = on;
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

    /// <summary>New versions: half a minute after the start, then twice a day.</summary>
    private async Task FollowReleases()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(12));
            do
            {
                await Updates.Check();
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The picture of a finished match, drawn away from the game's feed.</summary>
    private void MakeCard(MatchTracker tracker, SavedMatch match, bool toPictures) => Task.Run(() =>
    {
        try
        {
            int onMap = tracker.CountOn(match.MapId);
            string card = MatchCard.Save(match, Art.Find("map", match.MapId), onMap, toPictures);
            tracker.SetCard(match.At, card);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or NotSupportedException or TypeInitializationException or DllNotFoundException)
        {
            AppData.Log("Match card: " + e.Message);
        }
    });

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

            FeedReady = GameFiles.InstallFeed(GameFolder, Server.Port, AppData.Settings.GameToken, out bool changed);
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

    private sealed class PictureProgress(Host host) : IProgress<double>
    {
        public void Report(double value) => host.PicturesProgress = value;
    }
}
