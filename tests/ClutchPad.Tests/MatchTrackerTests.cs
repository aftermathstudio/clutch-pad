using System.Text.Json;
using System.Text.Json.Nodes;
using ClutchPad.Game;

namespace ClutchPad.Tests;

public class MatchTrackerTests
{
    private DateTime _now = new(2026, 1, 10, 20, 0, 0);

    [Fact]
    public void Shows_the_score_from_the_players_side()
    {
        var tracker = Tracker();
        tracker.Feed(Message(ct: 4, t: 7, team: "T"));
        var live = View(tracker)["live"]!;
        Assert.Equal(7, (int)live["us"]!);
        Assert.Equal(4, (int)live["them"]!);
        Assert.Equal("Dust II", (string)live["map"]!);
    }

    [Fact]
    public void Counts_the_round_down_and_stops_at_the_bomb()
    {
        var tracker = Tracker();
        tracker.Feed(Message(round: "freezetime"));
        Assert.Null(View(tracker)["live"]!["secondsLeft"]);
        tracker.Feed(Message(round: "live"));
        _now = _now.AddSeconds(15);
        Assert.Equal(100, (double)View(tracker)["live"]!["secondsLeft"]!);
        tracker.Feed(Message(round: "live", bomb: "planted"));
        var live = View(tracker)["live"]!;
        Assert.Null(live["secondsLeft"]);
        Assert.Equal("Bomb planted", (string)live["status"]!);
    }

    [Fact]
    public void Saves_a_finished_match_once()
    {
        var tracker = Tracker();
        int saved = 0;
        IReadOnlyList<SavedMatch> matches = [];
        tracker.MatchSaved += list => (saved, matches) = (saved + 1, list);
        tracker.Feed(Message(ct: 12, t: 9, kills: 20));
        tracker.Feed(Message(ct: 13, t: 9, kills: 21, phase: "gameover"));
        tracker.Feed(Message(ct: 13, t: 9, kills: 21, phase: "gameover"));
        Assert.Equal(1, saved);
        Assert.Equal((13, 9, 21), (matches[0].Us, matches[0].Them, matches[0].Kills));
        Assert.Equal("win", (string)View(tracker)["live"]!["result"]!);
    }

    [Theory]
    [InlineData("casual")]
    [InlineData("deathmatch")]
    public void Does_not_save_modes_that_do_not_count(string mode)
    {
        var tracker = Tracker();
        tracker.MatchSaved += _ => Assert.Fail("saved");
        tracker.Feed(Message(ct: 8, t: 2, phase: "gameover", mode: mode));
    }

    [Fact]
    public void A_rematch_on_the_same_map_starts_at_zero()
    {
        var tracker = Tracker();
        tracker.Feed(Message(ct: 13, t: 2, kills: 30, roundKills: 2, roundHeadshots: 2, phase: "gameover"));
        tracker.Feed(Message(phase: "warmup", kills: 0));
        tracker.Feed(Message(kills: 1, roundKills: 1));
        Assert.Equal("0%", (string)View(tracker)["live"]!["headshots"]!);
    }

    [Fact]
    public void Adds_up_headshots_over_the_rounds()
    {
        var tracker = Tracker();
        tracker.Feed(Message(ct: 1, kills: 2, roundKills: 2, roundHeadshots: 1));
        tracker.Feed(Message(ct: 2, kills: 2, round: "freezetime"));
        tracker.Feed(Message(ct: 2, kills: 4, roundKills: 2, roundHeadshots: 2));
        Assert.Equal("75%", (string)View(tracker)["live"]!["headshots"]!);
    }

    [Fact]
    public void Keeps_own_numbers_while_watching_a_teammate()
    {
        var tracker = Tracker();
        tracker.Feed(Message(kills: 9));
        var message = Message(kills: 25);
        message["player"]!["steamid"] = "2";
        message["player"]!["name"] = "Jonas";
        tracker.Feed(message);
        var live = View(tracker)["live"]!;
        Assert.Equal(9, (int)live["kills"]!);
        Assert.False((bool)live["alive"]!);
        Assert.Equal("Jonas", (string)live["watching"]!["name"]!);
    }

    [Fact]
    public void Goes_back_to_the_overview_when_the_game_closes_or_falls_silent()
    {
        var tracker = Tracker();
        tracker.Feed(Message());
        Assert.NotNull(View(tracker)["live"]);
        _now = _now.AddMinutes(1);
        Assert.Null(View(tracker)["live"]);
        tracker.Feed(Message());
        tracker.SetGameRunning(false);
        Assert.Null(View(tracker)["live"]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"map":5,"player":[],"round":"x"}""")]
    [InlineData("""{"map":{"name":"de_nuke","team_ct":7,"round_wins":{"x":1}},"player":{"steamid":3,"weapons":{"a":null}}}""")]
    public void Survives_messages_it_does_not_understand(string json)
    {
        var tracker = Tracker();
        tracker.Feed((JsonObject)JsonNode.Parse(json)!);
        View(tracker);
    }

    private static JsonNode View(MatchTracker tracker) =>
        JsonSerializer.SerializeToNode(tracker.View(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private MatchTracker Tracker()
    {
        var tracker = new MatchTracker([], new NoArt(), () => _now);
        tracker.SetGameRunning(true);
        return tracker;
    }

    private static JsonObject Message(
        int ct = 0, int t = 0, string team = "CT", string phase = "live", string round = "live", string? bomb = null,
        string mode = "competitive", int kills = 0, int roundKills = 0, int roundHeadshots = 0) => new()
    {
        ["provider"] = new JsonObject { ["steamid"] = "1" },
        ["map"] = new JsonObject
        {
            ["name"] = "de_dust2",
            ["mode"] = mode,
            ["phase"] = phase,
            ["round"] = ct + t,
            ["team_ct"] = new JsonObject { ["score"] = ct },
            ["team_t"] = new JsonObject { ["score"] = t },
        },
        ["round"] = new JsonObject { ["phase"] = round, ["bomb"] = bomb },
        ["player"] = new JsonObject
        {
            ["steamid"] = "1",
            ["team"] = team,
            ["activity"] = "playing",
            ["state"] = new JsonObject
            {
                ["health"] = 100,
                ["round_kills"] = roundKills,
                ["round_killhs"] = roundHeadshots,
            },
            ["match_stats"] = new JsonObject { ["kills"] = kills },
        },
    };

    private sealed class NoArt : IGameArt
    {
        public string? Find(string kind, string name) => null;
    }
}
