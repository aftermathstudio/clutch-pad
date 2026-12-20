using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using ClutchPad.Core;
using ClutchPad.Game;
using ClutchPad.Server;

namespace ClutchPad.Tests;

/// <summary>Talks to the real server, on this PC only.</summary>
[Collection("settings")]
public sealed class ServerTests : IAsyncLifetime, IDisposable
{
    private const string Address = "127.0.0.1:18388";
    private readonly HttpClient _http = new() { BaseAddress = new Uri("http://" + Address) };
    private readonly GameArt _art = new(AppData.ArtFolder);
    private readonly Pairing _pairing = new([]);
    private readonly MatchTracker _match;
    private readonly Demo _demo;
    private readonly PadServer _server;

    public ServerTests()
    {
        AppData.Load();
        _match = new MatchTracker([], _art);
        _demo = new Demo(_art, ["de_mirage", "de_nuke"]);
        _server = new PadServer(_art, _pairing, _match, _demo.Sources);
    }

    public Task InitializeAsync() => _server.Start(openToNetwork: false);

    public Task DisposeAsync() => _server.Stop();

    public void Dispose()
    {
        _demo.Dispose();
        _http.Dispose();
    }

    [Fact]
    public async Task Refuses_other_host_names()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { Host = "evil.example" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Serves_the_classic_page_unless_the_pro_theme_is_on()
    {
        Assert.Contains("/app.js", await _http.GetStringAsync("/"));
        _server.ProTheme = true;
        Assert.Contains("/pro.js", await _http.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/pro.css")).StatusCode);
    }

    [Fact]
    public async Task Takes_the_game_feed_only_with_the_right_token()
    {
        string Feed(string token) =>
            $$$"""{"auth":{"token":"{{{token}}}"},"map":{"name":"de_nuke","phase":"live","mode":"competitive"}}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsync("/gsi", new StringContent(Feed("x")))).StatusCode);
        Assert.False(_match.Receiving);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsync("/gsi", new StringContent("nonsense"))).StatusCode);
        var good = await _http.PostAsync("/gsi", new StringContent(Feed(AppData.Settings.GameToken)));
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.True(_match.Receiving);
    }

    [Fact]
    public async Task Pairs_a_tablet_and_sends_it_everything()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/art/map/de_nuke")).StatusCode);
        string code = _pairing.NewCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsync("/pair", new StringContent(code))).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/pair") { Content = new StringContent(code) };
        request.Headers.Add("X-Clutch-Pad", "1");
        var answer = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        string cookie = answer.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie);

        using var socket = await Connect(cookie.Split(';')[0], "http://" + Address);
        var seen = new HashSet<string>();
        while (!seen.IsSupersetOf(["version", "game", "voice", "sound"]))
        {
            seen.Add((await Receive(socket)).First().Key);
        }

        await socket.SendAsync("""{"do":"nonsense","id":5}"""u8.ToArray(), WebSocketMessageType.Text, true, default);
        await socket.SendAsync("""{"do":"ping"}"""u8.ToArray(), WebSocketMessageType.Text, true, default);
        while (!seen.Contains("pong"))
        {
            seen.Add((await Receive(socket)).First().Key);
        }
    }

    [Fact]
    public async Task Turns_away_strangers_and_other_sites()
    {
        using var stranger = await Connect("clutchpad=wrong", "http://" + Address);
        await Assert.ThrowsAnyAsync<Exception>(() => Receive(stranger));
        Assert.Equal(4401, (int)stranger.CloseStatus!);
        await Assert.ThrowsAsync<WebSocketException>(() => Connect("clutchpad=wrong", "http://evil.example"));
    }

    private static async Task<ClientWebSocket> Connect(string cookie, string origin)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Cookie", cookie);
        socket.Options.SetRequestHeader("Origin", origin);
        await socket.ConnectAsync(new Uri($"ws://{Address}/live"), default);
        return socket;
    }

    private static async Task<JsonObject> Receive(ClientWebSocket socket)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[65536];
        using var message = new MemoryStream();
        WebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(buffer, limit.Token);
            message.Write(buffer, 0, part.Count);
        }
        while (!part.EndOfMessage);
        return (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(message.ToArray()))!;
    }
}
