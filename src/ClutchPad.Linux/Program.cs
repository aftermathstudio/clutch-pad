using System.Net.Http;
using System.Runtime.InteropServices;
using ClutchPad.Core;

namespace ClutchPad.Linux;

/// <summary>
/// Clutch Pad for Linux: the same tablet pages, game feed and Discord control as on Windows. It runs in the
/// background, and its setup opens in the browser of this computer.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("""
                Clutch Pad: a live CS2 and Discord panel for your tablet.

                  clutch-pad            start, and open the setup page in your browser
                  clutch-pad --tray     start in the background, without opening the browser
                  clutch-pad --demo     show an invented match on the tablet
                  clutch-pad --quit     stop the Clutch Pad that is running
                """);
            return 0;
        }

        if (Updater.FinishUpdate(args)) // the helper step of an update: it has started the new version
        {
            return 0;
        }

        int port = PortFromEnvironment();
        string setup = $"http://127.0.0.1:{port}/setup";
        if (await AlreadyRunning(port, args.Contains("--quit")))
        {
            if (!args.Contains("--quit") && !args.Contains("--tray"))
            {
                Console.WriteLine("Clutch Pad is already running. Its setup page: " + setup);
                Shell.Open(setup);
            }

            return 0;
        }

        if (args.Contains("--quit"))
        {
            Console.WriteLine("Clutch Pad is not running.");
            return 0;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, e =>
        {
            e.Cancel = true;
            stop.Cancel();
        });

        using var host = new Host(new PulseMixer());
        var page = new SetupPage(host, () => stop.Cancel());
        await host.Start(demo: args.Contains("--demo"), routes: page.Map);
        if (host.ServerProblem != null)
        {
            Console.Error.WriteLine(host.ServerProblem);
            return 1;
        }

        Console.WriteLine($"Clutch Pad {Host.Version} is running.");
        Console.WriteLine("Setup: " + setup);
        Console.WriteLine("Stop it with Ctrl+C, the Quit button on the setup page, or: clutch-pad --quit");
        if (!args.Contains("--tray"))
        {
            Shell.Open(setup);
        }

        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token);
        }
        catch (OperationCanceledException)
        {
        }

        await host.Server.Stop();
        AppData.Log("Stopped");
        return 0;
    }

    private static int PortFromEnvironment() =>
        int.TryParse(Environment.GetEnvironmentVariable("CLUTCHPAD_PORT"), out int port) ? port : 8388;

    /// <summary>Asks the port whether Clutch Pad answers there, and asks it to stop for --quit.</summary>
    private static async Task<bool> AlreadyRunning(int port, bool quit)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            string hello = await http.GetStringAsync($"http://127.0.0.1:{port}/setup/hello");
            if (hello != "clutch-pad")
            {
                return false;
            }

            if (quit)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/setup/quit");
                request.Headers.Add("X-Clutch-Pad", "1");
                await http.SendAsync(request);
                Console.WriteLine("Clutch Pad stopped.");
            }

            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
