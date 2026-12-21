using System.Net;
using System.Text.Json;
using ClutchPad.Core;
using ClutchPad.Discord;
using ClutchPad.Game;
using ClutchPad.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using QRCoder;

namespace ClutchPad.Linux;

/// <summary>
/// The setup window of the Windows version, as a page in the browser of this computer: pairing, CS2, Discord and
/// the options. Only this computer can open it, and only from its own page, so other web sites cannot use it.
/// </summary>
public sealed class SetupPage(Host host, Action quit)
{
    private const string Header = "X-Clutch-Pad";
    private string? _code;
    private int _pairedAtCode;

    public void Map(WebApplication app)
    {
        app.MapGet("/setup", context => Page(context, "setup.html", "text/html; charset=utf-8"));
        app.MapGet("/setup.css", context => Page(context, "setup.css", "text/css; charset=utf-8"));
        app.MapGet("/setup.js", context => Page(context, "setup.js", "text/javascript; charset=utf-8"));
        app.MapGet("/setup/hello", context => Local(context, () => context.Response.WriteAsync("clutch-pad")));
        app.MapGet("/setup/state", context => Local(context, () => context.Response.WriteAsJsonAsync(State())));
        app.MapGet("/setup/qr.png", context => Local(context, () => Qr(context)));
        app.MapPost("/setup/{action}", context => Local(context, () => Act(context), post: true));
    }

    private static bool IsLocal(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);

    private static async Task Page(HttpContext context, string file, string type)
    {
        if (!IsLocal(context))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = type;
        await context.Response.Body.WriteAsync(PadServer.Resource(file));
    }

    /// <summary>
    /// This computer only. Changes also need a header that a form or a link of another site cannot send, and no
    /// other site as origin.
    /// </summary>
    private static async Task Local(HttpContext context, Func<Task> next, bool post = false)
    {
        string origin = context.Request.Headers.Origin.ToString();
        bool sameSite = origin.Length == 0 || origin == $"http://{context.Request.Host}";
        if (!IsLocal(context) || (post && (context.Request.Headers[Header] != "1" || !sameSite)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await next();
    }

    private string Address => $"http://{LocalNetwork.Address()}:{host.Server.Port}";

    private object State()
    {
        if (_code != null && host.Pairing.DeviceCount > _pairedAtCode)
        {
            _code = null; // the new tablet is in, so the code is not needed any more
            host.Pairing.EndCode();
        }

        return new
        {
            version = Host.Version,
            address = Address,
            code = _code == null ? null : $"{_code[..3]} {_code[3..]}",
            tablets = host.Server.ConnectedTablets,
            paired = host.Pairing.DeviceCount,
            problem = host.ServerProblem,
            game = new
            {
                found = host.GameFolder != null,
                feed = host.FeedReady,
                restart = host.GameNeedsRestart,
                receiving = host.Match.Receiving,
                pictures = host.PicturesProgress,
                season = host.Season.Select(Names.Map),
                console = host.Console.Active,
            },
            discord = new
            {
                setUp = host.Voice.IsSetUp,
                ready = host.Voice.IsReady,
                redirect = DiscordVoice.RedirectAddress,
                developer = DiscordVoice.DeveloperPage,
            },
            options = new
            {
                autostart = Autostart.Enabled,
                pro = AppData.Settings.ProTheme,
                demo = host.DemoRunning,
                updates = AppData.Settings.CheckUpdates,
            },
            update = new
            {
                available = host.Updates.Available,
                progress = host.Updates.Progress,
                problem = host.Updates.Problem,
            },
            coffee = Support.Page,
            cards = Directory.Exists(MatchCard.PicturesPath) ? MatchCard.PicturesPath : MatchCard.FolderPath,
            data = AppData.Folder,
        };
    }

    private async Task Qr(HttpContext context)
    {
        if (_code == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var data = QRCodeGenerator.GenerateQrCode($"{Address}/?c={_code}", QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8, [0x10, 0x12, 0x14, 255], [0, 0, 0, 0], drawQuietZones: false);
        context.Response.ContentType = "image/png";
        await context.Response.Body.WriteAsync(png);
    }

    private async Task Act(HttpContext context)
    {
        string action = (string?)context.GetRouteValue("action") ?? "";
        JsonElement body = default;
        if (context.Request.ContentLength > 0)
        {
            body = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body);
        }

        string? Text(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) ? v.GetString() : null;
        bool On() => body.ValueKind == JsonValueKind.Object && body.TryGetProperty("on", out var v) && v.GetBoolean();

        string? problem = null;
        switch (action)
        {
            case "code":
                _code = host.Pairing.NewCode();
                _pairedAtCode = host.Pairing.DeviceCount;
                break;
            case "forget-tablets":
                host.Pairing.ForgetAll();
                host.Server.DisconnectAll();
                goto case "code";
            case "autostart":
                Autostart.Enabled = On();
                break;
            case "pro":
                host.SetProTheme(On());
                break;
            case "demo":
                host.DemoRunning = On();
                break;
            case "updates":
                await host.SetCheckUpdates(On());
                break;
            case "update":
                if (await host.Updates.Install("--tray"))
                {
                    await context.Response.WriteAsJsonAsync(new { problem, started = true });
                    quit();
                    return;
                }

                problem = host.Updates.Problem;
                break;
            case "discord":
                problem = await host.Voice.Connect(Text("id")?.Trim() ?? "", Text("secret")?.Trim() ?? "");
                break;
            case "discord-forget":
                host.Voice.Forget();
                break;
            case "open":
                string? target = Text("what") switch
                {
                    "cards" => Directory.Exists(MatchCard.PicturesPath) ? MatchCard.PicturesPath : MatchCard.FolderPath,
                    "data" => AppData.Folder,
                    "discord" => DiscordVoice.DeveloperPage,
                    "coffee" => Support.Page,
                    "notes" when host.Updates.Available is { } version => $"{Updater.ReleasesPage}/tag/v{version}",
                    _ => null,
                };
                if (target != null)
                {
                    Shell.Open(target);
                }

                break;
            case "quit":
                await context.Response.WriteAsJsonAsync(new { problem });
                quit();
                return;
            default:
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
        }

        await context.Response.WriteAsJsonAsync(new { problem });
    }
}
