using System.IO;
using ClutchPad.Game;

namespace ClutchPad.Tests;

public class MapInfoTests
{
    [Fact]
    public void Lz4_copies_literals_and_matches()
    {
        // "abcabcabc": three literals, then a match of six bytes, three back.
        byte[] packed = [0x32, (byte)'a', (byte)'b', (byte)'c', 3, 0];
        Assert.Equal("abcabcabc", System.Text.Encoding.ASCII.GetString(KeyValues3.Lz4(packed, 9)));
    }

    [Fact]
    public void Places_a_position_on_the_cut_picture()
    {
        var radar = new Radar(-3000, 2000, 5, new Crop(100, 50, 800, 900, 1024), null, null);
        var (x, y, lower) = radar.Locate(-3000 + 5 * 500, 2000 - 5 * 500, 0);
        Assert.Equal(0.5, x, 3);
        Assert.Equal(0.5, y, 3);
        Assert.False(lower);
    }

    [Fact]
    public void Reads_the_radar_settings_of_a_map()
    {
        const string Text = """
            "de_nuke"
            {
                "pos_x"     "-3453"
                "pos_y"     "2887"
                "scale"     "7"
                "verticalsections"
                {
                    "default" { "AltitudeMax" "10000" "AltitudeMin" "-495" }
                    "lower" { "AltitudeMax" "-495" "AltitudeMin" "-10000" }
                }
            }
            """;
        var crop = new Crop(0, 0, 1024, 1024, 1024);
        var radar = MapInfo.ReadRadar(Text, crop, crop)!;
        Assert.Equal(-3453, radar.PosX);
        Assert.Equal(7, radar.Scale);
        Assert.Equal(-495, radar.LowerBelow);
        Assert.True(radar.Locate(0, 0, -600).Lower);
    }

    /// <summary>Only runs on a PC with CS2: reads the real map files, which come compressed in two different ways.</summary>
    [Fact]
    public void Reads_the_areas_of_the_installed_maps()
    {
        string? game = GameFiles.Find();
        if (game == null)
        {
            return;
        }

        var pak = new VpkReader(Path.Combine(game, "pak01_dir.vpk"));
        var full = new Crop(0, 0, 1024, 1024, 1024);
        var crops = new Dictionary<string, Crop> { ["de_mirage"] = full, ["de_inferno"] = full };
        var info = MapInfo.Build(game, pak, crops);
        Assert.Contains(info.Places["de_mirage"], p => p.Name == "Top of Mid");
        Assert.True(info.Places["de_inferno"].Count > 10);
        Assert.Equal("Asiimov", info.Skin("cu_ak47_asiimov"));
    }

    /// <summary>Only runs on a PC with CS2: one map photo and one map from above, made with the picture code of both systems.</summary>
    [Fact]
    public void Converts_the_pictures_of_the_installed_game()
    {
        string? game = GameFiles.Find();
        if (game == null)
        {
            return;
        }

        var pak = new VpkReader(Path.Combine(game, "pak01_dir.vpk"));
        var crops = new Dictionary<string, Crop>();
        var photo = pak.Files.Select(f => GameArt.Plan(f, crops)).First(j => j is { Kind: "map", Name: "de_mirage" })!;
        using (var jpeg = SkiaSharp.SKBitmap.Decode(photo.Convert(pak.Read(photo.Source))))
        {
            Assert.Equal(1600, jpeg.Width);
        }

        var above = pak.Files.Select(f => GameArt.Plan(f, crops)).First(j => j is { Kind: "overview", Name: "de_mirage" })!;
        using (var png = SkiaSharp.SKBitmap.Decode(above.Convert(pak.Read(above.Source))))
        {
            var crop = crops["de_mirage"];
            Assert.Equal(crop.Width, png.Width);
            Assert.Equal(crop.Height, png.Height);
            Assert.True(crop.Width < crop.FullWidth, "the empty edges were not cut");
            Assert.Contains(Enumerable.Range(0, png.Width), x => png.GetPixel(x, png.Height / 2).Alpha > 40);
        }
    }
}
