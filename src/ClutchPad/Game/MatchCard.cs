using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    private static readonly Color Ink = Color.FromRgb(0x10, 0x12, 0x14);
    private static readonly Color Paper = Color.FromRgb(0xEE, 0xF1, 0xF0);
    private static readonly Color Soft = Color.FromRgb(0xA9, 0xB3, 0xBA);
    private static readonly Color Won = Color.FromRgb(0x7D, 0xB5, 0xEE);
    private static readonly Color Lost = Color.FromRgb(0xFF, 0x8D, 0x7C);
    private static readonly Color Even = Color.FromRgb(0xEF, 0xB0, 0x3C);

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

    /// <summary>Draws and saves the card. Must run on a thread that can use WPF. Returns the file name.</summary>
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
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen())
        {
            var all = new Rect(0, 0, Width, Height);
            g.DrawRectangle(new SolidColorBrush(Ink), null, all);
            if (photo != null && File.Exists(photo))
            {
                var picture = new BitmapImage();
                picture.BeginInit();
                picture.CacheOption = BitmapCacheOption.OnLoad;
                picture.UriSource = new Uri(photo);
                picture.EndInit();
                double scale = Math.Max(Width / picture.Width, Height / picture.Height);
                double w = picture.Width * scale, h = picture.Height * scale;
                g.DrawImage(picture, new Rect((Width - w) / 2, (Height - h) / 2, w, h));
            }

            // Dark on the left, where the words are, the photo on the right.
            var shade = new LinearGradientBrush(
                [
                    new GradientStop(Color.FromArgb(250, 0x10, 0x12, 0x14), 0),
                    new GradientStop(Color.FromArgb(235, 0x10, 0x12, 0x14), 0.5),
                    new GradientStop(Color.FromArgb(90, 0x10, 0x12, 0x14), 1),
                ],
                0);
            g.DrawRectangle(shade, null, all);

            int result = Math.Sign(match.Us - match.Them);
            var tone = result > 0 ? Won : result < 0 ? Lost : Even;
            g.DrawRectangle(new SolidColorBrush(tone), null, new Rect(0, 0, 14, Height));

            const double Left = 64;
            Text(g, result > 0 ? "VICTORY" : result < 0 ? "DEFEAT" : "DRAW", Display(), 40, tone, Left, 50, bold: true);
            Text(g, $"{match.Us} : {match.Them}", Display(), 170, Paper, Left - 6, 78, bold: true);
            string date = match.At.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
            string where = $"{Names.Map(match.MapId)}  ·  {match.Mode}  ·  {date}";
            Text(g, where, Body(), 28, Soft, Left, 278);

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

            double x = Left;
            foreach (var (value, label) in cells.Take(4))
            {
                double width = Math.Max(
                    Text(g, value, Display(), 64, Paper, x, 372, bold: true),
                    Text(g, label, Body(), 22, Soft, x, 450));
                x += width + 56;
            }

            // The mark: the bars of the logo and the name, bottom left.
            var bars = Geometry.Parse("M0,0 H11 V40 H0 Z M16,25 H20 V40 H16 Z M23,25 H27 V40 H23 Z M30,25 H34 V40 H30 Z M37,25 H41 V40 H37 Z");
            g.PushTransform(new TranslateTransform(Left, 540));
            g.DrawGeometry(new SolidColorBrush(Paper), null, bars);
            g.Pop();
            Text(g, "Clutch Pad", Display(), 34, Paper, Left + 56, 538, bold: true);
            if (matchesOnMap is > 1)
            {
                Text(g, $"Match {matchesOnMap} on this map", Body(), 22, Soft, Left + 250, 548);
            }
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static Typeface Display() => Face("Clutch Display", "Arial Narrow");

    private static Typeface Body() => Face("Clutch Text", "Segoe UI");

    private static Typeface Face(string name, string fallback)
    {
        var family = Application.Current != null
            ? new FontFamily(new Uri("pack://application:,,,/"), "./Assets/Fonts/#" + name)
            : new FontFamily(fallback);
        return new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    }

    /// <summary>Draws one line and returns its width.</summary>
    private static double Text(DrawingContext g, string words, Typeface face, double size, Color color, double x, double y, bool bold = false)
    {
        var typeface = bold ? new Typeface(face.FontFamily, face.Style, FontWeights.Bold, face.Stretch) : face;
        var text = new FormattedText(
            words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, new SolidColorBrush(color), 1.0);
        g.DrawText(text, new Point(x, y));
        return text.WidthIncludingTrailingWhitespace;
    }
}
