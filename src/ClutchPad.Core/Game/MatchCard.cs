using System.Globalization;
using SkiaSharp;
using ClutchPad.Core;

namespace ClutchPad.Game;

/// <summary>
/// A picture of a finished match, made to be shared: the map, the result, your numbers and a small Clutch Pad mark.
/// 1200 by 630 pixels, the size chat apps show in full. Saved in the data folder and in Pictures\Clutch Pad.
/// </summary>
public static class MatchCard
{
    public const int Width = 1200;
    public const int Height = 630;
    private const string Folder = "cards";

    private static readonly SKColor Ink = new(0x10, 0x12, 0x14);
    private static readonly SKColor Paper = new(0xEE, 0xF1, 0xF0);
    private static readonly SKColor Soft = new(0xA9, 0xB3, 0xBA);
    private static readonly SKColor Won = new(0x7D, 0xB5, 0xEE);
    private static readonly SKColor Lost = new(0xFF, 0x8D, 0x7C);
    private static readonly SKColor Even = new(0xEF, 0xB0, 0x3C);

    private static readonly Lazy<SKTypeface> DisplayFace = new(() => Font("ClutchDisplay-Regular.ttf"));
    private static readonly Lazy<SKTypeface> BodyFace = new(() => Font("ClutchText-Regular.ttf"));

    public static string FolderPath => Directory.CreateDirectory(AppData.PathOf(Folder)).FullName;

    /// <summary>Where copies for the player go: Pictures\Clutch Pad.</summary>
    public static string PicturesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Clutch Pad");

    /// <summary>The file of a card, or null. Names are checked, so no other file can be asked for.</summary>
    public static string? Find(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9]{8}-[0-9]{6}\\.png$"))
        {
            return null;
        }

        string path = Path.Combine(FolderPath, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Draws and saves the card. Returns the file name.</summary>
    public static string Save(SavedMatch match, string? photo, int? matchesOnMap, bool toPictures = true)
    {
        byte[] png = Draw(match, photo, matchesOnMap);
        string name = match.At.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png";
        File.WriteAllBytes(Path.Combine(FolderPath, name), png);
        if (!toPictures)
        {
            return name;
        }

        try
        {
            string pictures = Directory.CreateDirectory(PicturesPath).FullName;
            string nice = $"{Names.Map(match.MapId)} {match.Us}-{match.Them} "
                          + match.At.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture) + ".png";
            File.WriteAllBytes(Path.Combine(pictures, nice), png);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppData.Log("Match card not copied to Pictures: " + e.Message);
        }

        return name;
    }

    public static byte[] Draw(SavedMatch match, string? photo, int? matchesOnMap)
    {
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var g = surface.Canvas;
        var all = new SKRect(0, 0, Width, Height);
        g.Clear(Ink);
        if (photo != null && File.Exists(photo) && SKBitmap.Decode(photo) is { } picture)
        {
            using (picture)
            {
                float scale = Math.Max(Width / (float)picture.Width, Height / (float)picture.Height);
                float w = picture.Width * scale, h = picture.Height * scale;
                using var image = SKImage.FromBitmap(picture);
                g.DrawImage(image, SKRect.Create((Width - w) / 2, (Height - h) / 2, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
        }

        // Dark on the left, where the words are, the photo on the right.
        using (var shade = new SKPaint())
        {
            shade.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(Width, 0),
                [Ink.WithAlpha(250), Ink.WithAlpha(235), Ink.WithAlpha(90)],
                [0, 0.5f, 1],
                SKShaderTileMode.Clamp);
            g.DrawRect(all, shade);
        }

        int result = Math.Sign(match.Us - match.Them);
        var tone = result > 0 ? Won : result < 0 ? Lost : Even;
        using (var band = new SKPaint { Color = tone })
        {
            g.DrawRect(0, 0, 14, Height, band);
        }

        const float Left = 64;
        Text(g, result > 0 ? "VICTORY" : result < 0 ? "DEFEAT" : "DRAW", DisplayFace.Value, 40, tone, Left, 50, bold: true);
        Text(g, $"{match.Us} : {match.Them}", DisplayFace.Value, 170, Paper, Left - 6, 78, bold: true);
        string date = match.At.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        string where = $"{Names.Map(match.MapId)}  ·  {match.Mode}  ·  {date}";
        Text(g, where, BodyFace.Value, 28, Soft, Left, 278);

        double kd = match.Kills / (double)Math.Max(1, match.Deaths);
        var cells = new List<(string Value, string Label)>
        {
            ($"{match.Kills} / {match.Assists} / {match.Deaths}", "Kills, assists, deaths"),
            (kd.ToString("0.00", CultureInfo.InvariantCulture), "Kills per death"),
        };
        if (match.Damage is { } damage && match.Rounds > 0)
        {
            cells.Add((Math.Round(damage / (double)match.Rounds).ToString(CultureInfo.InvariantCulture), "Damage a round"));
        }

        if (match.KillsSeen > 0)
        {
            cells.Add(($"{Math.Round(100.0 * match.Headshots / match.KillsSeen)}%", "Headshots"));
        }

        if (match.BestRound >= 3)
        {
            cells.Add((match.BestRound >= 5 ? "ACE" : $"{match.BestRound}K", "Best round"));
        }
        else if (match.Mvps > 0)
        {
            cells.Add((match.Mvps.ToString(CultureInfo.InvariantCulture), match.Mvps == 1 ? "MVP" : "MVPs"));
        }

        float x = Left;
        foreach (var (value, label) in cells.Take(4))
        {
            float width = Math.Max(
                Text(g, value, DisplayFace.Value, 64, Paper, x, 372, bold: true),
                Text(g, label, BodyFace.Value, 22, Soft, x, 450));
            x += width + 56;
        }

        // The mark: the bars of the logo and the name, bottom left.
        using (var ink = new SKPaint { Color = Paper, IsAntialias = true })
        {
            foreach (var (bx, by, bw, bh) in new[] { (0, 0, 11, 40), (16, 25, 4, 15), (23, 25, 4, 15), (30, 25, 4, 15), (37, 25, 4, 15) })
            {
                g.DrawRect(Left + bx, 540 + by, bw, bh, ink);
            }
        }

        Text(g, "Clutch Pad", DisplayFace.Value, 34, Paper, Left + 56, 538, bold: true);
        if (matchesOnMap is > 1)
        {
            Text(g, $"Match {matchesOnMap} on this map", BodyFace.Value, 22, Soft, Left + 250, 548);
        }

        using var snapshot = surface.Snapshot();
        return snapshot.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static SKTypeface Font(string file)
    {
        using var stream = typeof(MatchCard).Assembly.GetManifestResourceStream("fonts/" + file);
        return (stream == null ? null : SKTypeface.FromStream(stream)) ?? SKTypeface.Default;
    }

    /// <summary>Draws one line with its top at y, like a line of text on a page, and returns its width.</summary>
    private static float Text(SKCanvas g, string words, SKTypeface face, float size, SKColor color, float x, float y, bool bold = false)
    {
        using var font = new SKFont(face, size) { Embolden = bold, Subpixel = true, Edging = SKFontEdging.Antialias };
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        float baseline = y - font.Metrics.Ascent;
        g.DrawText(words, x, baseline, SKTextAlign.Left, font, paint);
        return font.MeasureText(words);
    }
}
