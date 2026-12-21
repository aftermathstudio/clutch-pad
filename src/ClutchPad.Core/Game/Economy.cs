using System.Globalization;

namespace ClutchPad.Game;

/// <summary>
/// A plain buy tip from your own money and your team's losing streak, and the state of the match: match point,
/// overtime, the last round of a half. Nothing here is hidden in the game: the game shows the same money and the
/// loss bonus on its own screens. The numbers are CS2's competitive settings (gamemode_competitive.cfg).
/// </summary>
public static class Economy
{
    private const int LossBonus = 1400;
    private const int LossBonusStep = 500;
    private const int MaxLossBonus = 3400;
    private const int OvertimeHalf = 3;

    /// <summary>What a rifle, armor with helmet and a few grenades cost, per side. A defuse kit on CT.</summary>
    private static readonly Dictionary<string, int> FullBuy = new() { ["CT"] = 5000, ["T"] = 4300 };

    /// <summary>Rounds in a regular match, per mode. Modes not listed get no tips.</summary>
    private static readonly Dictionary<string, int> Rounds = new()
    {
        ["competitive"] = 24,
        ["premier"] = 24,
        ["scrimcomp2v2"] = 16,
    };

    /// <summary>The money you get after a lost round, after the given number of losses in a row before it.</summary>
    public static int BonusAfterLoss(int lossesBefore) =>
        Math.Min(MaxLossBonus, LossBonus + LossBonusStep * Math.Max(0, lossesBefore));

    /// <summary>A short tip during buy time, or null outside of it.</summary>
    public static object? Advice(
        string mode, string? round, int played, string? team, int money, int losses, int us, int them, bool alive)
    {
        if (round != "freezetime" || team == null || !alive || !Rounds.TryGetValue(mode, out int length)
            || !FullBuy.TryGetValue(team, out int full))
        {
            return null;
        }

        int half = length / 2;
        int next = played + 1; // the round about to start, counted from 1
        if (next == 1 || next == half + 1)
        {
            return Tip("Pistol round", "Armor or a better pistol, and a grenade");
        }

        if (played >= length)
        {
            // Each half of overtime starts with money for a full buy.
            int inHalf = (played - length) % OvertimeHalf;
            return inHalf == 0
                ? Tip("Full buy", "Each half of overtime starts with money for it")
                : inHalf == OvertimeHalf - 1 ? Tip("Spend it all", "Last round of the overtime half") : FullOrTip(money, full);
        }

        if (next == half || next == length)
        {
            return Tip("Spend it all", next == half ? "Last round of the half, the money is reset after it" : "Last round");
        }

        if (them == Target(length, played) - 1)
        {
            return Tip(money >= full ? "Full buy" : "Force buy", "Their match point: a saved weapon is worth nothing after");
        }

        return FullOrTip(money, full, BonusAfterLoss(losses));
    }

    private static object FullOrTip(int money, int full, int bonus = 0)
    {
        if (money >= full)
        {
            return Tip("Full buy", "Rifle, armor and grenades");
        }

        int saved = money + bonus;
        if (bonus > 0 && saved >= full)
        {
            return Tip("Save", $"Even after a loss you have {Dollars(saved)} next round");
        }

        return money >= 2500
            ? Tip("Force buy", "Saving would not reach a full buy next round")
            : Tip("Save", bonus > 0 ? $"Next round you have at least {Dollars(saved)}" : "Keep your money for the next round");
    }

    /// <summary>Short notes on the state of the match, such as "Match point" or "Overtime 1".</summary>
    public static List<string> Situation(
        string mode, string phase, string? round, int played, int us, int them, int? timeouts)
    {
        var notes = new List<string>();
        if (!Rounds.TryGetValue(mode, out int length) || phase is "warmup" or "gameover")
        {
            return notes;
        }

        if (phase == "intermission")
        {
            notes.Add("Sides switch");
            return notes;
        }

        // The round being played or about to start, counted from 1, and the points needed to win.
        int current = round == "over" ? played : played + 1;
        int target = Target(length, current - 1);
        if (current > length)
        {
            notes.Add($"Overtime {((current - length - 1) / (OvertimeHalf * 2)) + 1}");
        }

        bool ours = us == target - 1, theirs = them == target - 1;
        if (ours && theirs)
        {
            notes.Add("Match point for both");
        }
        else if (ours)
        {
            notes.Add("Match point");
        }
        else if (theirs)
        {
            notes.Add("Their match point");
        }

        bool lastOfHalf = current <= length
            ? current == length / 2
            : (current - length) % OvertimeHalf == 0 && (current - length) % (OvertimeHalf * 2) != 0;
        if (lastOfHalf)
        {
            notes.Add("Last round of the half");
        }

        if (round == "freezetime" && timeouts is { } left && mode != "scrimcomp2v2")
        {
            notes.Add(left == 1 ? "1 timeout left" : $"{left} timeouts left");
        }

        return notes;
    }

    /// <summary>The points that win the match, with overtime: 13, then 16, 19 and so on (9 in Wingman).</summary>
    private static int Target(int length, int played)
    {
        int half = length / 2;
        if (played < length || length != 24)
        {
            return half + 1;
        }

        int overtime = ((played - length) / (OvertimeHalf * 2)) + 1;
        return half + 1 + OvertimeHalf * overtime;
    }

    private static object Tip(string title, string detail) => new { title, detail };

    private static string Dollars(int amount) => "$" + amount.ToString("N0", CultureInfo.InvariantCulture);
}
