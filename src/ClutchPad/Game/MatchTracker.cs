using System.Globalization;
using System.Text.Json.Nodes;
using ClutchPad.Core;

namespace ClutchPad.Game;

/// <summary>
/// Follows the matches from what CS2 posts through Game State Integration. A new match starts by itself with a new
/// map, a rematch or a warmup, so an evening of many matches needs no taps.
/// <para>
/// While you play, CS2 only describes you. After you die it describes the teammate you are watching. Players alive,
/// positions and other scoreboards are never sent to a player, and neither is damage.
/// </para>
/// </summary>
public sealed class MatchTracker
{
    private static readonly TimeSpan FeedTimeout = TimeSpan.FromSeconds(40);
    private static readonly HashSet<string> SavedModes = ["competitive", "premier", "scrimcomp2v2"];

    /// <summary>Seconds in a round. The game sends no clock, so it is counted from the start of the round.</summary>
    private static readonly Dictionary<string, int> RoundSeconds = new()
    {
        ["competitive"] = 115,
        ["premier"] = 115,
        ["scrimcomp2v2"] = 90,
        ["casual"] = 135,
    };

    private readonly object _gate = new();
    private readonly List<SavedMatch> _matches;
    private readonly Func<DateTime> _now;
    private readonly IGameArt _art;
    private IReadOnlyList<string> _premierMaps = [];
    private LiveMatch? _live;
    private DateTime _lastFeed;
    private string? _lastMap;

    public MatchTracker(IEnumerable<SavedMatch> matches, IGameArt art, Func<DateTime>? now = null)
    {
        _matches = [.. matches];
        _art = art;
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>Something changed.</summary>
    public event Action? Changed;

    /// <summary>Only the real matches of the player lead to the ask for a coffee, not the demo.</summary>
    public bool AsksForSupport { get; set; } = true;

    /// <summary>Sends the view again, after something outside the match changed it.</summary>
    public void Refresh() => Changed?.Invoke();

    /// <summary>A match has ended. Carries all matches, ready to be stored.</summary>
    public event Action<IReadOnlyList<SavedMatch>>? MatchSaved;

    public bool GameRunning { get; private set; }

    /// <summary>CS2 is open and has been heard recently.</summary>
    public bool Receiving => GameRunning && _now() - _lastFeed < FeedTimeout;

    /// <summary>The maps of the current Premier season.</summary>
    public void SetPremierMaps(IReadOnlyList<string> maps)
    {
        lock (_gate)
        {
            _premierMaps = maps;
        }

        Changed?.Invoke();
    }

    public void SetGameRunning(bool running)
    {
        lock (_gate)
        {
            if (GameRunning == running)
            {
                return;
            }

            GameRunning = running;
            if (!running)
            {
                _live = null;
                _lastFeed = default;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Takes one message of the game.</summary>
    public void Feed(JsonObject message)
    {
        List<SavedMatch>? save = null;
        lock (_gate)
        {
            _lastFeed = _now();
            if (message["map"] is JsonObject map && Text(map["name"]) is { } name)
            {
                var live = UpdateMatch(name, map, message["round"] as JsonObject);
                UpdatePlayer(live, message["player"] as JsonObject, Text((message["provider"] as JsonObject)?["steamid"]));
                if (live.Phase == "gameover" && !live.Saved && live.Team != null && SavedModes.Contains(live.Mode))
                {
                    live.Saved = true;
                    _matches.Add(live.ToSaved(_now()));
                    save = [.. _matches];
                }
            }
            else
            {
                _live = null;
            }
        }

        if (save != null)
        {
            MatchSaved?.Invoke(save);
        }

        Changed?.Invoke();
    }

    /// <summary>Everything the tablet shows about the game.</summary>
    public object View()
    {
        lock (_gate)
        {
            var live = Receiving ? _live : null;
            string? map = _lastMap ?? _matches.LastOrDefault()?.MapId;
            var here = _matches.Where(m => m.MapId == map).ToList();
            return new
            {
                running = GameRunning,
                receiving = Receiving,
                map = Names.Map(map),
                art = map == null ? null : ArtOf(map),
                here = here.Count == 0 ? null : new { wins = Statistics.Wins(here), losses = Statistics.Losses(here) },
                live = live == null ? null : LiveView(live),
                overall = live == null ? Statistics.Overall(_matches) : null,
                maps = live == null ? Statistics.Maps(_matches, _premierMaps, HasPicture) : null,
                support = live == null && AsksForSupport && Support.ShouldAsk(_matches.Count) ? Support.Page : null,
                evening = Statistics.Evening(_matches, _now(), HasPicture),
            };
        }
    }

    private LiveMatch UpdateMatch(string name, JsonObject map, JsonObject? round)
    {
        string phase = Text(map["phase"]) ?? "";
        int ct = Number((map["team_ct"] as JsonObject)?["score"]);
        int t = Number((map["team_t"] as JsonObject)?["score"]);

        bool another = _live == null
            || _live.Map != name
            || (_live.Phase == "gameover" && phase != "gameover")
            || (_live.Phase != "warmup" && phase == "warmup")
            || ct + t < _live.ScoreCt + _live.ScoreT; // the score went back
        if (another)
        {
            _live = new LiveMatch { Map = name };
        }

        var live = _live!;
        string? roundBefore = live.Round;
        live.Phase = phase;
        live.Mode = Text(map["mode"]) ?? "";
        live.RoundsPlayed = Number(map["round"]);
        live.ScoreCt = ct;
        live.ScoreT = t;
        live.Round = Text(round?["phase"]);
        live.Bomb = Text(round?["bomb"]);
        live.RoundWinner = Text(round?["win_team"]);
        _lastMap = Names.MapId(name);

        if (map["round_wins"] is JsonObject wins)
        {
            live.RoundWins = wins
                .Select(w => (Number: int.TryParse(w.Key, out int n) ? n : 0, How: Text(w.Value) ?? ""))
                .Where(w => w.Number > 0)
                .OrderBy(w => w.Number)
                .Select(w => w.How.StartsWith("ct", StringComparison.Ordinal) ? "CT" : w.How.StartsWith('t') ? "T" : "")
                .ToList();
        }

        // Like the game's own clock: it starts with the round and stops when the bomb is planted.
        if (phase != "live" || live.Round != "live" || live.Bomb == "planted")
        {
            live.RoundEnds = null;
        }
        else if (roundBefore == "freezetime" && RoundSeconds.TryGetValue(live.Mode, out int seconds))
        {
            live.RoundEnds ??= _now().AddSeconds(seconds);
        }

        return live;
    }

    private static void UpdatePlayer(LiveMatch live, JsonObject? player, string? ownId)
    {
        var state = player?["state"] as JsonObject;
        bool me = player != null && Text(player["steamid"]) is { } id && id == ownId;
        live.Alive = false;
        live.Watching = null;
        UpdateWeapons(live, player?["weapons"] as JsonObject);

        if (!me)
        {
            if (player != null && Text(player["activity"]) != "menu" && Number(state?["health"]) > 0)
            {
                live.Watching = Text(player["name"]);
                live.WatchingHealth = Number(state?["health"]);
            }

            return;
        }

        live.Team = Text(player!["team"]) ?? live.Team;
        if (player["match_stats"] is JsonObject stats)
        {
            live.Kills = Number(stats["kills"]);
            live.Assists = Number(stats["assists"]);
            live.Deaths = Number(stats["deaths"]);
            live.Mvps = Number(stats["mvps"]);
        }

        if (state == null)
        {
            return;
        }

        live.Health = Number(state["health"]);
        live.Alive = live.Health > 0;
        live.Armor = Number(state["armor"]);
        live.Helmet = state["helmet"] is JsonValue h && h.TryGetValue(out bool helmet) && helmet;
        live.Money = Number(state["money"]);
        if (live.Phase == "live")
        {
            live.CountRoundKills(Number(state["round_kills"]), Number(state["round_killhs"]));
        }
    }

    private static void UpdateWeapons(LiveMatch live, JsonObject? weapons)
    {
        live.InHand = null;
        live.Bag = [];
        foreach (var (_, node) in weapons ?? [])
        {
            if (node is not JsonObject weapon || Text(weapon["name"]) is not { } raw)
            {
                continue;
            }

            string id = Names.WeaponId(raw);
            string type = Text(weapon["type"]) ?? "";
            if (Text(weapon["state"]) is "active" or "reloading")
            {
                int? clip = weapon["ammo_clip"] == null ? null : Number(weapon["ammo_clip"]);
                live.InHand = new Weapon(id, Names.Weapon(id, type), clip, Number(weapon["ammo_reserve"]));
            }

            if (type is "Grenade" or "C4")
            {
                int count = Math.Clamp(Number(weapon["ammo_reserve"]), 1, 2);
                live.Bag.AddRange(Enumerable.Repeat(id, count));
            }
        }

        live.Bag = [.. live.Bag.OrderBy(id => id == "c4" ? 0 : 1)]; // the bomb first
    }

    private object LiveView(LiveMatch live)
    {
        int rounds = live.ScoreCt + live.ScoreT;
        var (status, tone) = Status(live);
        return new
        {
            map = Names.Map(live.Map),
            mode = Names.Mode(live.Mode),
            team = live.Team,
            us = live.Us,
            them = live.Them,
            status,
            tone,
            result = live.Phase == "gameover" && live.HasTeams ? ResultOf(live) : null,
            secondsLeft = live.RoundEnds is { } end
                ? Math.Round(Math.Max(0, (end - _now()).TotalSeconds), 1)
                : (double?)null,
            alive = live.Alive,
            health = live.Health,
            armor = live.Armor,
            helmet = live.Helmet,
            money = live.Money,
            kills = live.Kills,
            assists = live.Assists,
            deaths = live.Deaths,
            mvps = live.Mvps,
            killsPerRound = rounds > 0
                ? (live.Kills / (double)rounds).ToString("0.00", CultureInfo.InvariantCulture)
                : null,
            headshots = Statistics.Percent(live.HeadshotsSeen, live.KillsSeen),
            roundWins = live.RoundWins,
            weapon = live.InHand == null ? null : new
            {
                id = _art.Find("weapon", live.InHand.Id) != null ? live.InHand.Id : null,
                name = live.InHand.Name,
                clip = live.InHand.Clip,
                reserve = live.InHand.Reserve,
            },
            bag = live.Bag.Where(id => _art.Find("weapon", id) != null).ToList(),
            watching = live.Watching == null ? null : new { name = live.Watching, health = live.WatchingHealth },
        };
    }

    private static string ResultOf(LiveMatch live) =>
        live.Us > live.Them ? "win" : live.Us < live.Them ? "loss" : "draw";

    /// <summary>The words beside the score, and how they should look.</summary>
    private static (string Text, string? Tone) Status(LiveMatch live)
    {
        switch (live.Phase)
        {
            case "warmup":
                return ("Warmup", null);
            case "intermission":
                return ("Half-time", null);
            case "gameover" when !live.HasTeams:
                return ("Match over", null);
            case "gameover":
                return ResultOf(live) switch
                {
                    "win" => ("You won", "good"),
                    "loss" => ("You lost", "bad"),
                    _ => ("Draw", null),
                };
        }

        switch (live.Round)
        {
            case "freezetime":
                return ("Buy time", null);
            case "over" when live.RoundWinner == null || live.Team == null:
                return ("Round over", null);
            case "over":
                return live.RoundWinner == live.Team ? ("Round won", "good") : ("Round lost", "bad");
        }

        return live.Bomb == "planted" ? ("Bomb planted", "bomb") : ($"Round {live.RoundsPlayed + 1}", null);
    }

    private object ArtOf(string map) => new
    {
        badge = _art.Find("badge", map) != null ? map : null,
        pictures = Enumerable.Range(0, 10).Select(i => $"{map}_{i}").Prepend(map).Where(HasPicture).ToList(),
        fromAbove = new[] { map, map + "_lower" }.Where(id => _art.Find("overview", id) != null).ToList(),
    };

    private bool HasPicture(string map) => _art.Find("map", map) != null;

    private static int Number(JsonNode? node) => node is JsonValue v
        ? v.TryGetValue(out int whole) ? whole : v.TryGetValue(out double number) ? (int)number : 0
        : 0;

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? text) ? text : null;

    /// <summary>A weapon in the player's hands. Clip is null for knives and grenades.</summary>
    private sealed record Weapon(string Id, string Name, int? Clip, int Reserve);

    /// <summary>The match being played.</summary>
    private sealed class LiveMatch
    {
        private int _roundKills;
        private int _roundHeadshots;
        private int _earlierKills;
        private int _earlierHeadshots;

        public required string Map { get; init; }
        public string Mode { get; set; } = "";
        public string Phase { get; set; } = "";
        public string? Round { get; set; }
        public string? Bomb { get; set; }
        public string? RoundWinner { get; set; }
        public DateTime? RoundEnds { get; set; }
        public int RoundsPlayed { get; set; }
        public int ScoreCt { get; set; }
        public int ScoreT { get; set; }
        public List<string> RoundWins { get; set; } = [];

        public string? Team { get; set; }
        public bool Alive { get; set; }
        public int Health { get; set; }
        public int Armor { get; set; }
        public bool Helmet { get; set; }
        public int Money { get; set; }
        public int Kills { get; set; }
        public int Assists { get; set; }
        public int Deaths { get; set; }
        public int Mvps { get; set; }
        public Weapon? InHand { get; set; }
        public List<string> Bag { get; set; } = [];
        public string? Watching { get; set; }
        public int WatchingHealth { get; set; }
        public bool Saved { get; set; }

        /// <summary>False for deathmatch and the like, where a team score means nothing.</summary>
        public bool HasTeams => Team != null && RoundSeconds.ContainsKey(Mode);

        public int Us => Team == "T" ? ScoreT : ScoreCt;
        public int Them => Team == "T" ? ScoreCt : ScoreT;
        public int KillsSeen => _earlierKills + _roundKills;
        public int HeadshotsSeen => _earlierHeadshots + _roundHeadshots;

        /// <summary>The game only sends headshots per round, so the rounds are added up here.</summary>
        public void CountRoundKills(int kills, int headshots)
        {
            if (kills < _roundKills || headshots < _roundHeadshots)
            {
                _earlierKills += _roundKills;
                _earlierHeadshots += _roundHeadshots;
            }

            _roundKills = kills;
            _roundHeadshots = headshots;
        }

        public SavedMatch ToSaved(DateTime at) => new()
        {
            At = at,
            MapId = Names.MapId(Map),
            Mode = Names.Mode(Mode),
            Us = Us,
            Them = Them,
            Kills = Kills,
            Assists = Assists,
            Deaths = Deaths,
            Mvps = Mvps,
            Headshots = HeadshotsSeen,
            KillsSeen = KillsSeen,
        };
    }
}
