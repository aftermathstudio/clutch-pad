using System.Text.Json;
using System.Text.Json.Nodes;
using ClutchPad.Game;

namespace ClutchPad.Tests;

public class ExtrasTests
{
    private static string Json(object? value) => JsonSerializer.Serialize(value);

    [Theory]
    [InlineData(0, 1400)]
    [InlineData(1, 1900)]
    [InlineData(4, 3400)]
    [InlineData(9, 3400)]
    public void Loss_bonus_grows_to_its_cap(int losses, int bonus) => Assert.Equal(bonus, Economy.BonusAfterLoss(losses));

    [Fact]
    public void Buy_tips_follow_the_money_and_the_round()
    {
        string Tip(int played, int money, int losses = 0, int them = 3) =>
            Json(Economy.Advice("premier", "freezetime", played, "CT", money, losses, 5, them, alive: true));

        Assert.Contains("Pistol round", Tip(0, 800));
        Assert.Contains("Pistol round", Tip(12, 800));
        Assert.Contains("Spend it all", Tip(11, 3000));
        Assert.Contains("Full buy", Tip(5, 6000));
        Assert.Contains("Save", Tip(5, 3000, losses: 2)); // 3000 + 2400 is a full buy next round
        Assert.Contains("Force buy", Tip(5, 2600, losses: 0)); // 2600 + 1400 is not
        Assert.Contains("Their match point", Tip(5, 3000, them: 12));
        Assert.Null(Economy.Advice("premier", "live", 5, "CT", 6000, 0, 5, 3, alive: true));
        Assert.Null(Economy.Advice("casual", "freezetime", 5, "CT", 6000, 0, 5, 3, alive: true));
    }

    [Fact]
    public void Notes_on_the_match_point_and_overtime()
    {
        Assert.Contains("Match point", Economy.Situation("premier", "live", "live", 20, 12, 8, null));
        Assert.Contains("Their match point", Economy.Situation("premier", "live", "live", 20, 8, 12, null));
        Assert.Contains("Last round of the half", Economy.Situation("premier", "live", "freezetime", 11, 6, 5, 2));
        Assert.Contains("2 timeouts left", Economy.Situation("premier", "live", "freezetime", 11, 6, 5, 2));
        var overtime = Economy.Situation("premier", "live", "live", 24, 12, 12, null);
        Assert.Contains("Overtime 1", overtime);
        Assert.DoesNotContain("Match point", overtime);
        Assert.Contains("Overtime 2", Economy.Situation("premier", "live", "live", 30, 15, 15, null));
        Assert.Contains("Their match point", Economy.Situation("premier", "live", "live", 29, 14, 15, null));
        Assert.Equal(["Sides switch"], Economy.Situation("premier", "intermission", "over", 12, 7, 5, 2));
    }

    [Fact]
    public void Reads_match_found_and_damage_from_the_console_log()
    {
        var log = new ConsoleLog();
        int found = 0;
        var reports = new List<IReadOnlyDictionary<string, int>>();
        log.MatchFound += () => found++;
        log.DamageReported += reports.Add;
        log.Take("12/20 21:04:11  Server confirmed all players\n12/20 21:06:");
        log.Take("40  Player: Riley - Damage Given\n-------------------------\n");
        log.Take("Damage Given to \"Bot A\" - 108 in 3 hits\nDamage Given to \"Bot B\" - 27 in 1 hit\n");
        log.Take("Player: Riley - Damage Taken\nDamage Taken from \"Bot C\" - 100 in 4 hits\nSomething else\n");
        Assert.Equal(1, found);
        var report = Assert.Single(reports);
        Assert.Equal(108, report["Bot A"]);
        Assert.Equal(27, report["Bot B"]);
    }

    /// <summary>The lines of a real Premier match (2026-12-21), shortened: found, everyone accepted, map vote, loading.</summary>
    [Fact]
    public void Shows_match_found_once_and_ends_it_when_everyone_accepted()
    {
        var log = new ConsoleLog();
        var events = new List<string>();
        log.MatchFound += () => events.Add("found");
        log.MatchAccepted += () => events.Add("accepted");
        log.Take("""
            12/21 10:52:19 [Client] CheckServerReservation: 1 @ =[A:1:1046790146:53167] (1 conn)
            12/21 10:52:20 [Client] Server is awaiting players =[A:1:1046790146:53167] [1] v14202 t1029604036 (1, 10): 7 player(s) pending
            12/21 10:52:20 [Client] Server confirmed all players =[A:1:1046790146:53167] [1] v14202 t1029604036 (1, 10)
            12/21 10:52:26 [Client] Server is awaiting players =[A:1:1046790146:53167] [2] v14202 t4104987538 (2, 10): 1 player(s) pending
            12/21 10:52:29 [Client] Server confirmed all players =[A:1:1046790146:53167] [2] v14202 t4104987538 (2, 10)
            12/21 10:52:30 [Client] Server confirmed all players =[A:1:1046790146:53167] [2] v14202 t248654904 (2, 10)
            12/21 10:53:26 [Client] Server confirmed all players =[A:1:1046790146:53167] [3] v14202 t3771859238 (3, 10)
            12/21 10:53:26 ChangeGameUIState: CSGO_GAME_UI_STATE_MAINMENU -> CSGO_GAME_UI_STATE_LOADINGSCREEN
            12/21 10:53:32 ChangeGameUIState: CSGO_GAME_UI_STATE_LOADINGSCREEN -> CSGO_GAME_UI_STATE_INGAME

            """.Replace("\r\n", "\n"));
        Assert.Equal(["found", "accepted", "accepted", "accepted", "accepted"], events);
    }

    [Fact]
    public void Reads_the_update_of_steam()
    {
        Assert.Null(SteamInfo.ParseUpdate("\"StateFlags\"\t\t\"4\""));
        string updating = Json(SteamInfo.ParseUpdate(
            "\"StateFlags\" \"1026\" \"BytesToDownload\" \"1000\" \"BytesDownloaded\" \"450\" \"BytesToStage\" \"0\" \"BytesStaged\" \"0\""));
        Assert.Contains("0.45", updating);
        Assert.Contains("\"paused\":false", updating);
    }
}
