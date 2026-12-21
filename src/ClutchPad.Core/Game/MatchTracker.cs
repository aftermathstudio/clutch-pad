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
    private DateTime? _matchFound;

    /// <summary>The time CS2 gives to accept a match.</summary>
    private static readonly TimeSpan AcceptTime = TimeSpan.FromSeconds(20);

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

    /// <summary>
    /// CS2 has found a match and shows the button to accept it. Known from its console log, so only with -condebug.
    /// </summary>
    public void ReportMatchFound()
    {
        lock (_gate)
        {
            _matchFound = _now();
        }

        Changed?.Invoke();
    }

    /// <summary>Everyone accepted the found match: the alert on the tablet ends.</summary>
    public void ReportMatchAccepted()
    {
        lock (_gate)
        {
            if (_matchFound == null)
            {
                return;
            }

            _matchFound = null;
        }

        Changed?.Invoke();
    }

    /// <summary>The damage you did this round, per player hit, as CS2 writes it in its console log.</summary>
    public void ReportDamage(IReadOnlyDictionary<string, int> given)
    {
        lock (_gate)
        {
            if (_live == null || !_live.HasTeams)
            {
                return;
            }

            // The game writes the report when you die and again later, so it replaces what was known of the round.
            _live.Damage[_live.ReportedRound] = given.Values.Sum(d => Math.Clamp(d, 0, 100));
        }

        Changed?.Invoke();
    }

    /// <summary>How many saved matches were played on a map.</summary>
    public int CountOn(string mapId)
    {
        lock (_gate)
        {
            return _matches.Count(m => m.MapId == mapId);
        }
    }

    /// <summary>A picture of a finished match was made for sharing.</summary>
    public void SetCard(DateTime at, string card)
    {
        List<SavedMatch>? save = null;
        lock (_gate)
        {
            int index = _matches.FindLastIndex(m => m.At == at);
            if (index >= 0)
            {
                _matches[index] = _matches[index] with { Card = card };
                save = [.. _matches];
            }
        }

        if (save != null)
        {
            MatchSaved?.Invoke(save);
            Changed?.Invoke();
        }
    }

    /// <summary>A match has ended, and the one just finished. Carries all matches, ready to be stored.</summary>
    public event Action<SavedMatch>? MatchFinished;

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
        SavedMatch? finished = null;
        lock (_gate)
        {
            _lastFeed = _now();
            if (message["map"] is JsonObject map && Text(map["name"]) is { } name)
            {
                _matchFound = null; // the match was accepted and is loading
                var live = UpdateMatch(name, map, message["round"] as JsonObject);
                UpdatePlayer(live, message["player"] as JsonObject, Text((message["provider"] as JsonObject)?["steamid"]));
                live.Everyone = message["allplayers"] as JsonObject;
                if (live.Phase == "gameover" && !live.Saved && live.Team != null && SavedModes.Contains(live.Mode))
                {
                    live.Saved = true;
                    finished = live.ToSaved(_now());
                    _matches.Add(finished);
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
            MatchFinished?.Invoke(finished!);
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
                matchFound = MatchFoundLeft(),
                overall = live == null ? Statistics.Overall(_matches) : null,
                callouts = live == null ? CalloutMaps() : null,
                maps = live == null ? Statistics.Maps(_matches, _premierMaps, HasPicture) : null,
                support = live == null && AsksForSupport && Support.ShouldAsk(_matches.Count) ? Support.Page : null,
                evening = Statistics.Evening(_matches, _now(), HasPicture),
            };
        }
    }

    /// <summary>Seconds left to accept a match that was found, or null.</summary>
    private double? MatchFoundLeft()
    {
        if (_matchFound is not { } found || _now() - found > AcceptTime)
        {
            return null;
        }

        return Math.Round((AcceptTime - (_now() - found)).TotalSeconds, 1);
    }

    /// <summary>The maps whose areas are known: this season's first.</summary>
    private List<object> CalloutMaps()
    {
        var places = _art.Info.Places;
        return places.Keys
            .OrderBy(id => _premierMaps.Contains(id) ? 0 : 1)
            .ThenBy(id => id, StringComparer.Ordinal)
            .Where(id => _art.Find("overview", id) != null)
            .Select(id => (object)new { id, name = Names.Map(id), premier = _premierMaps.Contains(id) })
            .ToList();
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
        live.LossesCt = Number((map["team_ct"] as JsonObject)?["consecutive_round_losses"]);
        live.LossesT = Number((map["team_t"] as JsonObject)?["consecutive_round_losses"]);
        live.TimeoutsCt = (map["team_ct"] as JsonObject)?["timeouts_remaining"] is { } tc ? Number(tc) : null;
        live.TimeoutsT = (map["team_t"] as JsonObject)?["timeouts_remaining"] is { } tt ? Number(tt) : null;
        live.TeamNameCt = Text((map["team_ct"] as JsonObject)?["name"]);
        live.TeamNameT = Text((map["team_t"] as JsonObject)?["name"]);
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
        live.Flashed = live.Smoked = live.Burning = 0;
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
        live.Flashed = Number(state["flashed"]);
        live.Smoked = Number(state["smoked"]);
        live.Burning = Number(state["burning"]);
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
                live.InHand = new Weapon(id, Names.Weapon(id, type), clip, Number(weapon["ammo_reserve"]), Text(weapon["paintkit"]));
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
                skin = _art.Info.Skin(live.InHand.PaintKit),
                clip = live.InHand.Clip,
                reserve = live.InHand.Reserve,
            },
            bag = live.Bag.Where(id => _art.Find("weapon", id) != null).ToList(),
            watching = live.Watching == null ? null : new { name = live.Watching, health = live.WatchingHealth },
            roundKills = live.RoundKills,
            bestRound = live.BestRound,
            damage = live.Damage.Count == 0 ? (int?)null : live.Damage.Values.Sum(),
            roundDamage = live.Damage.TryGetValue(live.ReportedRound, out int now) ? now : (int?)null,
            adr = live.Adr?.ToString(CultureInfo.InvariantCulture),
            advice = Economy.Advice(live.Mode, live.Round, live.RoundsPlayed, live.Team, live.Money, live.OurLosses, live.Us, live.Them, live.Alive),
            situation = Economy.Situation(live.Mode, live.Phase, live.Round, live.ScoreCt + live.ScoreT, live.Us, live.Them, live.OurTimeouts),
            effects = live.Alive && (live.Flashed + live.Smoked + live.Burning) > 0
                ? new { flashed = live.Flashed / 255.0, smoked = live.Smoked / 255.0, burning = live.Burning / 255.0 }
                : null,
            broadcast = Broadcast(live),
        };
    }

    /// <summary>
    /// When you watch a match (GOTV, a demo or as a spectator), CS2 describes all ten players, with their places on
    /// the map. It never does so for a match you play in.
    /// </summary>
    private object? Broadcast(LiveMatch live)
    {
        if (live.Everyone is not { Count: > 0 } everyone)
        {
            return null;
        }

        string id = Names.MapId(live.Map);
        var radar = _art.Info.Radars.GetValueOrDefault(id);
        var players = everyone
            .Select(p => (Id: p.Key, Player: p.Value as JsonObject))
            .Where(p => p.Player != null)
            .Select(p => PlayerOf(p.Id, p.Player!, radar))
            .ToList();
        object Team(string side, int score, string? name) => new
        {
            side,
            score,
            name = name ?? (side == "CT" ? "Counter-Terrorists" : "Terrorists"),
            players = players.Where(p => p.Team == side).OrderBy(p => p.Slot).Select(p => p.View).ToList(),
        };

        return new
        {
            radar = radar == null || _art.Find("overview", id) == null ? null : id,
            lower = radar?.LowerCrop != null && _art.Find("overview", id + "_lower") != null,
            teams = new[] { Team("CT", live.ScoreCt, live.TeamNameCt), Team("T", live.ScoreT, live.TeamNameT) },
        };
    }

    private (string Team, int Slot, object View) PlayerOf(string id, JsonObject player, Radar? radar)
    {
        var state = player["state"] as JsonObject;
        var stats = player["match_stats"] as JsonObject;
        string? weapon = null;
        foreach (var (_, node) in player["weapons"] as JsonObject ?? [])
        {
            if (node is JsonObject w && Text(w["state"]) is "active" or "reloading" && Text(w["name"]) is { } raw)
            {
                string wid = Names.WeaponId(raw);
                weapon = Names.Weapon(wid, Text(w["type"]) ?? "");
            }
        }

        object? spot = null;
        if (radar != null && Text(player["position"]) is { } position
            && position.Split(',') is { Length: 3 } xyz
            && xyz.Select(v => double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN).ToArray() is { } c
            && !c.Any(double.IsNaN))
        {
            var (x, y, lower) = radar.Locate(c[0], c[1], c[2]);
            spot = new { x = Math.Round(x, 4), y = Math.Round(y, 4), lower };
        }

        int health = Number(state?["health"]);
        return (Text(player["team"]) ?? "", Number(player["observer_slot"]), new
        {
            id,
            name = Text(player["name"]) ?? "",
            health,
            armor = Number(state?["armor"]),
            money = Number(state?["money"]),
            kills = Number(stats?["kills"]),
            assists = Number(stats?["assists"]),
            deaths = Number(stats?["deaths"]),
            weapon,
            alive = health > 0,
            spot,
        });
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
    private sealed record Weapon(string Id, string Name, int? Clip, int Reserve, string? PaintKit = null);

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
        public int LossesCt { get; set; }
        public int LossesT { get; set; }
        public int? TimeoutsCt { get; set; }
        public int? TimeoutsT { get; set; }
        public string? TeamNameCt { get; set; }
        public string? TeamNameT { get; set; }
        public int Flashed { get; set; }
        public int Smoked { get; set; }
        public int Burning { get; set; }
        public JsonObject? Everyone { get; set; }

        /// <summary>Damage done in each round, from the console log of the game.</summary>
        public Dictionary<int, int> Damage { get; } = [];
        public int RoundKills => _roundKills;

        /// <summary>Damage a round, counted from the first round the log reported, or null.</summary>
        public int? Adr => DamageRounds > 0 ? (int)Math.Round(Damage.Values.Sum() / (double)DamageRounds) : null;

        /// <summary>The rounds since the console log first reported damage in this match.</summary>
        public int DamageRounds => Damage.Count == 0
            ? 0
            : Math.Max(1, ScoreCt + ScoreT - Damage.Keys.Min() + (Damage.ContainsKey(ScoreCt + ScoreT) ? 1 : 0));

        /// <summary>The round a damage report belongs to: after a round ends, the score already counts it.</summary>
        public int ReportedRound => Math.Max(0, ScoreCt + ScoreT - (Round is "freezetime" or "over" ? 1 : 0));
        public int BestRound { get; private set; }
        public int OurLosses => Team == "T" ? LossesT : LossesCt;
        public int? OurTimeouts => Team == "T" ? TimeoutsT : TimeoutsCt;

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
            BestRound = Math.Max(BestRound, kills);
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
            BestRound = BestRound,
            Damage = Damage.Count == 0 ? null : Damage.Values.Sum(),
            Rounds = Damage.Count == 0 ? ScoreCt + ScoreT : DamageRounds,
        };
    }
}
