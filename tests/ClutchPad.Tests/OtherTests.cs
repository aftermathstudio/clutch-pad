using System.IO;
using System.Net;
using System.Text.Json;
using ClutchPad.Core;
using ClutchPad.Game;
using ClutchPad.Server;

namespace ClutchPad.Tests;

public class PairingTests
{
    private DateTime _now = new(2026, 1, 1);

    [Fact]
    public void A_code_works_once()
    {
        var pairing = new Pairing([]);
        string code = pairing.NewCode();
        Assert.Equal(PairResult.Paired, pairing.TryPair(code, out string key));
        Assert.True(pairing.IsPaired(key));
        Assert.Equal(PairResult.NoCode, pairing.TryPair(code, out _));
        pairing.ForgetAll();
        Assert.False(pairing.IsPaired(key));
    }

    [Fact]
    public void A_code_ends_after_five_wrong_tries()
    {
        var pairing = new Pairing([]);
        string code = pairing.NewCode();
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(PairResult.WrongCode, pairing.TryPair("wrong", out _));
        }

        Assert.Equal(PairResult.NoCode, pairing.TryPair(code, out _));
    }

    [Fact]
    public void A_code_ends_after_ten_minutes()
    {
        var pairing = new Pairing([], () => _now);
        string code = pairing.NewCode();
        _now = _now.AddMinutes(11);
        Assert.Equal(PairResult.NoCode, pairing.TryPair(code, out _));
    }

    [Fact]
    public void Only_a_fingerprint_of_the_key_is_stored()
    {
        var stored = new List<string>();
        var pairing = new Pairing([]);
        pairing.DevicesChanged += devices => stored = [.. devices];
        pairing.TryPair(pairing.NewCode(), out string key);
        Assert.DoesNotContain(key, stored);
        Assert.True(new Pairing(stored).IsPaired(key));
    }
}

public class NetworkTests
{
    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("192.168.2.20", false)]
    [InlineData("8.8.8.8", false)]
    public void Knows_its_own_network(string remote, bool same) => Assert.Equal(
        same,
        LocalNetwork.SameNetwork(IPAddress.Parse("192.168.1.5"), IPAddress.Parse(remote), IPAddress.Parse("255.255.255.0")));
}

public class StatisticsTests
{
    [Fact]
    public void Counts_a_streak_from_the_last_match()
    {
        Assert.Equal(2, Statistics.Streak([Match(3, 13), Match(13, 3), Match(13, 5)]));
        Assert.Equal(-1, Statistics.Streak([Match(13, 3), Match(5, 13)]));
        Assert.Equal(0, Statistics.Streak([Match(13, 3), Match(12, 12)]));
    }

    [Fact]
    public void Percent_is_empty_without_kills() => Assert.Null(Statistics.Percent(0, 0));

    [Fact]
    public void The_demo_matches_make_sense()
    {
        foreach (var match in Demo.OlderMatches(DateTime.Now))
        {
            Assert.Equal(13, Math.Max(match.Us, match.Them));
            Assert.True(match.Headshots <= match.Kills);
        }
    }

    private static SavedMatch Match(int us, int them) => new() { Us = us, Them = them };
}

public class PremierMapsTests
{
    private const string Old = "de_anubis,de_inferno,de_mirage,de_vertigo,de_dust2,de_nuke,de_ancient";
    private const string New = "de_cache,de_inferno,de_mirage,de_anubis,de_dust2,de_nuke,de_ancient";

    [Fact]
    public void Takes_the_newest_season()
    {
        var maps = PremierMaps.Newest(Data($"x\0{Old}\0junk\0{New}\0de_a,de_b\0de_c,de_c,de_c,de_c,de_c\0"));
        Assert.Equal(New, string.Join(",", maps));
    }

    [Fact]
    public void Finds_nothing_in_other_data() => Assert.Empty(PremierMaps.Newest(Data("\0de_dust2\0nothing here\0")));

    [Fact]
    public void Shows_unplayed_season_maps_and_keeps_old_ones_apart()
    {
        SavedMatch[] matches = [new() { MapId = "de_nuke", Us = 13, Them = 5 }, new() { MapId = "de_train", Us = 2, Them = 13 }];
        var view = JsonSerializer.SerializeToNode(Statistics.Maps(matches, ["de_cache", "de_nuke"], _ => true))!;
        Assert.Equal(["Nuke", "Cache"], view["premier"]!.AsArray().Select(m => (string)m!["name"]!));
        Assert.Equal(0, (int)view["premier"]![1]!["played"]!);
        Assert.Equal("Train", (string)view["other"]![0]!["name"]!);
    }

    private static byte[] Data(string text) => System.Text.Encoding.Latin1.GetBytes(text);
}

[Collection("settings")]
public class SupportTests
{
    [Fact]
    public void Asks_after_the_first_match_then_after_25_then_never()
    {
        AppData.Load();
        AppData.Settings.SupportAsks = 0;
        AppData.Settings.SupportGiven = false;
        Assert.False(Support.ShouldAsk(0));
        Assert.True(Support.ShouldAsk(1));
        Support.Answer(gave: false);
        Assert.False(Support.ShouldAsk(24));
        Assert.True(Support.ShouldAsk(25));
        Support.Answer(gave: false);
        Assert.False(Support.ShouldAsk(500));
    }

    [Fact]
    public void Never_asks_again_after_the_coffee()
    {
        AppData.Load();
        AppData.Settings.SupportAsks = 0;
        AppData.Settings.SupportGiven = false;
        Support.Answer(gave: true);
        Assert.False(Support.ShouldAsk(25));
        AppData.Settings.SupportAsks = 0;
        AppData.Settings.SupportGiven = false;
    }
}

public class NamesTests
{
    [Theory]
    [InlineData("de_dust2", "Dust II")]
    [InlineData("workshop/123/de_secret_place", "Secret place")]
    [InlineData("cs_office", "Office")]
    public void Maps_have_their_usual_names(string raw, string name) => Assert.Equal(name, Names.Map(raw));

    [Fact]
    public void Weapons_have_their_usual_names()
    {
        Assert.Equal("M4A1-S", Names.Weapon(Names.WeaponId("weapon_m4a1_silencer"), "Rifle"));
        Assert.Equal("Knife", Names.Weapon("knife_karambit", "Knife"));
    }
}

public class PictureTests
{
    [Fact]
    public void Unpacks_Lz4_with_overlapping_copies() =>
        // 1 letter "a", then a copy of 7 from 1 back, then the letter "b"
        Assert.Equal("aaaaaaaab"u8.ToArray(), Lz4.Decode([0x13, (byte)'a', 1, 0, 0x10, (byte)'b'], 9));

    [Fact]
    public void Damaged_Lz4_is_refused() =>
        Assert.Throws<InvalidDataException>(() => Lz4.Decode([0x13, (byte)'a', 9, 0, 0x10, (byte)'b'], 9));

    [Fact]
    public void Decodes_a_block_of_one_colour()
    {
        byte[] block = [255, 255, 0, 0, 0, 0, 0, 0, 0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0];
        byte[] pixels = Texture.DecodeDxt5(block, 4, 4);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[..4]);
    }

    [Theory]
    [InlineData("..\\settings")]
    [InlineData("../../settings")]
    [InlineData("")]
    public void Never_leaves_its_folder(string name) => Assert.Null(new GameArt("C:\\").Find("map", name));
}
