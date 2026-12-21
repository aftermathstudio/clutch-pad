using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace ClutchPad.Discord;

/// <summary>Discord answered a command with an error.</summary>
public sealed class DiscordException(string message) : Exception(message);

/// <summary>
/// The local pipe that the Discord program opens on this PC. Each message is an 8 byte header
/// (kind and length) followed by JSON.
/// </summary>
internal sealed class DiscordPipe : IDisposable
{
    /// <summary>Only the tests use another name.</summary>
    internal static string PipeName { get; set; } = "discord-ipc-";

    private const int MaxMessage = 8_000_000;
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _waiting = new();

    private DiscordPipe(Stream stream) => _stream = stream;

    /// <summary>An event that Discord sent by itself.</summary>
    public event Action<string, JsonObject>? Received;

    private enum Kind
    {
        Handshake = 0,
        Message = 1,
        Close = 2,
        Ping = 3,
        Pong = 4,
    }

    /// <summary>Connects and introduces the application. Throws a TimeoutException when Discord is not open.</summary>
    public static async Task<DiscordPipe> Open(string clientId)
    {
        foreach (string name in Candidates())
        {
            var stream = await Connect(name);
            if (stream == null)
            {
                continue;
            }

            var pipe = new DiscordPipe(stream);
            await pipe.Write(Kind.Handshake, new JsonObject { ["v"] = 1, ["client_id"] = clientId });
            var (kind, hello) = await pipe.Read();
            if (kind != Kind.Message || (string?)hello["evt"] != "READY")
            {
                pipe.Dispose();
                throw new DiscordException("Discord does not know this Client ID.");
            }

            return pipe;
        }

        throw new TimeoutException("Discord is not open.");
    }

    /// <summary>On Windows a named pipe; on Linux a socket in the runtime folder, also for the Flatpak and Snap Discord.</summary>
    private static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows() || PipeName != "discord-ipc-")
        {
            return Enumerable.Range(0, 4).Select(i => PipeName + i);
        }

        string[] roots =
        [
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? $"/run/user/{Environment.GetEnvironmentVariable("UID")}",
            Environment.GetEnvironmentVariable("TMPDIR") ?? "/tmp",
            "/tmp",
        ];
        string[] apps = ["", "app/com.discordapp.Discord", "app/com.discordapp.DiscordCanary", "snap.discord", "snap.discord-canary"];
        return roots.Where(r => r.Length > 0).Distinct()
            .SelectMany(root => apps.Select(app => Path.Combine(root, app)))
            .SelectMany(folder => Enumerable.Range(0, 10).Select(i => Path.Combine(folder, PipeName + i)))
            .Where(File.Exists);
    }

    private static async Task<Stream?> Connect(string name)
    {
        if (OperatingSystem.IsWindows() || !name.StartsWith('/'))
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(300);
                return pipe;
            }
            catch (Exception e) when (e is TimeoutException or IOException)
            {
                await pipe.DisposeAsync();
                return null;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var wait = new CancellationTokenSource(300);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(name), wait.Token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            socket.Dispose();
            return null;
        }
    }

    /// <summary>Reads until Discord closes the pipe.</summary>
    public async Task Listen()
    {
        try
        {
            while (true)
            {
                var (kind, message) = await Read();
                switch (kind)
                {
                    case Kind.Ping:
                        await Write(Kind.Pong, message);
                        break;
                    case Kind.Close:
                        throw new IOException("Discord closed the connection.");
                    case Kind.Message:
                        Handle(message);
                        break;
                }
            }
        }
        finally
        {
            foreach (var waiting in _waiting.Values)
            {
                waiting.TrySetException(new IOException("The connection to Discord is closed."));
            }
        }
    }

    /// <summary>Sends a command and waits for its answer.</summary>
    public async Task<JsonObject> Call(string command, JsonObject? arguments = null, string? ev = null, int seconds = 10)
    {
        string id = Guid.NewGuid().ToString();
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        try
        {
            var message = new JsonObject { ["cmd"] = command, ["args"] = arguments ?? new JsonObject(), ["nonce"] = id };
            if (ev != null)
            {
                message["evt"] = ev;
            }

            await Write(Kind.Message, message);
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(seconds));
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    public void Dispose() => _stream.Dispose();

    private void Handle(JsonObject message)
    {
        string? ev = (string?)message["evt"];
        var data = message["data"] as JsonObject ?? [];
        if ((string?)message["nonce"] is { } id && _waiting.TryGetValue(id, out var waiting))
        {
            if (ev == "ERROR")
            {
                waiting.TrySetException(new DiscordException("Discord: " + (string?)data["message"]));
            }
            else
            {
                waiting.TrySetResult(data);
            }
        }
        else if (ev != null)
        {
            Received?.Invoke(ev, data);
        }
    }

    private async Task Write(Kind kind, JsonObject message)
    {
        byte[] json = Encoding.UTF8.GetBytes(message.ToJsonString());
        var frame = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, (int)kind);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), json.Length);
        json.CopyTo(frame, 8);
        await _writing.WaitAsync();
        try
        {
            await _stream.WriteAsync(frame);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task<(Kind Kind, JsonObject Message)> Read()
    {
        var header = new byte[8];
        await _stream.ReadExactlyAsync(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > MaxMessage)
        {
            throw new IOException("Discord sent something unreadable.");
        }

        var body = new byte[length];
        await _stream.ReadExactlyAsync(body);
        var message = length == 0 ? null : JsonNode.Parse(body) as JsonObject;
        return ((Kind)BinaryPrimitives.ReadInt32LittleEndian(header), message ?? []);
    }
}
