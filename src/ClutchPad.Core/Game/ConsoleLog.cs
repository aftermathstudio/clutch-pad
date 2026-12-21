using System.Text;
using System.Text.RegularExpressions;
using ClutchPad.Core;

namespace ClutchPad.Game;

/// <summary>
/// Follows the console log that CS2 writes with the official launch option -condebug, as any text file. It reads
/// what the game prints for you anyway: that a match was found, and the damage report of each round.
/// </summary>
public sealed partial class ConsoleLog
{
    public const string FileName = "console.log";
    private const int MaxRead = 1 << 20;
    private readonly StringBuilder _rest = new();
    private string? _path;
    private long _position = -1;

    /// <summary>CS2 has found a match and shows the button to accept it.</summary>
    public event Action? MatchFound;

    /// <summary>Everyone accepted the match (the map vote or the loading screen comes next), so the alert can go.</summary>
    public event Action? MatchAccepted;

    /// <summary>A damage report: damage done to each player hit, in the round just reported.</summary>
    public event Action<IReadOnlyDictionary<string, int>>? DamageReported;

    /// <summary>The log was written to while the game ran. False until it is.</summary>
    public bool Active { get; private set; }

    /// <summary>Reads what was added since the last call. Call it often while the game runs.</summary>
    public void Poll(string? gameFolder, bool gameRunning)
    {
        if (gameFolder == null)
        {
            return;
        }

        string path = Path.Combine(gameFolder, FileName);
        if (path != _path)
        {
            _path = path;
            _position = -1;
        }

        try
        {
            if (!File.Exists(path))
            {
                Active = false;
                return;
            }

            var info = new FileInfo(path);
            if (_position < 0 || info.Length < _position)
            {
                // Start at the end: what was written before is old. A shorter file was started again.
                _position = _position < 0 ? info.Length : 0;
                _rest.Clear();
            }

            Active = gameRunning && DateTime.Now - info.LastWriteTime < TimeSpan.FromHours(12)
                     || Active && gameRunning;
            if (info.Length == _position)
            {
                return;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = Math.Max(_position, info.Length - MaxRead);
            var bytes = new byte[info.Length - stream.Position];
            int read = stream.Read(bytes);
            _position = stream.Position;
            Active = true;
            Take(Encoding.UTF8.GetString(bytes, 0, read));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppData.Log("Console log: " + e.Message);
        }
    }

    /// <summary>Takes new text of the log. Lines may come in parts.</summary>
    internal void Take(string text)
    {
        _rest.Append(text);
        string all = _rest.ToString();
        int end = all.LastIndexOf('\n');
        if (end < 0)
        {
            return;
        }

        _rest.Clear().Append(all[(end + 1)..]);
        Dictionary<string, int>? given = null;
        foreach (string raw in all[..end].Split('\n'))
        {
            string line = Timestamp().Replace(raw.TrimEnd('\r'), "");
            // CS2 confirms the reserved server in stages: [1] when the match is found and the accept button shows,
            // [2] when everyone has accepted, [3] after the map vote of Premier, right before the loading screen.
            if (Confirmed().Match(line) is { Success: true } confirmed)
            {
                if (confirmed.Groups[1].Value is "" or "1")
                {
                    MatchFound?.Invoke();
                }
                else
                {
                    MatchAccepted?.Invoke();
                }
            }
            else if (line.StartsWith("ChangeGameUIState:", StringComparison.Ordinal)
                     && line.EndsWith("-> CSGO_GAME_UI_STATE_LOADINGSCREEN", StringComparison.Ordinal))
            {
                MatchAccepted?.Invoke();
            }
            else if (DamageGiven().Match(line) is { Success: true } hit)
            {
                given ??= [];
                given[hit.Groups[1].Value] = int.Parse(hit.Groups[2].Value);
            }
            else if (given != null && !line.StartsWith("Damage Taken", StringComparison.Ordinal) && !line.StartsWith("---", StringComparison.Ordinal)
                     && !line.StartsWith("Player:", StringComparison.Ordinal))
            {
                DamageReported?.Invoke(given);
                given = null;
            }
        }

        if (given != null)
        {
            DamageReported?.Invoke(given);
        }
    }

    [GeneratedRegex(@"Server confirmed all players(?:\s+\S+\s+\[(\d+)\])?")]
    private static partial Regex Confirmed();

    [GeneratedRegex(@"^\d\d/\d\d \d\d:\d\d:\d\d\s+")]
    private static partial Regex Timestamp();

    [GeneratedRegex("^Damage Given to \"(.+)\" - (\\d+) in \\d+ hits?\\s*$")]
    private static partial Regex DamageGiven();
}
