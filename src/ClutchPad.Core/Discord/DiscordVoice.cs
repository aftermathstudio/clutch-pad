using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClutchPad.Core;

namespace ClutchPad.Discord;

/// <summary>The voice call, as the tablet shows it.</summary>
public interface IVoice
{
    event Action? Changed;

    object View();

    /// <summary>Returns null when it worked, else what to tell the player.</summary>
    Task<string?> Do(string action, string? personId, int step);
}

/// <summary>
/// Follows and controls the voice call of the Discord program on this PC. It needs an application that the player
/// makes once in Discord's developer portal, because Discord only opens voice control to an application's own maker.
/// The keys are stored encrypted for the current Windows user.
/// </summary>
public sealed class DiscordVoice : IVoice
{
    public const string DeveloperPage = "https://discord.com/developers/applications";
    public const string RedirectAddress = "http://127.0.0.1";

    private static readonly string[] ChannelEvents =
        ["VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP"];

    /// <summary>Only the tests use another address.</summary>
    internal static string TokenAddress { get; set; } = "https://discord.com/api/oauth2/token";

    private readonly object _gate = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _changingChannel = new(1, 1);
    private readonly List<Person> _people = [];
    private CancellationTokenSource _pause = new();
    private TaskCompletionSource<string?>? _firstConnection;
    private Keys? _keys;
    private DiscordPipe? _pipe;
    private bool _ready;
    private bool _muted;
    private bool _deafened;
    private string? _channel;
    private string? _channelName;
    private string? _me;

    public event Action? Changed;

    /// <summary>The player has connected Discord before.</summary>
    public bool IsSetUp => _keys?.RefreshToken != null;

    public bool IsReady => _ready;

    private static string KeyFile => AppData.PathOf("discord.bin");

    public void Start()
    {
        _keys = LoadKeys();
        _ = Task.Run(Run);
    }

    /// <summary>First connection. Discord asks the player for permission. Returns null when it worked.</summary>
    public async Task<string?> Connect(string clientId, string clientSecret)
    {
        _keys = new Keys { ClientId = clientId, ClientSecret = clientSecret };
        var attempt = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _firstConnection = attempt;
        Restart();

        var first = await Task.WhenAny(attempt.Task, Task.Delay(TimeSpan.FromMinutes(2)));
        string? problem = first == attempt.Task
            ? await attempt.Task
            : "Discord did not answer within two minutes. Look for its window and try again.";
        _firstConnection = null;
        if (problem != null)
        {
            _keys = LoadKeys();
            Restart();
        }

        Changed?.Invoke();
        return problem;
    }

    public void Forget()
    {
        _keys = null;
        File.Delete(KeyFile);
        Restart();
        Changed?.Invoke();
    }

    public object View()
    {
        lock (_gate)
        {
            return new
            {
                setUp = IsSetUp,
                ready = _ready,
                muted = _muted,
                deafened = _deafened,
                channel = _channel == null ? null : _channelName,
                lastChannel = _channel == null && _keys?.LastChannel != null ? _keys.LastChannelName : null,
                people = _people
                    .OrderBy(p => p.Id == _me ? 0 : 1)
                    .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new
                    {
                        id = p.Id,
                        name = p.Name,
                        me = p.Id == _me,
                        muted = p.Muted,
                        deafened = p.Deafened,
                        speaking = p.Speaking,
                        mutedByMe = p.MutedByMe,
                        volume = p.Volume,
                    })
                    .ToList(),
            };
        }
    }

    public async Task<string?> Do(string action, string? personId, int step)
    {
        if (!_ready || _pipe is not { } pipe)
        {
            return "Discord is not connected";
        }

        try
        {
            switch (action)
            {
                case "mute":
                    ReadSettings(await pipe.Call("SET_VOICE_SETTINGS", new JsonObject { ["mute"] = !_muted }));
                    break;
                case "deafen":
                    ReadSettings(await pipe.Call("SET_VOICE_SETTINGS", new JsonObject { ["deaf"] = !_deafened }));
                    break;
                case "leave":
                    await pipe.Call("SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = null });
                    break;
                case "join" when _keys?.LastChannel != null:
                    await pipe.Call(
                        "SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = _keys.LastChannel }, seconds: 20);
                    break;
                case "volume" or "mutePerson":
                    await ChangePerson(pipe, action, personId, step);
                    break;
            }

            Changed?.Invoke();
            return null;
        }
        catch (DiscordException e)
        {
            return e.Message;
        }
        catch (Exception e) when (e is IOException or TimeoutException or ObjectDisposedException)
        {
            AppData.Log("Discord action: " + e.Message);
            return "Discord did not answer";
        }
    }

    private async Task ChangePerson(DiscordPipe pipe, string action, string? personId, int step)
    {
        Person? person;
        lock (_gate)
        {
            person = _people.FirstOrDefault(p => p.Id == personId && p.Id != _me);
        }

        if (person == null)
        {
            return;
        }

        int volume = Math.Clamp(person.Volume + Math.Clamp(step, -10, 10), 0, 200);
        bool muted = !person.MutedByMe;
        var change = new JsonObject { ["user_id"] = person.Id };
        if (action == "volume")
        {
            change["volume"] = volume;
        }
        else
        {
            change["mute"] = muted;
        }

        await pipe.Call("SET_USER_VOICE_SETTINGS", change);
        lock (_gate)
        {
            if (action == "volume")
            {
                person.Volume = volume;
            }
            else
            {
                person.MutedByMe = muted;
            }
        }
    }

    /// <summary>Stays connected for as long as the app runs, and tries again when Discord is opened later.</summary>
    private async Task Run()
    {
        while (true)
        {
            var pause = _pause.Token;
            var attempt = _firstConnection;
            if (_keys != null && (attempt != null || _keys.RefreshToken != null))
            {
                try
                {
                    await Session(attempt);
                }
                catch (Exception e) when (e is IOException or TimeoutException or ObjectDisposedException)
                {
                    if (!pause.IsCancellationRequested)
                    {
                        attempt?.TrySetResult("Discord did not answer. Is the Discord program open on this PC?");
                    }
                }
                catch (Exception e)
                {
                    AppData.Log("Discord: " + e.Message);
                    attempt?.TrySetResult(e is DiscordException ? e.Message : "Discord could not be reached.");
                }
            }

            _ready = false;
            _pipe?.Dispose();
            _pipe = null;
            lock (_gate)
            {
                _people.Clear();
                _channel = null;
            }

            Changed?.Invoke();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), pause);
            }
            catch (OperationCanceledException)
            {
                // Something changed, so try again at once.
            }
        }
    }

    private async Task Session(TaskCompletionSource<string?>? attempt)
    {
        var keys = _keys!;
        var pipe = _pipe = await DiscordPipe.Open(keys.ClientId);
        pipe.Received += OnEvent;
        var listening = pipe.Listen();

        if (attempt != null)
        {
            var permission = await pipe.Call(
                "AUTHORIZE",
                new JsonObject
                {
                    ["client_id"] = keys.ClientId,
                    ["scopes"] = new JsonArray("rpc", "rpc.voice.read", "rpc.voice.write"),
                },
                seconds: 110);
            await SignIn(keys, new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = (string)permission["code"]!,
                ["redirect_uri"] = RedirectAddress,
            });
        }
        else if (DateTime.UtcNow > keys.ValidUntil)
        {
            await SignIn(keys, new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = keys.RefreshToken!,
            });
        }

        var account = await pipe.Call("AUTHENTICATE", new JsonObject { ["access_token"] = keys.AccessToken });
        _me = (string?)account["user"]?["id"];
        ReadSettings(await pipe.Call("GET_VOICE_SETTINGS"));
        await pipe.Call("SUBSCRIBE", ev: "VOICE_SETTINGS_UPDATE");
        await pipe.Call("SUBSCRIBE", ev: "VOICE_CHANNEL_SELECT");
        await ReadChannel(pipe);
        _ready = true;
        attempt?.TrySetResult(null);
        Changed?.Invoke();
        await listening;
    }

    private async Task SignIn(Keys keys, Dictionary<string, string> form)
    {
        form["client_id"] = keys.ClientId;
        form["client_secret"] = keys.ClientSecret;
        using var answer = await _http.PostAsync(TokenAddress, new FormUrlEncodedContent(form));
        if (!answer.IsSuccessStatusCode)
        {
            if ((int)answer.StatusCode is 400 or 401 && form["grant_type"] == "refresh_token")
            {
                keys.RefreshToken = null; // the permission was withdrawn: it has to be connected again
                SaveKeys(keys);
            }

            throw new DiscordException("Discord refused the sign-in. Check the Client Secret and the redirect address.");
        }

        var tokens = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;
        keys.AccessToken = (string?)tokens["access_token"];
        keys.RefreshToken = (string?)tokens["refresh_token"];
        keys.ValidUntil = DateTime.UtcNow.AddSeconds((int)tokens["expires_in"]! - 3600);
        SaveKeys(keys);
    }

    private void OnEvent(string name, JsonObject data)
    {
        switch (name)
        {
            case "VOICE_SETTINGS_UPDATE":
                ReadSettings(data);
                break;
            case "VOICE_CHANNEL_SELECT":
                _ = Task.Run(ChannelChanged);
                return;
            case "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE":
                lock (_gate)
                {
                    ReadPerson(data);
                }

                break;
            case "VOICE_STATE_DELETE":
                lock (_gate)
                {
                    _people.RemoveAll(p => p.Id == (string?)data["user"]?["id"]);
                }

                break;
            case "SPEAKING_START" or "SPEAKING_STOP":
                lock (_gate)
                {
                    if (_people.FirstOrDefault(p => p.Id == (string?)data["user_id"]) is { } person)
                    {
                        person.Speaking = name == "SPEAKING_START";
                    }
                }

                break;
        }

        Changed?.Invoke();
    }

    private async Task ChannelChanged()
    {
        try
        {
            if (_pipe is { } pipe)
            {
                await ReadChannel(pipe);
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or DiscordException or ObjectDisposedException)
        {
            AppData.Log("Discord channel: " + e.Message);
        }

        Changed?.Invoke();
    }

    private async Task ReadChannel(DiscordPipe pipe)
    {
        await _changingChannel.WaitAsync();
        try
        {
            var channel = await pipe.Call("GET_SELECTED_VOICE_CHANNEL");
            string? before = _channel;
            string? now = (string?)channel["id"];
            if (before != null && before != now)
            {
                foreach (string ev in ChannelEvents)
                {
                    try
                    {
                        await pipe.Call("UNSUBSCRIBE", new JsonObject { ["channel_id"] = before }, ev);
                    }
                    catch (DiscordException)
                    {
                        // Already gone.
                    }
                }
            }

            lock (_gate)
            {
                _people.Clear();
                _channel = now;
                _channelName = (string?)channel["name"] is { Length: > 0 } name ? name : "Call";
                foreach (var state in channel["voice_states"] as JsonArray ?? [])
                {
                    if (state is JsonObject person)
                    {
                        ReadPerson(person);
                    }
                }
            }

            if (now == null || now == before)
            {
                return;
            }

            foreach (string ev in ChannelEvents)
            {
                await pipe.Call("SUBSCRIBE", new JsonObject { ["channel_id"] = now }, ev);
            }

            // Remembered for the Join button. Private calls cannot be joined this way.
            if (_keys != null && channel["guild_id"] != null)
            {
                _keys.LastChannel = now;
                _keys.LastChannelName = _channelName;
                SaveKeys(_keys);
            }
        }
        finally
        {
            _changingChannel.Release();
        }
    }

    private void ReadSettings(JsonObject data)
    {
        _muted = data["mute"] == null ? _muted : Flag(data["mute"]);
        _deafened = data["deaf"] == null ? _deafened : Flag(data["deaf"]);
    }

    private void ReadPerson(JsonObject data)
    {
        if ((string?)data["user"]?["id"] is not { } id)
        {
            return;
        }

        var person = _people.FirstOrDefault(p => p.Id == id);
        if (person == null)
        {
            _people.Add(person = new Person { Id = id });
        }

        var user = data["user"]!;
        person.Name = (string?)data["nick"] ?? (string?)user["global_name"] ?? (string?)user["username"] ?? "?";
        var state = data["voice_state"];
        person.Muted = Flag(state?["mute"]) || Flag(state?["self_mute"]);
        person.Deafened = Flag(state?["deaf"]) || Flag(state?["self_deaf"]);
        person.MutedByMe = data["mute"] == null ? person.MutedByMe : Flag(data["mute"]);
        if (data["volume"] is JsonValue volume && volume.TryGetValue(out double percent))
        {
            person.Volume = (int)Math.Round(percent);
        }

        if (person.Muted)
        {
            person.Speaking = false;
        }
    }

    private static bool Flag(JsonNode? node) => node is JsonValue v && v.TryGetValue(out bool flag) && flag;

    private void Restart()
    {
        var old = _pause;
        _pause = new CancellationTokenSource();
        _pipe?.Dispose();
        old.Cancel();
    }

    private static Keys? LoadKeys()
    {
        try
        {
            return File.Exists(KeyFile) ? JsonSerializer.Deserialize<Keys>(Unlock(File.ReadAllBytes(KeyFile))) : null;
        }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException)
        {
            AppData.Log("The Discord keys could not be read: " + e.Message);
            return null;
        }
    }

    private static void SaveKeys(Keys keys)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(keys);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(KeyFile, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
            return;
        }

        // Linux has no store that every desktop shares, so the file is readable by this user only.
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using (var file = new FileStream(KeyFile, options))
        {
            file.Write(plain);
        }

        File.SetUnixFileMode(KeyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static byte[] Unlock(byte[] stored) => OperatingSystem.IsWindows()
        ? ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser)
        : stored;

    private sealed class Keys
    {
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public DateTime ValidUntil { get; set; }
        public string? LastChannel { get; set; }
        public string? LastChannelName { get; set; }
    }

    private sealed class Person
    {
        public required string Id { get; init; }
        public string Name { get; set; } = "?";
        public bool Muted { get; set; }
        public bool Deafened { get; set; }
        public bool Speaking { get; set; }
        public bool MutedByMe { get; set; }
        public int Volume { get; set; } = 100;
    }
}
