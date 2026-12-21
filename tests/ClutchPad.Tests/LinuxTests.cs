using System.IO;
using ClutchPad.Game;
using ClutchPad.Linux;
using SkiaSharp;

namespace ClutchPad.Tests;

/// <summary>The parts of the Linux version that can be checked on any computer, and the shared pictures.</summary>
public class LinuxTests
{
    // What pactl prints (LC_ALL=C) on a PipeWire desktop with CS2, Discord and Firefox playing.
    private const string SinkInputs = """
        Sink Input #57
        	Driver: protocol-native.c
        	Owner Module: 10
        	Client: 54
        	Sink: 48
        	Sample Specification: float32le 2ch 48000Hz
        	Channel Map: front-left,front-right
        	Format: pcm, format.sample_format = "\"float32le\""  format.rate = "48000"  format.channels = "2"
        	Corked: no
        	Mute: no
        	Volume: front-left: 52429 /  80% / -5.81 dB,   front-right: 52429 /  80% / -5.81 dB
        	        balance 0.00
        	Properties:
        		application.name = "cs2"
        		application.process.binary = "cs2"
        		media.name = "audio stream #1"
        Sink Input #61
        	Driver: protocol-native.c
        	Mute: yes
        	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
        	Properties:
        		application.name = "WEBRTC VoiceEngine"
        		application.process.binary = "Discord"
        Sink Input #70
        	Mute: no
        	Volume: mono: 39322 /  60% / -13.31 dB
        	Properties:
        		application.name = "Firefox"
        		application.process.binary = "firefox"
        """;

    [Fact]
    public void FindsCs2AndDiscordInPactl()
    {
        var streams = PulseMixer.ParseStreams(SinkInputs);
        Assert.Equal(2, streams.Count);
        Assert.Equal(new PulseMixer.Stream("57", "cs2", 80, false), streams[0]);
        Assert.Equal(new PulseMixer.Stream("61", "Discord", 100, true), streams[1]);
    }

    [Fact]
    public void ReadsTheVolumeOfTheWholeComputer()
    {
        Assert.Equal(65, PulseMixer.ParsePercent("Volume: front-left: 42598 /  65% / -11.22 dB,   front-right: 42598 /  65% / -11.22 dB\n        balance 0.00"));
        Assert.Equal(100, PulseMixer.ParsePercent("Volume: mono: 98304 / 150% / 10.57 dB")); // boosted above 100 shows full
        Assert.Null(PulseMixer.ParsePercent("Connection failure: Connection refused"));
    }

    [Fact]
    public void DrawsTheMatchCardWithoutWindows()
    {
        var match = new SavedMatch
        {
            At = new DateTime(2026, 12, 21, 20, 15, 0),
            MapId = "de_mirage",
            Mode = "Premier",
            Us = 13,
            Them = 9,
            Kills = 24,
            Assists = 5,
            Deaths = 13,
            Headshots = 11,
            KillsSeen = 22,
            BestRound = 4,
            Damage = 2100,
            Rounds = 22,
        };

        byte[] png = MatchCard.Draw(match, photo: null, matchesOnMap: 3);
        using var picture = SKBitmap.Decode(png);
        Assert.Equal(MatchCard.Width, picture.Width);
        Assert.Equal(MatchCard.Height, picture.Height);

        // The coloured band on the left is the win colour, and the words are drawn (light pixels on the dark card).
        Assert.Equal(new SKColor(0x7D, 0xB5, 0xEE), picture.GetPixel(5, 300));
        int light = 0;
        for (int x = 60; x < 600; x += 2)
        {
            light += picture.GetPixel(x, 160).Red > 200 ? 1 : 0;
        }

        Assert.True(light > 20, $"the score was not drawn ({light} light pixels)");
    }
}
