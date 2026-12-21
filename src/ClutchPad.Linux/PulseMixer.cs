using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ClutchPad.Audio;
using ClutchPad.Core;

namespace ClutchPad.Linux;

/// <summary>
/// The volume of CS2, Discord and the whole computer through pactl, which PulseAudio and PipeWire both answer.
/// </summary>
public sealed partial class PulseMixer : IMixer
{
    private static readonly (string Id, string Name, string[] Match)[] Programs =
    [
        ("cs2", "CS2", ["cs2"]),
        ("Discord", "Discord", ["discord"]),
    ];

    private bool _missingLogged;

    public IReadOnlyList<Channel> Channels()
    {
        var rows = new List<Channel>();
        var streams = Streams();
        foreach (var (id, name, _) in Programs)
        {
            if (streams.FirstOrDefault(s => s.Program == id) is { } first)
            {
                rows.Add(new Channel(id, name, first.Volume, first.Muted));
            }
        }

        if (Run("get-sink-volume", "@DEFAULT_SINK@") is { } volume && ParsePercent(volume) is { } level)
        {
            bool muted = Run("get-sink-mute", "@DEFAULT_SINK@")?.Contains("yes", StringComparison.Ordinal) == true;
            rows.Add(new Channel(Mixer.Master, "Master", level, muted));
        }

        return rows;
    }

    public bool? MicrophoneMuted() => Run("get-source-mute", "@DEFAULT_SOURCE@") is { } answer
        ? answer.Contains("yes", StringComparison.Ordinal)
        : null;

    public void SetVolume(string id, double percent)
    {
        string level = $"{Math.Clamp((int)Math.Round(percent), 0, 100)}%";
        if (id == Mixer.Master)
        {
            Run("set-sink-volume", "@DEFAULT_SINK@", level);
            return;
        }

        foreach (var stream in Streams().Where(s => s.Program == id))
        {
            Run("set-sink-input-volume", stream.Index, level);
        }
    }

    public void ToggleMute(string id)
    {
        if (id == Mixer.Master)
        {
            Run("set-sink-mute", "@DEFAULT_SINK@", "toggle");
            return;
        }

        var streams = Streams().Where(s => s.Program == id).ToList();
        string wanted = streams.Any(s => !s.Muted) ? "1" : "0"; // all of a program's streams together
        foreach (var stream in streams)
        {
            Run("set-sink-input-mute", stream.Index, wanted);
        }
    }

    public bool ToggleMicrophone()
    {
        Run("set-source-mute", "@DEFAULT_SOURCE@", "toggle");
        return MicrophoneMuted() == true;
    }

    /// <summary>The streams that CS2 and Discord play, read from the plain text of pactl list sink-inputs.</summary>
    private List<Stream> Streams() => Run("list", "sink-inputs") is { } text ? ParseStreams(text) : [];

    internal static List<Stream> ParseStreams(string text)
    {
        var found = new List<Stream>();
        foreach (string block in text.Split("Sink Input #").Where(b => b.Length > 0 && char.IsAsciiDigit(b[0])))
        {
            string index = block[..block.IndexOfAny(['\r', '\n'])].Trim();
            string who = string.Join(' ', Property().Matches(block)
                .Where(m => m.Groups[1].Value is "application.process.binary" or "application.name" or "application.id")
                .Select(m => m.Groups[2].Value)).ToLowerInvariant();
            var program = Programs.FirstOrDefault(p => p.Match.Any(who.Contains));
            if (program.Id == null || ParsePercent(block) is not { } level)
            {
                continue;
            }

            bool muted = MuteLine().Match(block) is { Success: true } mute && mute.Groups[1].Value == "yes";
            found.Add(new Stream(index, program.Id, level, muted));
        }

        return found;
    }

    private string? Run(params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo("pactl")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                Environment = { ["LC_ALL"] = "C" }, // the words of pactl's answers are read below
            };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);
            return process.ExitCode == 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            if (!_missingLogged)
            {
                _missingLogged = true;
                AppData.Log("Sound: pactl was not found. Install pulseaudio-utils (or pipewire-pulse) for the sliders.");
            }

            return null;
        }
    }

    internal sealed record Stream(string Index, string Program, int Volume, bool Muted);

    /// <summary>The percent in an answer such as "Volume: front-left: 52428 /  80% / -5.81 dB, ...".</summary>
    internal static int? ParsePercent(string text) => Percent().Match(text) is { Success: true } level
        ? Math.Min(100, int.Parse(level.Groups[1].Value, CultureInfo.InvariantCulture))
        : null;

    [GeneratedRegex(@"Volume:[^\n]*?(\d+)%")]
    private static partial Regex Percent();

    [GeneratedRegex(@"^\s*Mute:\s*(yes|no)", RegexOptions.Multiline)]
    private static partial Regex MuteLine();

    [GeneratedRegex("^\\s*([a-z.]+) = \"([^\"]*)\"", RegexOptions.Multiline)]
    private static partial Regex Property();
}
