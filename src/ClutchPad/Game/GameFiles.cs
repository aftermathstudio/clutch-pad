using System.Diagnostics;
using System.Text.RegularExpressions;
using ClutchPad.Core;
using Microsoft.Win32;

namespace ClutchPad.Game;

/// <summary>Finds the installed game and puts the Game State Integration file in its cfg folder.</summary>
public static partial class GameFiles
{
    private const string ConfigName = "gamestate_integration_clutchpad.cfg";
    private const string GameFolder = @"steamapps\common\Counter-Strike Global Offensive\game\csgo";

    /// <summary>The folder ...\game\csgo, or null when CS2 is not installed.</summary>
    public static string? Find()
    {
        try
        {
            if (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") is not string steam)
            {
                return null;
            }

            // Steam can keep games on several drives. This file lists them all.
            string libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(libraries))
            {
                return null;
            }

            return LibraryPath().Matches(File.ReadAllText(libraries))
                .Select(m => Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), GameFolder))
                .FirstOrDefault(Directory.Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppData.Log("Looking for CS2: " + e.Message);
            return null;
        }
    }

    public static bool IsRunning()
    {
        var found = Process.GetProcessesByName("cs2");
        foreach (var process in found)
        {
            process.Dispose();
        }

        return found.Length > 0;
    }

    /// <summary>
    /// Writes the official Game State Integration file. CS2 reads it when it starts and from then on posts the state
    /// of your own match to this PC. Nothing in the game is changed.
    /// </summary>
    public static bool InstallFeed(string gameFolder, int port, string token, out bool changed)
    {
        changed = false;
        try
        {
            string path = Path.Combine(gameFolder, "cfg", ConfigName);
            string wanted = FeedConfig(port, token);
            if (!File.Exists(path) || File.ReadAllText(path) != wanted)
            {
                File.WriteAllText(path, wanted);
                changed = true;
                AppData.Log("Match feed set up in " + path);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppData.Log("Match feed could not be set up: " + e.Message);
            return false;
        }
    }

    internal static string FeedConfig(int port, string token) =>
        $$"""
        "Clutch Pad"
        {
            "uri" "http://127.0.0.1:{{port}}/gsi"
            "timeout" "2.0"
            "buffer" "0.1"
            "throttle" "0.25"
            "heartbeat" "10.0"
            "auth"
            {
                "token" "{{token}}"
            }
            "data"
            {
                "provider" "1"
                "map" "1"
                "round" "1"
                "player_id" "1"
                "player_state" "1"
                "player_match_stats" "1"
                "player_weapons" "1"
                "map_round_wins" "1"
                "allplayers_id" "1"
                "allplayers_state" "1"
                "allplayers_match_stats" "1"
                "allplayers_weapons" "1"
                "allplayers_position" "1"
            }
        }
        """;

    [GeneratedRegex("\"path\"\\s+\"(.+?)\"")]
    private static partial Regex LibraryPath();
}
