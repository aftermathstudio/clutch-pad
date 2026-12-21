using System.Text;
using System.Text.RegularExpressions;
using ClutchPad.Core;

namespace ClutchPad.Game;

/// <summary>
/// The maps of the current Premier season. CS2 carries one list for each season in its program file, oldest first.
/// The newest list is read from the copy of the game on this PC, so a new season shows up here by itself as soon as
/// Steam has updated the game. The file is only read from disk. The running game is never touched.
/// </summary>
public static partial class PremierMaps
{
    private const int FewestMaps = 5;
    private const int MostMaps = 12;

    public static IReadOnlyList<string> Read(string gameFolder)
    {
        string program = OperatingSystem.IsWindows()
            ? Path.Combine(gameFolder, "bin", "win64", "client.dll")
            : Path.Combine(gameFolder, "bin", "linuxsteamrt64", "libclient.so");
        try
        {
            if (!File.Exists(program))
            {
                return [];
            }

            using var stream = new FileStream(
                program, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            return Newest(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppData.Log("The Premier maps could not be read: " + e.Message);
            return [];
        }
    }

    /// <summary>The last list of maps in the data, or nothing when the game has changed how it stores them.</summary>
    internal static IReadOnlyList<string> Newest(byte[] data) =>
        MapList().Matches(Encoding.Latin1.GetString(data))
            .Select(m => m.Groups[1].Value.Split(','))
            .LastOrDefault(maps => maps.Length is >= FewestMaps and <= MostMaps && maps.Distinct().Count() == maps.Length)
        ?? [];

    // A whole text of map names with commas between them, with the zero bytes that surround it.
    [GeneratedRegex(@"\0((?:(?:de|cs)_[a-z0-9_]+,)+(?:de|cs)_[a-z0-9_]+)\0")]
    private static partial Regex MapList();
}
