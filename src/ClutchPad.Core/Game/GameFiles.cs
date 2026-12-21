using System.Diagnostics;
using System.Text.RegularExpressions;
using ClutchPad.Core;
using Microsoft.Win32;

namespace ClutchPad.Game;

/// <summary>Finds the installed game and puts the Game State Integration file in its cfg folder.</summary>
public static partial class GameFiles
{
    // A copy with its own data folder (for development) gets its own file, so it never changes the installed one's.
    private static readonly string ConfigName = Environment.GetEnvironmentVariable("CLUTCHPAD_DATA") is { Length: > 0 }
        ? "gamestate_integration_clutchpad_dev.cfg"
        : "gamestate_integration_clutchpad.cfg";
    private static readonly string GameFolder = Path.Combine("steamapps", "common", "Counter-Strike Global Offensive", "game", "csgo");

    /// <summary>The folder ...\game\csgo, or null when CS2 is not installed.</summary>
    public static string? Find()
    {
        try
        {
            foreach (string steam in SteamFolders())
            {
                // Steam can keep games on several drives. This file lists them all.
                string libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(libraries))
                {
                    continue;
                }

                string? found = LibraryPath().Matches(File.ReadAllText(libraries))
                    .Select(m => Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), GameFolder))
                    .Append(Path.Combine(steam, GameFolder))
                    .FirstOrDefault(Directory.Exists);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppData.Log("Looking for CS2: " + e.Message);
            return null;
        }
    }

    /// <summary>Where Steam may be: the registry on Windows; on Linux the usual, Flatpak and Snap homes.</summary>
    private static IEnumerable<string> SteamFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            if (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") is string steam)
            {
                yield return steam;
            }

            yield break;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(home, ".local", "share");
        string[] places =
        [
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".steam", "root"),
            Path.Combine(data, "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
            Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"),
        ];
        foreach (string place in places.Where(Directory.Exists).DistinctBy(Real))
        {
            yield return place;
        }
    }

    private static string Real(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? folder;
        }
        catch (IOException)
        {
            return folder;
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
