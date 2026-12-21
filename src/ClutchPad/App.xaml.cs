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
    // A copy with its own data folder (for development) runs beside the installed one instead of waking it.
    private static readonly string WakeName = @"Local\ClutchPad.Show" + (Environment.GetEnvironmentVariable("CLUTCHPAD_DATA") is { Length: > 0 } data
        ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)))[..12]
        : "");

    private EventWaitHandle? _wake;
    private Forms.NotifyIcon? _tray;
    private SetupWindow? _window;
    private bool _quitting;

    public static new App Current => (App)Application.Current;

    public Host Host { get; } = new(new WindowsMixer());

    public GameArt Art => Host.Art;
    public DiscordVoice Voice => Host.Voice;
    public ConsoleLog Console => Host.Console;
    public MatchTracker Match => Host.Match;
    public Pairing Pairing => Host.Pairing;
    public PadServer Server => Host.Server;
    public IReadOnlyList<string> Season => Host.Season;
    public string? GameFolder => Host.GameFolder;
    public bool FeedReady => Host.FeedReady;
    public bool GameNeedsRestart => Host.GameNeedsRestart;
    public double? PicturesProgress => Host.PicturesProgress;
    public string? ServerProblem => Host.ServerProblem;

    public bool DemoRunning
    {
        get => Host.DemoRunning;
        set => Host.DemoRunning = value;
    }

    public Task StartServer() => Host.StartServer();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Updater.FinishUpdate(e.Args)) // the helper step of an update: it has started the new version
        {
            Shutdown();
            return;
        }

        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName, out bool first);
        if (!first)
        {
            _wake.Set(); // already running: show its window instead
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnProblem;
        AddTrayIcon();
        _ = Task.Run(WaitForSecondStart);
        await Host.Start(demo: e.Args.Contains("--demo"));
        if (!e.Args.Contains("--tray"))
        {
            ShowWindow();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _quitting = true;
        Host.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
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
        if (AppData.Settings.TrayHintShown || _quitting)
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

    private void OnProblem(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppData.Log("Problem: " + e.Exception);
        e.Handled = true;
    }
}
