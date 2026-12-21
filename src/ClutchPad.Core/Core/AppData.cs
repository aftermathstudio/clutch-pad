using System.Security.Cryptography;
using System.Text.Json;

namespace ClutchPad.Core;

/// <summary>What the app remembers between starts. Saved as settings.json in the data folder.</summary>
public sealed class Settings
{
    /// <summary>Secret shared with CS2, so no other program on this PC can send fake matches.</summary>
    public string GameToken { get; set; } = "";

    /// <summary>Optional: the address to show for the tablet, when the app picks the wrong network adapter.</summary>
    public string? Address { get; set; }

    /// <summary>Optional: the Premier maps, for example ["de_mirage", "de_nuke"], when the app cannot find them.</summary>
    public List<string>? PremierMaps { get; set; }

    /// <summary>The note about the tray icon has been shown once.</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>How often the tablet asked for a coffee, and whether the coffee was chosen.</summary>
    public int SupportAsks { get; set; }

    public bool SupportGiven { get; set; }

    /// <summary>The Premier maps seen last, to notice a new season, and what changed then.</summary>
    public List<string>? KnownSeason { get; set; }

    public DateTime? SeasonChanged { get; set; }

    public List<string> SeasonAdded { get; set; } = [];

    public List<string> SeasonRemoved { get; set; } = [];

    /// <summary>The newer, scoreboard look on the tablet instead of the classic one.</summary>
    public bool ProTheme { get; set; }

    /// <summary>Ask GitHub twice a day whether a new version is out. Installing always waits for you.</summary>
    public bool CheckUpdates { get; set; } = true;
}

/// <summary>The data folder, the settings and the log.</summary>
public static class AppData
{
    private const long MaxLogBytes = 500_000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object LogGate = new();

    /// <summary>%APPDATA%\ClutchPad, or the folder in CLUTCHPAD_DATA (for development).</summary>
    public static string Folder { get; } = Directory.CreateDirectory(
        Environment.GetEnvironmentVariable("CLUTCHPAD_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClutchPad")).FullName;

    public static string ArtFolder => Path.Combine(Folder, "art");
    public static Settings Settings { get; private set; } = new();

    public static string PathOf(string file) => Path.Combine(Folder, file);

    public static void Load()
    {
        Settings = Read<Settings>("settings.json") ?? new Settings();
        if (Settings.GameToken.Length < 32)
        {
            Settings.GameToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            Save();
        }
    }

    public static void Save() => Write("settings.json", Settings);

    public static T? Read<T>(string file) where T : class
    {
        try
        {
            string path = PathOf(file);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log($"{file} could not be read: {e.Message}");
            return null;
        }
    }

    public static void Write<T>(string file, T value)
    {
        try
        {
            // Write next to the old file first, so a crash never leaves half a file behind.
            string path = PathOf(file);
            File.WriteAllText(path + ".new", JsonSerializer.Serialize(value, Json));
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"{file} could not be saved: {e.Message}");
        }
    }

    public static void Log(string text)
    {
        lock (LogGate)
        {
            try
            {
                string path = PathOf("clutchpad.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    File.Delete(path);
                }

                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The log is only a help. Never stop for it.
            }
        }
    }
}
