using System.Text.RegularExpressions;
using SkiaSharp;
using ClutchPad.Core;

namespace ClutchPad.Game;

public interface IGameArt
{
    /// <summary>The file of a picture, or null when there is none. Kinds: map, overview, badge, weapon.</summary>
    string? Find(string kind, string name);

    /// <summary>Radars, areas and skin names read from the game.</summary>
    MapInfo Info { get; }
}

/// <summary>
/// Map pictures, top-down maps, map badges and weapon icons, copied from the CS2 installed on this PC.
/// They belong to Valve, so they are never part of this project and never leave the home network.
/// </summary>
public sealed partial class GameArt(string folder) : IGameArt
{
    private const string Images = "panorama/images/";
    private const string StampFile = "made-from.txt";
    private const int ReaderVersion = 2;
    private MapInfo? _info;

    private static readonly Dictionary<string, string> Extensions = new()
    {
        ["map"] = ".jpg",
        ["overview"] = ".png",
        ["badge"] = ".svg",
        ["weapon"] = ".svg",
    };

    public MapInfo Info => _info ??= MapInfo.Load(folder);

    public string? Find(string kind, string name)
    {
        if (!Extensions.TryGetValue(kind, out string? extension) || !SafeName().IsMatch(name))
        {
            return null;
        }

        string path = Path.Combine(folder, kind, name + extension);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Copies the pictures if the game has changed since the last time. Takes a few seconds.</summary>
    public void Refresh(string gameFolder, IProgress<double>? progress = null)
    {
        string package = Path.Combine(gameFolder, "pak01_dir.vpk");
        if (!File.Exists(package))
        {
            return;
        }

        string stamp = $"{ReaderVersion} {File.GetLastWriteTimeUtc(package).Ticks}";
        string stampPath = Path.Combine(folder, StampFile);
        if (File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp)
        {
            return;
        }

        var vpk = new VpkReader(package);
        var crops = new Dictionary<string, Crop>();
        var jobs = vpk.Files.Select(file => Plan(file, crops)).OfType<Job>().ToList();
        int done = 0, skipped = 0;
        foreach (var job in jobs)
        {
            try
            {
                if (job.Convert(vpk.Read(job.Source)) is { } bytes)
                {
                    string target = Directory.CreateDirectory(Path.Combine(folder, job.Kind)).FullName;
                    File.WriteAllBytes(Path.Combine(target, job.Name + Extensions[job.Kind]), bytes);
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException
                                          or ArgumentException or IndexOutOfRangeException)
            {
                skipped++;
                AppData.Log($"Picture skipped, {job.Source}: {e.Message}");
            }

            progress?.Report(++done / (double)jobs.Count);
        }

        Directory.CreateDirectory(folder);
        try
        {
            _info = MapInfo.Build(gameFolder, vpk, crops);
            _info.Save(folder);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppData.Log("Map areas could not be read: " + e.Message);
        }

        File.WriteAllText(stampPath, stamp);
        AppData.Log($"Pictures copied from the game: {done - skipped}, skipped: {skipped}");
    }

    internal static Job? Plan(string file, Dictionary<string, Crop> crops)
    {
        if (!file.StartsWith(Images, StringComparison.Ordinal))
        {
            return null;
        }

        string name = file[Images.Length..];
        if (MapPicture().Match(name) is { Success: true } map)
        {
            return new Job(file, "map", map.Groups[1].Value, MapPhoto);
        }

        if (Overview().Match(name) is { Success: true } overview)
        {
            string id = overview.Groups[1].Value;
            return new Job(file, "overview", id, data =>
            {
                using var picture = Texture.Decode(data);
                using var cut = CutMargins(picture, out var crop);
                lock (crops)
                {
                    crops[id] = crop;
                }

                return Png(cut);
            });
        }

        if (Badge().Match(name) is { Success: true } badge)
        {
            return new Job(file, "badge", badge.Groups[1].Value, Svg);
        }

        return WeaponIcon().Match(name) is { Success: true } weapon
            ? new Job(file, "weapon", weapon.Groups[1].Value, Svg)
            : null;
    }

    private static byte[]? MapPhoto(byte[] data)
    {
        // A few views are stored in another colour format. The other views of the same map are enough.
        if (Texture.EmbeddedPng(data) is not { } png)
        {
            return null;
        }

        using var photo = SKBitmap.Decode(png) ?? throw new InvalidDataException("not a picture");
        double scale = Math.Min(1, 1600.0 / photo.Width);
        var size = new SKImageInfo((int)Math.Round(photo.Width * scale), (int)Math.Round(photo.Height * scale));
        using var smaller = scale < 1 ? photo.Resize(size, new SKSamplingOptions(SKCubicResampler.Mitchell)) : photo.Copy();
        using var image = SKImage.FromBitmap(smaller);
        return image.Encode(SKEncodedImageFormat.Jpeg, 82).ToArray();
    }

    /// <summary>The maps have wide empty edges. Without them the map is drawn larger on the tablet.</summary>
    private static SKBitmap CutMargins(SKBitmap picture, out Crop crop)
    {
        const int VisibleAlpha = 40;
        int width = picture.Width, height = picture.Height;
        byte[] pixels = picture.Bytes; // 4 bytes a pixel, alpha last
        int left = width, top = height, right = -1, bottom = -1;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] > VisibleAlpha)
            {
                int x = i / 4 % width, y = i / 4 / width;
                (left, right) = (Math.Min(left, x), Math.Max(right, x));
                (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y));
            }
        }

        if (right < 0)
        {
            crop = new Crop(0, 0, width, height, width);
            return picture.Copy();
        }

        crop = new Crop(left, top, right - left + 1, bottom - top + 1, width);
        var cut = new SKBitmap(); // shares the pixels of the picture, so it is encoded before the picture goes
        if (!picture.ExtractSubset(cut, new SKRectI(left, top, right + 1, bottom + 1)))
        {
            throw new InvalidDataException("the picture could not be cut");
        }

        return cut;
    }

    private static byte[] Png(SKBitmap picture)
    {
        using var image = SKImage.FromBitmap(picture);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static byte[] Svg(byte[] data)
    {
        int start = data.AsSpan().IndexOf("<svg"u8);
        int end = data.AsSpan().LastIndexOf("</svg>"u8);
        return start >= 0 && end > start ? data[start..(end + 6)] : throw new InvalidDataException("no picture inside");
    }

    internal sealed record Job(string Source, string Kind, string Name, Func<byte[], byte[]?> Convert);

    [GeneratedRegex(@"^map_icons/screenshots/1080p/((?:de|cs|ar|rush)_\w+?)_png\.vtex_c$")]
    private static partial Regex MapPicture();

    [GeneratedRegex(@"^overheadmaps/(\w+?)_radar_psd\.vtex_c$")]
    private static partial Regex Overview();

    [GeneratedRegex(@"^map_icons/map_icon_(\w+)\.vsvg_c$")]
    private static partial Regex Badge();

    [GeneratedRegex(@"^icons/equipment/(\w+)\.vsvg_c$")]
    private static partial Regex WeaponIcon();

    [GeneratedRegex("^[a-z0-9_]{1,60}$")]
    private static partial Regex SafeName();
}
