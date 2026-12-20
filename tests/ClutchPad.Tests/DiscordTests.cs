using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClutchPad.Discord;

namespace ClutchPad.Tests;

/// <summary>Runs the voice part against a small stand-in for the Discord program.</summary>
public class DiscordTests
{
    [Fact]
    public async Task Connects_shows_the_call_and_sends_the_taps()
    {
        DiscordPipe.PipeName = "clutchpad-test-" + Guid.NewGuid().ToString("N");
        DiscordVoice.TokenAddress = "http://127.0.0.1:18389/token/";
        using var discord = new FakeDiscord(DiscordPipe.PipeName + "0", DiscordVoice.TokenAddress);
        var voice = new DiscordVoice();
        voice.Start();

        Assert.Null(await voice.Connect("123456789012345678", "a-made-up-secret"));
        var view = View(voice);
        Assert.Equal("Five stack", (string)view["channel"]!);
        Assert.Equal(["Riley", "Jonas"], view["people"]!.AsArray().Select(p => (string)p!["name"]!));
        Assert.True((bool)view["people"]![0]!["me"]!);

        Assert.Null(await voice.Do("mute", null, 0));
        Assert.True((bool)View(voice)["muted"]!);
        Assert.Null(await voice.Do("volume", "2", 10));
        Assert.Equal(90, (int)View(voice)["people"]![1]!["volume"]!);
        Assert.Null(await voice.Do("volume", "1", 10)); // never my own volume
        Assert.DoesNotContain(discord.Commands, c => c.Contains("\"user_id\":\"1\""));

        await discord.Send("SPEAKING_START", """{"user_id":"2"}""");
        await Until(() => (bool)View(voice)["people"]![1]!["speaking"]!);

        Assert.Null(await voice.Do("leave", null, 0));
        await discord.Send("VOICE_CHANNEL_SELECT", "{}");
        await Until(() => View(voice)["channel"] == null);
        Assert.Equal("Five stack", (string)View(voice)["lastChannel"]!);

        voice.Forget();
        Assert.False(voice.IsSetUp);
    }

    private static JsonNode View(DiscordVoice voice) =>
        JsonSerializer.SerializeToNode(voice.View(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    private sealed class FakeDiscord : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly HttpListener _web = new();
        private bool _inChannel = true;

        public FakeDiscord(string pipe, string tokenAddress)
        {
            _pipe = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _web.Prefixes.Add(tokenAddress);
            _web.Start();
            _ = Task.Run(AnswerTokens);
            _ = Task.Run(AnswerCommands);
        }

        public List<string> Commands { get; } = [];

        public void Dispose()
        {
            _pipe.Dispose();
            _web.Close();
        }

        public Task Send(string ev, string data) => Write($$"""{"cmd":"DISPATCH","evt":"{{ev}}","data":{{data}},"nonce":null}""");

        private async Task AnswerTokens()
        {
            var context = await _web.GetContextAsync();
            string form = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
            bool good = form.Contains("redirect_uri=http%3A%2F%2F127.0.0.1&") && form.Contains("code=abc");
            context.Response.StatusCode = good ? 200 : 400;
            context.Response.Close(
                """{"access_token":"token","refresh_token":"again","expires_in":604800}"""u8.ToArray(), false);
        }

        private async Task AnswerCommands()
        {
            await _pipe.WaitForConnectionAsync();
            await Read();
            await Send("READY", "{}");
            while (true)
            {
                var message = await Read();
                string command = (string)message["cmd"]!;
                string data = "{}";
                Commands.Add(message.ToJsonString());
                switch (command)
                {
                    case "AUTHORIZE":
                        data = """{"code":"abc"}""";
                        break;
                    case "AUTHENTICATE":
                        data = """{"user":{"id":"1"}}""";
                        break;
                    case "GET_VOICE_SETTINGS":
                        data = """{"mute":false,"deaf":false}""";
                        break;
                    case "SET_VOICE_SETTINGS":
                        data = """{"mute":true,"deaf":false}""";
                        break;
                    case "SELECT_VOICE_CHANNEL":
                        _inChannel = message["args"]!["channel_id"] != null;
                        break;
                    case "GET_SELECTED_VOICE_CHANNEL":
                        data = _inChannel
                            ? """
                              {"id":"7","guild_id":"8","name":"Five stack","voice_states":[
                               {"nick":"Jonas","volume":80,"mute":false,"user":{"id":"2"},"voice_state":{}},
                               {"nick":"Riley","volume":100,"mute":false,"user":{"id":"1"},"voice_state":{}}]}
                              """
                            : "null";
                        break;
                }

                await Write($$"""{"cmd":"{{command}}","evt":null,"nonce":"{{message["nonce"]}}","data":{{data}}}""");
            }
        }

        private async Task Write(string json)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            var frame = new byte[8 + body.Length];
            frame[0] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
            body.CopyTo(frame, 8);
            await _pipe.WriteAsync(frame);
        }

        private async Task<JsonNode> Read()
        {
            var header = new byte[8];
            await _pipe.ReadExactlyAsync(header);
            var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
            await _pipe.ReadExactlyAsync(body);
            return JsonNode.Parse(body)!;
        }
    }
}
