using System.Globalization;

namespace ClutchPad.Game;

/// <summary>One finished match, as kept in matches.json.</summary>
public sealed record SavedMatch
{
    public DateTime At { get; init; }
    public string MapId { get; init; } = "";
    public string Mode { get; init; } = "";
    public int Us { get; init; }
    public int Them { get; init; }
    public int Kills { get; init; }
    public int Assists { get; init; }
    public int Deaths { get; init; }
    public int Mvps { get; init; }
    public int Headshots { get; init; }

    /// <summary>Kills in the rounds the app saw. Headshots are only known for those.</summary>
    public int KillsSeen { get; init; }

    /// <summary>The most kills in one round.</summary>
    public int BestRound { get; init; }

    /// <summary>All damage done, when the console log of the game was on. Null when it is not known.</summary>
    public int? Damage { get; init; }

    public int Rounds { get; init; }

    /// <summary>The file name of the picture made for sharing, or null.</summary>
    public string? Card { get; init; }

    /// <summary>1 for a win, -1 for a loss, 0 for a draw.</summary>
    internal int Result => Math.Sign(Us - Them);
}

/// <summary>The numbers shown between matches.</summary>
public static class Statistics
{
    private const int RecentMatches = 10;
    private const int OtherMapsShown = 6;

    public static object? Overall(IReadOnlyList<SavedMatch> matches)
    {
        if (matches.Count == 0)
        {
            return null;
        }

        return new
        {
            count = matches.Count,
            winRate = (int)Math.Round(100.0 * Wins(matches) / matches.Count),
            killsPerDeath = KillsPerDeath(matches),
            headshots = Percent(matches.Sum(m => m.Headshots), matches.Sum(m => m.KillsSeen)),
            killsPerMatch = matches.Average(m => m.Kills).ToString("0.0", CultureInfo.InvariantCulture),
            mostKills = matches.Max(m => m.Kills),
            mvps = matches.Sum(m => m.Mvps),
            bestRound = matches.Max(m => m.BestRound),
            aces = matches.Count(m => m.BestRound >= 5),
            adr = Adr(matches),
            streak = Streak(matches),
            recent = matches.TakeLast(RecentMatches).Select(m => m.Result).ToList(),
        };
    }

    /// <summary>
    /// The maps of the Premier season, played or not, and the other maps that were played. Without a season list
    /// all played maps are in the second group.
    /// </summary>
    public static object Maps(
        IReadOnlyList<SavedMatch> matches, IReadOnlyList<string> premier, Func<string, bool> hasPicture)
    {
        var played = matches.ToLookup(m => m.MapId);
        object Row(string id)
        {
            var here = played[id].ToList();
            return new
            {
                id = hasPicture(id) ? id : null,
                name = Names.Map(id),
                played = here.Count,
                wins = Wins(here),
                losses = Losses(here),
                killsPerDeath = KillsPerDeath(here),
                adr = Adr(here),
            };
        }

        IEnumerable<string> MostPlayedFirst(IEnumerable<string> ids) =>
            ids.OrderByDescending(id => played[id].Count()).ThenBy(id => id, StringComparer.Ordinal);

        return new
        {
            premier = MostPlayedFirst(premier).Select(Row).ToList(),
            other = MostPlayedFirst(played.Select(g => g.Key).Except(premier)).Take(OtherMapsShown).Select(Row).ToList(),
        };
    }

    /// <summary>The matches of one evening. It runs on past midnight, until six in the morning.</summary>
    public static object? Evening(IReadOnlyList<SavedMatch> matches, DateTime now, Func<string, bool> hasPicture)
    {
        DateTime start = now.AddHours(-6).Date.AddHours(6);
        var evening = matches.Where(m => m.At >= start).Reverse().ToList();
        if (evening.Count == 0)
        {
            return null;
        }

        return new
        {
            wins = Wins(evening),
            losses = Losses(evening),
            killsPerDeath = KillsPerDeath(evening),
            headshots = Percent(evening.Sum(m => m.Headshots), evening.Sum(m => m.KillsSeen)),
            matches = evening.Select(m => new
            {
                id = hasPicture(m.MapId) ? m.MapId : null,
                map = Names.Map(m.MapId),
                us = m.Us,
                them = m.Them,
                kills = m.Kills,
                assists = m.Assists,
                deaths = m.Deaths,
                adr = Adr([m]),
                card = m.Card,
            }).ToList(),
        };
    }

    /// <summary>3 means three wins in a row, -2 two losses in a row, 0 that the last match was a draw.</summary>
    internal static int Streak(IReadOnlyList<SavedMatch> matches)
    {
        int last = matches[^1].Result;
        return last * matches.Reverse().TakeWhile(m => m.Result == last).Count();
    }

    internal static int Wins(IEnumerable<SavedMatch> matches) => matches.Count(m => m.Result > 0);

    internal static int Losses(IEnumerable<SavedMatch> matches) => matches.Count(m => m.Result < 0);

    /// <summary>A share in percent, or null when there is nothing to divide by.</summary>
    internal static string? Percent(int part, int whole) => whole <= 0
        ? null
        : Math.Round(100.0 * Math.Min(part, whole) / whole).ToString("0", CultureInfo.InvariantCulture) + "%";

    /// <summary>Average damage a round, only from matches whose damage is known. Null when none is.</summary>
    internal static string? Adr(IEnumerable<SavedMatch> matches)
    {
        var known = matches.Where(m => m.Damage != null && m.Rounds > 0).ToList();
        return known.Count == 0
            ? null
            : Math.Round(known.Sum(m => m.Damage!.Value) / (double)known.Sum(m => m.Rounds)).ToString(CultureInfo.InvariantCulture);
    }

    private static string KillsPerDeath(IEnumerable<SavedMatch> matches)
    {
        var list = matches.ToList();
        double value = list.Sum(m => m.Kills) / (double)Math.Max(1, list.Sum(m => m.Deaths));
        return value.ToString("0.00", CultureInfo.InvariantCulture);
    }
}
