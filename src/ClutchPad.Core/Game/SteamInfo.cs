using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClutchPad.Core;

namespace ClutchPad.Game;

/// <summary>
/// What Steam says about CS2: whether an update is downloading (read from Steam's own file on this PC) and the
/// latest CS2 news (Steam's public news feed, no account). Also notices a new Premier season.
/// </summary>
public sealed partial class SteamInfo
{
    private const string NewsAddress =
        "https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid=730&count=1&maxlength=240&feeds=steam_community_announcements";

    private static readonly TimeSpan NewsEvery = TimeSpan.FromHours(3);
    private static readonly TimeSpan NewsShown = TimeSpan.FromDays(21);
    private static readonly TimeSpan SeasonShown = TimeSpan.FromDays(14);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    // Steam's flags: update needed, running, paused, started, downloading, staging, committing.
    private const int Updating = 2 | 256 | 512 | 1024 | 1048576 | 2097152 | 4194304;
    private const int Paused = 512;

    private DateTime _newsRead;
    private object? _news;
    private object? _update;

    public event Action? Changed;

    public object View()
    {
        var settings = AppData.Settings;
        object? season = settings.SeasonChanged is { } when && DateTime.Now - when < SeasonShown
            ? new { added = settings.SeasonAdded.Select(Names.Map).ToList(), removed = settings.SeasonRemoved.Select(Names.Map).ToList() }
            : null;
        return new { update = _update, news = _news, season };
    }

    /// <summary>Compares the Premier maps with the ones seen before, and remembers a change for a while.</summary>
    public static void NoteSeason(IReadOnlyList<string> maps)
    {
        var settings = AppData.Settings;
        if (maps.Count == 0)
        {
            return;
        }

        if (settings.KnownSeason is { Count: > 0 } known && !known.ToHashSet().SetEquals(maps))
        {
            settings.SeasonAdded = maps.Except(known).ToList();
            settings.SeasonRemoved = known.Except(maps).ToList();
            settings.SeasonChanged = DateTime.Now;
            AppData.Log("New Premier season: +" + string.Join(",", settings.SeasonAdded) + " -" + string.Join(",", settings.SeasonRemoved));
        }

        if (settings.KnownSeason is null || !settings.KnownSeason.SequenceEqual(maps))
        {
            settings.KnownSeason = [.. maps];
            AppData.Save();
        }
    }

    /// <summary>Looks at the update and, every few hours, at the news. Cheap: call it every few seconds.</summary>
    public async Task Poll(string? gameFolder)
    {
        object? update = ReadUpdate(gameFolder);
        bool changed = !Equals(update?.ToString(), _update?.ToString());
        _update = update;

        if (DateTime.Now - _newsRead > NewsEvery)
        {
            _newsRead = DateTime.Now;
            object? news = await ReadNews();
            changed |= !Equals(news?.ToString(), _news?.ToString());
            _news = news ?? _news;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Steam's state of CS2 on this PC: null when there is no update, else how far it is.</summary>
    internal static object? ReadUpdate(string? gameFolder)
    {
        try
        {
            // ...\steamapps\common\Counter-Strike Global Offensive\game\csgo
            if (gameFolder == null || Directory.GetParent(gameFolder)?.Parent?.Parent?.Parent is not { } steamapps)
            {
                return null;
            }

            string manifest = Path.Combine(steamapps.FullName, "appmanifest_730.acf");
            return File.Exists(manifest) ? ParseUpdate(File.ReadAllText(manifest)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static object? ParseUpdate(string manifest)
    {
        long Value(string key) => Regex.Match(manifest, $"\"{key}\"\\s+\"(\\d+)\"") is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0;

        long flags = Value("StateFlags");
        if ((flags & Updating) == 0)
        {
            return null;
        }

        long total = Value("BytesToDownload") + Value("BytesToStage");
        long done = Value("BytesDownloaded") + Value("BytesStaged");
        double? share = total > 0 ? Math.Round(Math.Clamp(done / (double)total, 0, 1), 2) : null;
        return new { paused = (flags & Paused) != 0, share };
    }

    private static async Task<object?> ReadNews()
    {
        try
        {
            var answer = JsonNode.Parse(await Http.GetStringAsync(NewsAddress));
            if (answer?["appnews"]?["newsitems"]?[0] is not JsonObject item
                || (string?)item["title"] is not { Length: > 0 } title
                || item["date"]?.GetValue<long>() is not { } seconds)
            {
                return null;
            }

            var date = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
            if (DateTime.Now - date > NewsShown)
            {
                return null;
            }

            string? url = (string?)item["url"];
            return new
            {
                title,
                date = date.ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture),
                url = url != null && url.StartsWith("https://", StringComparison.Ordinal) ? url : null,
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                      or InvalidOperationException or FormatException)
        {
            AppData.Log("CS2 news: " + e.Message);
            return null;
        }
    }
}
