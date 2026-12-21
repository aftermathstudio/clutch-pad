using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClutchPad.Core;

namespace ClutchPad.Game;

/// <summary>Where a picture from above was cut, so positions in the game can be placed on it.</summary>
public sealed record Crop(int Left, int Top, int Width, int Height, int FullWidth);

/// <summary>A named area of a map, as shown under the radar in the game. X and Y are shares of the picture from above.</summary>
public sealed record Place(string Name, double X, double Y, bool Lower);

/// <summary>How positions in the game map onto the picture from above, as CS2 itself does it for its radar.</summary>
public sealed record Radar(double PosX, double PosY, double Scale, Crop Crop, Crop? LowerCrop, double? LowerBelow)
{
    /// <summary>The spot on the picture as shares from 0 to 1, and whether it is on the lower level.</summary>
    public (double X, double Y, bool Lower) Locate(double x, double y, double z)
    {
        bool lower = LowerBelow is { } below && z < below && LowerCrop != null;
        var crop = lower ? LowerCrop! : Crop;
        double k = crop.FullWidth / 1024.0;
        double px = (x - PosX) / Scale * k, py = (PosY - y) / Scale * k;
        return ((px - crop.Left) / crop.Width, (py - crop.Top) / crop.Height, lower);
    }
}

/// <summary>Names and positions read from the game's own files: the radar of each map, its areas and the skin names.</summary>
public sealed partial class MapInfo
{
    public const string FileName = "mapinfo.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public Dictionary<string, Radar> Radars { get; init; } = [];
    public Dictionary<string, List<Place>> Places { get; init; } = [];
    public Dictionary<string, string> Skins { get; init; } = [];

    public static MapInfo Load(string folder)
    {
        try
        {
            string path = Path.Combine(folder, FileName);
            return File.Exists(path) ? JsonSerializer.Deserialize<MapInfo>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            AppData.Log("Map names could not be read: " + e.Message);
            return new();
        }
    }

    public void Save(string folder) =>
        File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, Json));

    /// <summary>The name of a skin, for example "Asiimov" for cu_ak47_asiimov, or null for none.</summary>
    public string? Skin(string? paintKit) =>
        paintKit is null or "" or "default" ? null : Skins.GetValueOrDefault(paintKit.ToLowerInvariant());

    /// <summary>Reads everything from the installed game. Takes a few seconds.</summary>
    internal static MapInfo Build(string gameFolder, VpkReader pak, IReadOnlyDictionary<string, Crop> crops)
    {
        var english = English(pak);
        var info = new MapInfo
        {
            Skins = english
                .Where(p => p.Key.StartsWith("paintkit_", StringComparison.Ordinal) && p.Key.EndsWith("_tag", StringComparison.Ordinal))
                .Where(p => p.Value is not ("-" or ""))
                .ToDictionary(p => p.Key["paintkit_".Length..^"_tag".Length], p => p.Value),
        };

        foreach (string file in pak.Files)
        {
            if (OverviewFile().Match(file) is not { Success: true } match)
            {
                continue;
            }

            string map = match.Groups[1].Value;
            if (!crops.TryGetValue(map, out var crop))
            {
                continue;
            }

            try
            {
                if (ReadRadar(System.Text.Encoding.UTF8.GetString(pak.Read(file)), crop, crops.GetValueOrDefault(map + "_lower")) is { } radar)
                {
                    info.Radars[map] = radar;
                    var places = ReadPlaces(gameFolder, map, radar, english);
                    if (places.Count > 0)
                    {
                        info.Places[map] = places;
                    }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException
                                          or ArgumentException or IndexOutOfRangeException or InvalidCastException)
            {
                AppData.Log($"Map areas skipped, {map}: {e.Message}");
            }
        }

        AppData.Log($"Map areas read: {info.Places.Count} maps, {info.Places.Sum(p => p.Value.Count)} areas, {info.Skins.Count} skins");
        return info;
    }

    internal static Radar? ReadRadar(string text, Crop crop, Crop? lowerCrop)
    {
        double? Number(string key) => Regex.Match(text, $"\"{key}\"\\s+\"(-?[0-9.]+)\"", RegexOptions.IgnoreCase) is { Success: true } m
            ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;

        if (Number("pos_x") is not { } x || Number("pos_y") is not { } y || Number("scale") is not { } scale || scale <= 0)
        {
            return null;
        }

        // Maps with two levels say from which height down the lower picture is used.
        double? below = Regex.Match(text, "\"default\"\\s*\\{[^}]*\"AltitudeMin\"\\s+\"(-?[0-9.]+)\"", RegexOptions.IgnoreCase) is
            { Success: true } section
            ? double.Parse(section.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;
        return new Radar(x, y, scale, crop, lowerCrop, lowerCrop == null ? null : below);
    }

    private static List<Place> ReadPlaces(string gameFolder, string map, Radar radar, Dictionary<string, string> english)
    {
        string package = Path.Combine(gameFolder, "maps", map + ".vpk");
        if (!File.Exists(package))
        {
            return [];
        }

        var vpk = new VpkReader(package);
        var places = new List<Place>();
        foreach (string file in vpk.Files.Where(f => f.EndsWith(".vents_c", StringComparison.Ordinal)))
        {
            if (KeyValues3.ReadResource(vpk.Read(file)) is not Dictionary<string, object?> lump
                || lump.GetValueOrDefault("m_entityKeyValues") is not List<object?> entities)
            {
                continue;
            }

            foreach (var entity in entities.OfType<Dictionary<string, object?>>())
            {
                if (entity.GetValueOrDefault("keyValues3Data") is not Dictionary<string, object?> data
                    || data.GetValueOrDefault("values") is not Dictionary<string, object?> values
                    || values.GetValueOrDefault("classname") as string != "env_cs_place"
                    || values.GetValueOrDefault("place_name") is not string { Length: > 0 } key
                    || values.GetValueOrDefault("origin") is not List<object?> { Count: 3 } origin)
                {
                    continue;
                }

                var (x, y, lower) = radar.Locate((double)origin[0]!, (double)origin[1]!, (double)origin[2]!);
                if (x is >= 0 and <= 1 && y is >= 0 and <= 1)
                {
                    string name = english.GetValueOrDefault(key.ToLowerInvariant()) ?? key;
                    places.Add(new Place(name, Math.Round(x, 4), Math.Round(y, 4), lower));
                }
            }
        }

        // A few areas are made of several boxes: one label each is enough.
        return places
            .GroupBy(p => (p.Name, p.Lower))
            .Select(g => new Place(g.Key.Name, Math.Round(g.Average(p => p.X), 4), Math.Round(g.Average(p => p.Y), 4), g.Key.Lower))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The English texts of the game, keys in lower case.</summary>
    private static Dictionary<string, string> English(VpkReader pak)
    {
        const string File = "resource/csgo_english.txt";
        var texts = new Dictionary<string, string>();
        if (!pak.Contains(File))
        {
            return texts;
        }

        foreach (Match m in EnglishLine().Matches(System.Text.Encoding.UTF8.GetString(pak.Read(File))))
        {
            texts.TryAdd(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value);
        }

        return texts;
    }

    [GeneratedRegex(@"^resource/overviews/((?:de|cs)_\w+)\.txt$")]
    private static partial Regex OverviewFile();

    [GeneratedRegex("^\\s*\"([^\"\\r\\n]+)\"\\s+\"([^\"\\r\\n]*)\"", RegexOptions.Multiline)]
    private static partial Regex EnglishLine();
}
