using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClutchPad.Audio;
using ClutchPad.Core;
using ClutchPad.Discord;
using ClutchPad.Game;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace ClutchPad.Server;

/// <summary>Where the tablet's numbers come from: the real game, or the demo.</summary>
public sealed record PadSources(MatchTracker Match, IVoice Voice, IMixer Mixer);

/// <summary>
/// Serves the page to the tablet and sends it every change over a web socket. It also receives the feed of the game.
/// Only paired devices in the same network get in, and they can only use the few actions in <see cref="Do"/>.
/// </summary>
public sealed class PadServer(IGameArt art, Pairing pairing, MatchTracker realMatch, PadSources sources, SteamInfo? steam = null)
{
    public const int DefaultPort = 8388;
    private const string Cookie = "clutchpad";
    private const int MaxFeedBytes = 262_144;
    private const int NotPaired = 4401;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, (string File, string Type)> Pages = new()
    {
        ["/index.html"] = ("index.html", "text/html; charset=utf-8"),
        ["/pro.html"] = ("pro.html", "text/html; charset=utf-8"),
        ["/app.css"] = ("app.css", "text/css; charset=utf-8"),
        ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"),
        ["/pro.css"] = ("pro.css", "text/css; charset=utf-8"),
        ["/pro.js"] = ("pro.js", "text/javascript; charset=utf-8"),
        ["/extras.js"] = ("extras.js", "text/javascript; charset=utf-8"),
        ["/extras.css"] = ("extras.css", "text/css; charset=utf-8"),
        ["/text.woff2"] = ("text.woff2", "font/woff2"),
        ["/display.woff2"] = ("display.woff2", "font/woff2"),
        ["/icon.png"] = ("icon.png", "image/png"),
    };

    private readonly ConcurrentDictionary<Client, byte> _clients = new();
    private bool _proTheme;
    private readonly Dictionary<string, byte[]> _pages = Pages.Values.ToDictionary(p => p.File, p => Resource(p.File));
    private readonly SemaphoreSlim _starting = new(1, 1);
    private PadSources _sources = sources;
    private WebApplication? _app;
    private string _pageVersion = "";

    /// <summary>A tablet came or went.</summary>
    public event Action? ClientsChanged;

    public int Port { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("CLUTCHPAD_PORT"), out int port) ? port : DefaultPort;

    public int ConnectedTablets => _clients.Count;

    /// <summary>False while only this PC itself can reach the page.</summary>
    public bool OpenToNetwork { get; private set; }

    public PadSources Sources
    {
        get => _sources;
        set
        {
            Follow(_sources, on: false);
            _sources = value;
            Follow(_sources, on: true);
            SendAll();
        }
    }

    /// <summary>Starts the server, or moves it between this PC only and the whole home network.</summary>
    public async Task Start(bool openToNetwork)
    {
        await _starting.WaitAsync();
        try
        {
            if (_app != null)
            {
                await _app.DisposeAsync();
            }
            else
            {
                _pageVersion = Convert.ToHexString(SHA256.HashData(_pages.Values.SelectMany(p => p).ToArray()))[..12];
                Follow(_sources, on: true);
                _ = Task.Run(SendRegularly);
            }

            var app = Build(openToNetwork ? IPAddress.Any : IPAddress.Loopback);
            await app.StartAsync();
            _app = app;
            OpenToNetwork = openToNetwork;
        }
        finally
        {
            _starting.Release();
        }
    }

    public async Task Stop()
    {
        DisconnectAll();
        if (_app != null)
        {
            await _app.DisposeAsync();
            _app = null;
        }
    }

    public void DisconnectAll()
    {
        foreach (var client in _clients.Keys)
        {
            client.Socket.Abort();
        }
    }

    /// <summary>Pages that only the host program adds, such as the setup page of the Linux version.</summary>
    public Action<WebApplication>? MoreRoutes { get; set; }

    /// <summary>The look of the tablet page. Tablets that are open load the other page by themselves.</summary>
    public bool ProTheme
    {
        get => _proTheme;
        set
        {
            _proTheme = value;
            foreach (var client in _clients.Keys)
            {
                _ = client.Send("version", JsonSerializer.Serialize(PageVersion));
            }
        }
    }

    // A tablet reloads when this changes: after an update of the app, or for the other theme.
    private string PageVersion => _pageVersion + (ProTheme ? "-pro" : "");

    internal static byte[] Resource(string file)
    {
        using var stream = typeof(PadServer).Assembly.GetManifestResourceStream("web/" + file)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private WebApplication Build(IPAddress address)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(address, Port);
            kestrel.Limits.MaxRequestBodySize = 4096;
            kestrel.AddServerHeader = false;
        });

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
        app.Use(Guard);
        app.MapGet("/", context => SendPage(context, ProTheme ? "pro.html" : "index.html", "text/html; charset=utf-8"));
        foreach (var (path, page) in Pages)
        {
            app.MapGet(path, context => SendPage(context, page.File, page.Type));
        }

        app.MapPost("/pair", Pair);
        app.MapPost("/gsi", ReceiveFeed);
        app.MapGet("/art/{kind}/{name}", SendPicture);
        app.MapGet("/card/{name}", SendCard);
        app.MapGet("/places/{map}", SendPlaces);
        app.MapGet("/live", AcceptTablet);
        MoreRoutes?.Invoke(app);
        return app;
    }

    /// <summary>
    /// Home network only, and only when the PC is addressed by number. The second rule keeps other web sites from
    /// reaching the server through a visitor's browser.
    /// </summary>
    private static async Task Guard(HttpContext context, RequestDelegate next)
    {
        if (!IPAddress.TryParse(context.Request.Host.Host, out _)
            || !LocalNetwork.IsNeighbour(context.Connection.RemoteIpAddress))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = "default-src 'none'; img-src 'self'; font-src 'self'; style-src 'self' 'unsafe-inline'; "
            + "script-src 'self'; connect-src 'self' ws:; form-action 'none'; base-uri 'none'";
        await next(context);
    }

    private async Task SendPage(HttpContext context, string file, string type)
    {
        context.Response.ContentType = type;
        await context.Response.Body.WriteAsync(_pages[file]);
    }

    private async Task Pair(HttpContext context)
    {
        // The header can only be set by our own page, not by a form on another site.
        if (context.Request.Headers["X-Clutch-Pad"] != "1")
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var reader = new StreamReader(context.Request.Body);
        string code = (await reader.ReadToEndAsync()).Trim();
        switch (pairing.TryPair(code, out string key))
        {
            case PairResult.NoCode:
                context.Response.StatusCode = StatusCodes.Status410Gone;
                break;
            case PairResult.WrongCode:
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                break;
            case PairResult.Paired:
                AppData.Log("Tablet paired: " + context.Connection.RemoteIpAddress);
                context.Response.Cookies.Append(Cookie, key, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    MaxAge = TimeSpan.FromDays(400),
                });
                break;
        }
    }

    /// <summary>CS2 on this PC posts here. Nobody else can: the address must be local and the token must fit.</summary>
    private async Task ReceiveFeed(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        context.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = MaxFeedBytes;
        JsonObject? message;
        try
        {
            message = await JsonNode.ParseAsync(context.Request.Body) as JsonObject;
        }
        catch (JsonException)
        {
            message = null;
        }

        if (message == null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string token = (message["auth"] as JsonObject)?["token"] is JsonValue v && v.TryGetValue(out string? text) ? text : "";
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(AppData.Settings.GameToken)))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        realMatch.SetGameRunning(true);
        realMatch.Feed(message);
    }

    private async Task SendPicture(HttpContext context, string kind, string name)
    {
        if (!pairing.IsPaired(context.Request.Cookies[Cookie]))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (art.Find(kind, name) is not { } file)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = Path.GetExtension(file) switch
        {
            ".jpg" => "image/jpeg",
            ".png" => "image/png",
            _ => "image/svg+xml",
        };
        context.Response.Headers.CacheControl = "private, max-age=604800";
        await context.Response.SendFileAsync(file);
    }

    /// <summary>The picture of a finished match, to share.</summary>
    private async Task SendCard(HttpContext context, string name)
    {
        if (!pairing.IsPaired(context.Request.Cookies[Cookie]))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (MatchCard.Find(name) is not { } file)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = "image/png";
        context.Response.Headers.CacheControl = "private, max-age=604800";
        await context.Response.SendFileAsync(file);
    }

    /// <summary>The named areas of a map, for the callout trainer.</summary>
    private async Task SendPlaces(HttpContext context, string map)
    {
        if (!pairing.IsPaired(context.Request.Cookies[Cookie]))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!art.Info.Places.TryGetValue(map, out var places))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            name = Names.Map(map),
            lower = places.Any(p => p.Lower) && art.Find("overview", map + "_lower") != null,
            places = places.Select(p => new { name = p.Name, x = p.X, y = p.Y, lower = p.Lower }),
        }, Json));
    }

    private async Task AcceptTablet(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest || context.Request.Headers.Origin != "http://" + context.Request.Host)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        if (!pairing.IsPaired(context.Request.Cookies[Cookie]))
        {
            await socket.CloseAsync((WebSocketCloseStatus)NotPaired, "not paired", CancellationToken.None);
            return;
        }

        var client = new Client(socket);
        _clients[client] = 0;
        ClientsChanged?.Invoke();
        try
        {
            await client.Send("version", JsonSerializer.Serialize(PageVersion));
            SendAll();
            await Receive(client);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
            // The tablet went to sleep or left the network.
        }
        finally
        {
            _clients.TryRemove(client, out _);
            ClientsChanged?.Invoke();
        }
    }

    private async Task Receive(Client client)
    {
        var buffer = new byte[4096];
        while (client.Socket.State == WebSocketState.Open)
        {
            var part = await client.Socket.ReceiveAsync(buffer, CancellationToken.None);
            if (part.MessageType == WebSocketMessageType.Close || !part.EndOfMessage)
            {
                return;
            }

            try
            {
                if (JsonNode.Parse(buffer.AsSpan(0, part.Count)) is not JsonObject message)
                {
                    continue;
                }

                if ((string?)message["do"] == "ping")
                {
                    await client.Send("pong", "1");
                }
                else if (await Do(message) is { } answer)
                {
                    await client.Send("say", JsonSerializer.Serialize(answer));
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                AppData.Log("Message of the tablet skipped: " + e.Message);
            }

            SendAll();
        }
    }

    /// <summary>Everything a tablet may do. Returns a short text for the player, or null.</summary>
    private async Task<string?> Do(JsonObject message)
    {
        string id = (string?)message["id"] ?? "";
        var mixer = _sources.Mixer;
        switch ((string?)message["do"])
        {
            case "volume":
                mixer.SetVolume(id, (double)message["value"]!);
                return null;
            case "mute":
                mixer.ToggleMute(id);
                return null;
            case "microphone":
                return mixer.ToggleMicrophone() ? null : "No microphone found";
            case "voice":
                return await _sources.Voice.Do((string?)message["action"] ?? "", id, (int?)message["step"] ?? 0);
            case "startGame":
                Shell.Open("steam://rungameid/730");
                return "Starting CS2";
            case "support":
                Support.Answer((string?)message["answer"] == "yes");
                _sources.Match.Refresh();
                return null;
            case "openDiscord":
                Shell.Open("discord://-/");
                return "Opening Discord";
            default:
                return null;
        }
    }

    private void Follow(PadSources sources, bool on)
    {
        if (on)
        {
            sources.Match.Changed += SendMatch;
            sources.Voice.Changed += SendVoice;
            if (steam != null)
            {
                steam.Changed -= SendSteam;
                steam.Changed += SendSteam;
            }
        }
        else
        {
            sources.Match.Changed -= SendMatch;
            sources.Voice.Changed -= SendVoice;
        }
    }

    /// <summary>The volume has no events, so it is looked at twice a second. Only changes are sent.</summary>
    private async Task SendRegularly()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync())
        {
            if (!_clients.IsEmpty)
            {
                SendAll();
            }
        }
    }

    private void SendAll()
    {
        SendMatch();
        SendVoice();
        SendSteam();
        Send("sound", () => new { channels = _sources.Mixer.Channels(), microphoneMuted = _sources.Mixer.MicrophoneMuted() });
    }

    private void SendMatch() => Send("game", () => _sources.Match.View());

    private void SendVoice() => Send("voice", () => _sources.Voice.View());

    private void SendSteam()
    {
        if (steam != null)
        {
            Send("steam", steam.View);
        }
    }

    private void Send(string key, Func<object> view)
    {
        if (_clients.IsEmpty)
        {
            return;
        }

        string json = JsonSerializer.Serialize(view(), Json);
        foreach (var client in _clients.Keys)
        {
            _ = client.SendIfNew(key, json);
        }
    }

    private sealed class Client(WebSocket socket)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);
        private readonly ConcurrentDictionary<string, string> _sent = new();

        public WebSocket Socket => socket;

        public Task SendIfNew(string key, string json)
        {
            if (_sent.TryGetValue(key, out string? before) && before == json)
            {
                return Task.CompletedTask;
            }

            _sent[key] = json;
            return Send(key, json);
        }

        public async Task Send(string key, string json)
        {
            await _sending.WaitAsync();
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    byte[] message = Encoding.UTF8.GetBytes($"{{\"{key}\":{json}}}");
                    await socket.SendAsync(message, WebSocketMessageType.Text, true, limit.Token);
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The receiving side notices and removes the tablet.
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
