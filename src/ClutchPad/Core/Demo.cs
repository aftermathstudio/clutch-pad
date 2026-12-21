using System.Text.Json.Nodes;
using ClutchPad.Audio;
using ClutchPad.Discord;
using ClutchPad.Game;
using ClutchPad.Server;

namespace ClutchPad.Core;

/// <summary>
/// An invented evening, so anyone can see the tablet at work without playing: a full match with a bomb, an MVP round
/// and a win, some older matches and a voice call. It feeds the same code as the real game and saves nothing.
/// </summary>
public sealed class Demo : IDisposable
{
    private const string Me = "1";
    private const string Map = "de_mirage";
    private readonly CancellationTokenSource _stop = new();
    private readonly MatchTracker _match;
    private readonly DemoVoice _voice = new();

    public Demo(IGameArt art, IReadOnlyList<string> premierMaps)
    {
        _match = new MatchTracker(OlderMatches(DateTime.Now), art);
        Sources = new PadSources(_match, _voice, new DemoMixer());
        _match.AsksForSupport = false;
        _match.SetPremierMaps(premierMaps);
        _match.SetGameRunning(true);
        _ = Task.Run(Play);
    }

    public PadSources Sources { get; }

    public void SetPremierMaps(IReadOnlyList<string> maps) => _match.SetPremierMaps(maps);

    public void Dispose() => _stop.Cancel();

    internal static List<SavedMatch> OlderMatches(DateTime now)
    {
        // Map, our score, their score, kills, assists, deaths, MVPs, headshots, and how many minutes ago.
        (string Map, int Us, int Them, int K, int A, int D, int Mvp, int Hs, int Ago)[] matches =
        [
            ("de_nuke", 9, 13, 14, 4, 18, 1, 6, 8800),
            ("de_inferno", 13, 8, 21, 5, 14, 4, 11, 8700),
            ("de_dust2", 13, 11, 24, 3, 19, 3, 10, 7300),
            ("de_mirage", 13, 6, 19, 7, 11, 3, 9, 7200),
            ("de_ancient", 7, 13, 12, 6, 17, 1, 5, 5900),
            ("de_mirage", 13, 10, 22, 4, 16, 4, 12, 5800),
            ("de_anubis", 13, 9, 18, 8, 15, 2, 7, 4400),
            ("de_inferno", 11, 13, 20, 5, 20, 2, 9, 4300),
            ("de_dust2", 13, 4, 23, 2, 9, 5, 13, 2900),
            ("de_mirage", 8, 13, 15, 3, 18, 1, 6, 2800),
            ("de_nuke", 13, 7, 17, 9, 12, 3, 8, 1500),
            ("de_inferno", 13, 5, 25, 4, 10, 6, 14, 1400),
            ("de_dust2", 10, 13, 16, 6, 18, 2, 7, 135),
            ("de_anubis", 13, 8, 20, 5, 13, 3, 10, 90),
            ("de_inferno", 13, 11, 26, 3, 17, 5, 13, 45),
        ];
        return matches
            .Select(m => new SavedMatch
            {
                At = now.AddMinutes(-m.Ago),
                MapId = m.Map,
                Mode = "Competitive",
                Us = m.Us,
                Them = m.Them,
                Kills = m.K,
                Assists = m.A,
                Deaths = m.D,
                Mvps = m.Mvp,
                Headshots = m.Hs,
                KillsSeen = m.K,
            })
            .ToList();
    }

    private async Task Play()
    {
        try
        {
            while (true)
            {
                _match.Feed(new JsonObject { ["player"] = new JsonObject { ["activity"] = "menu" } });
                await Wait(4);
                _match.ReportMatchFound();
                await Wait(6);
                await PlayMatch();
            }
        }
        catch (OperationCanceledException)
        {
            // The demo was closed.
        }
    }

    private async Task PlayMatch()
    {
        // The match is joined at 10 : 8, so it is short enough to watch to the end.
        var scene = new Scene { Us = 10, Them = 8, Kills = 17, Deaths = 12, Mvps = 2 };

        await Round(scene, won: true, bomb: false, mvp: true, money: 5400, flash: true);
        await Round(scene, won: false, bomb: true, mvp: false, money: 2100);
        await Round(scene, won: true, bomb: true, mvp: false, money: 6200);
        await Round(scene, won: true, bomb: false, mvp: true, money: 4350, kills: 3, last: true);
        scene.Phase = "gameover";
        scene.RoundPhase = "over";
        Show(scene);
        await Wait(14);
    }

    private async Task Round(
        Scene scene, bool won, bool bomb, bool mvp, int money, bool flash = false, int kills = 1, bool last = false)
    {
        scene.RoundPhase = "freezetime";
        scene.Bomb = null;
        scene.Winner = null;
        scene.Health = 100;
        scene.Clip = 30;
        scene.RoundKills = scene.RoundHeadshots = 0;
        scene.Money = money;
        Show(scene);
        await Wait(4);

        scene.RoundPhase = "live";
        scene.Money = 1250;
        Show(scene);
        await Wait(4);

        if (flash)
        {
            foreach (int strength in new[] { 255, 255, 200, 120, 50, 0 })
            {
                scene.Flashed = strength;
                Show(scene);
                await Wait(0.5);
            }
        }

        scene.Clip = 22;
        scene.Health = 78;
        for (int i = 0; i < kills; i++)
        {
            scene.AddKill(headshot: mvp || i == 1);
            scene.Clip -= 5;
            Show(scene);
            await Wait(kills > 1 ? 2 : 5);
        }

        _match.ReportDamage(new Dictionary<string, int> { ["Bot A"] = 100, ["Bot B"] = 27 + (kills - 1) * 100, ["Bot C"] = 14 });

        if (bomb)
        {
            scene.Bomb = "planted";
            scene.Clip = 9;
            Show(scene);
            await Wait(4);
        }

        if (won)
        {
            scene.AddKill(headshot: false);
            scene.Losses = 0;
            scene.Us++;
            scene.Played += "C";
            scene.Mvps += mvp ? 1 : 0;
        }
        else
        {
            scene.Health = 0;
            scene.Deaths++;
            Show(scene);
            await Wait(4);
            scene.Them++;
            scene.Losses++;
            scene.Played += "T";
        }

        if (last)
        {
            return;
        }

        scene.RoundPhase = "over";
        scene.Winner = won ? "CT" : "T";
        Show(scene);
        await Wait(5);
    }

    private Task Wait(double seconds) => Task.Delay(TimeSpan.FromSeconds(seconds), _stop.Token);

    private void Show(Scene scene) => _match.Feed(scene.ToMessage());

    private sealed class Scene
    {
        public string Phase { get; set; } = "live";
        public string RoundPhase { get; set; } = "live";
        public string? Bomb { get; set; }
        public string? Winner { get; set; }
        public int Us { get; set; }
        public int Them { get; set; }
        public int Health { get; set; }
        public int Money { get; set; }
        public int Clip { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int Mvps { get; set; }
        public string Played { get; set; } = "";
        public int RoundKills { get; set; }
        public int Flashed { get; set; }
        public int Losses { get; set; }
        public int RoundHeadshots { get; set; }

        public void AddKill(bool headshot)
        {
            Kills++;
            RoundKills++;
            RoundHeadshots += headshot ? 1 : 0;
        }

        public JsonObject ToMessage()
        {
            bool alive = Health > 0;
            return new JsonObject
            {
                ["provider"] = new JsonObject { ["steamid"] = Me },
                ["map"] = new JsonObject
                {
                    ["mode"] = "competitive",
                    ["name"] = Map,
                    ["phase"] = Phase,
                    ["round"] = Us + Them,
                    ["team_ct"] = new JsonObject { ["score"] = Us, ["consecutive_round_losses"] = Losses, ["timeouts_remaining"] = 2 },
                    ["team_t"] = new JsonObject { ["score"] = Them, ["consecutive_round_losses"] = 0, ["timeouts_remaining"] = 3 },
                    ["round_wins"] = RoundWins(),
                },
                ["round"] = new JsonObject { ["phase"] = RoundPhase, ["bomb"] = Bomb, ["win_team"] = Winner },
                ["player"] = new JsonObject
                {
                    ["steamid"] = alive ? Me : "2",
                    ["name"] = alive ? "Riley" : "Jonas",
                    ["team"] = "CT",
                    ["activity"] = "playing",
                    ["state"] = new JsonObject
                    {
                        ["health"] = alive ? Health : 64,
                        ["armor"] = 92,
                        ["helmet"] = true,
                        ["money"] = Money,
                        ["round_kills"] = RoundKills,
                        ["round_killhs"] = RoundHeadshots,
                        ["flashed"] = alive ? Flashed : 0,
                    },
                    ["match_stats"] = alive
                        ? new JsonObject { ["kills"] = Kills, ["assists"] = 5, ["deaths"] = Deaths, ["mvps"] = Mvps }
                        : null,
                    ["weapons"] = new JsonObject
                    {
                        ["weapon_0"] = Weapon("weapon_m4a1_silencer", "Rifle", "active", Clip, 60, "cu_m4a1_hyper_beast"),
                        ["weapon_1"] = Weapon("weapon_usp_silencer", "Pistol", "holstered", 12, 24),
                        ["weapon_2"] = Weapon("weapon_flashbang", "Grenade", "holstered", null, 2),
                        ["weapon_3"] = Weapon("weapon_smokegrenade", "Grenade", "holstered", null, 1),
                        ["weapon_4"] = Weapon("weapon_hegrenade", "Grenade", "holstered", null, 1),
                    },
                },
            };
        }

        private static JsonObject Weapon(string name, string type, string state, int? clip, int reserve, string paintKit = "default")
        {
            var weapon = new JsonObject
            {
                ["name"] = name, ["type"] = type, ["state"] = state, ["ammo_reserve"] = reserve, ["paintkit"] = paintKit,
            };
            if (clip != null)
            {
                weapon["ammo_clip"] = clip;
            }

            return weapon;
        }

        private JsonObject RoundWins()
        {
            // The 18 rounds before the demo starts, then one letter for each round played since.
            var wins = new JsonObject();
            string rounds = "CTTCCCTCTTCC" + "CTTCCT" + Played;
            for (int i = 0; i < rounds.Length; i++)
            {
                wins[(i + 1).ToString()] = rounds[i] == 'C' ? "ct_win_elimination" : "t_win_bomb";
            }

            return wins;
        }
    }

    private sealed class DemoVoice : IVoice
    {
        private readonly List<Friend> _friends =
            [new("1", "Riley"), new("2", "Jonas"), new("3", "Maya"), new("4", "Theo"), new("5", "Zoe") { Muted = true }];

        private bool _muted;
        private bool _deafened;
        private bool _inChannel = true;

        public event Action? Changed;

        public object View() => new
        {
            setUp = true,
            ready = true,
            muted = _muted,
            deafened = _deafened,
            channel = _inChannel ? "Five stack" : null,
            lastChannel = _inChannel ? null : "Five stack",
            people = _friends.Where(_ => _inChannel).Select(f => new
            {
                id = f.Id,
                name = f.Name,
                me = f.Id == Me,
                muted = f.Id == Me ? _muted : f.Muted,
                deafened = f.Id == Me && _deafened,
                speaking = IsSpeaking(f),
                mutedByMe = f.MutedByMe,
                volume = f.Volume,
            }).ToList(),
        };

        public Task<string?> Do(string action, string? personId, int step)
        {
            var friend = _friends.FirstOrDefault(f => f.Id == personId && f.Id != Me);
            switch (action)
            {
                case "mute":
                    _muted = !_muted;
                    break;
                case "deafen":
                    _deafened = !_deafened;
                    break;
                case "leave" or "join":
                    _inChannel = action == "join";
                    break;
                case "volume" when friend != null:
                    friend.Volume = Math.Clamp(friend.Volume + step, 0, 200);
                    break;
                case "mutePerson" when friend != null:
                    friend.MutedByMe = !friend.MutedByMe;
                    break;
            }

            Changed?.Invoke();
            return Task.FromResult<string?>(null);
        }

        /// <summary>One friend after the other talks for a while.</summary>
        private static bool IsSpeaking(Friend friend)
        {
            long turn = Environment.TickCount64 / 2500 % 5;
            return !friend.Muted && !friend.MutedByMe && friend.Id != Me && turn.ToString() == friend.Id;
        }

        private sealed class Friend(string id, string name)
        {
            public string Id => id;
            public string Name => name;
            public bool Muted { get; init; }
            public bool MutedByMe { get; set; }
            public int Volume { get; set; } = 100;
        }
    }

    /// <summary>Sliders that move, but leave the sound of the PC alone.</summary>
    private sealed class DemoMixer : IMixer
    {
        private readonly List<Channel> _channels =
            [new("cs2", "CS2", 80, false), new("Discord", "Discord", 100, false), new(Mixer.Master, "Master", 65, false)];

        private bool _microphoneMuted;

        public IReadOnlyList<Channel> Channels() => [.. _channels];

        public bool? MicrophoneMuted() => _microphoneMuted;

        public void SetVolume(string id, double percent) =>
            Change(id, c => c with { Volume = (int)Math.Clamp(percent, 0, 100), Muted = false });

        public void ToggleMute(string id) => Change(id, c => c with { Muted = !c.Muted });

        public bool ToggleMicrophone()
        {
            _microphoneMuted = !_microphoneMuted;
            return true;
        }

        private void Change(string id, Func<Channel, Channel> change)
        {
            int at = _channels.FindIndex(c => c.Id == id);
            if (at >= 0)
            {
                _channels[at] = change(_channels[at]);
            }
        }
    }
}
