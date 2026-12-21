using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ClutchPad.Core;

/// <summary>
/// New versions from the GitHub releases of Clutch Pad. Checking only asks GitHub where its "latest release" link
/// points, with no account and nothing about you. Installing happens only when you choose it: the new file is
/// downloaded, checked against the signature of the project's release key, put in place of this one, and started.
/// </summary>
public sealed partial class Updater
{
    /// <summary>The public half of the release key. The private half never leaves the computer that builds releases.</summary>
    internal const string PublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEGN75U2KEnAodJam4ZUO7hBybPn5djZMiSl4lIoTrlR7dZ9YesY+ZEjaYlZoUbeai4js0UY3dnfIwyzX6MFHJRQ==";

    public const string ReleasesPage = "https://github.com/aftermathstudio/clutch-pad/releases";

    // For development only: another address that serves releases the same way. The signature is still required.
    private static readonly string Releases = Environment.GetEnvironmentVariable("CLUTCHPAD_UPDATES") is { Length: > 0 } other
        ? other.TrimEnd('/')
        : ReleasesPage;

    private readonly HttpClient _ask = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _download = new() { Timeout = TimeSpan.FromMinutes(5) };
    private string? _logged;

    public Updater()
    {
        foreach (var http in new[] { _ask, _download })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ClutchPad/" + Host.Version);
        }
    }

    /// <summary>The newer version that is out, such as "1.6.0", or null.</summary>
    public string? Available { get; private set; }

    /// <summary>From 0 to 1 while the new version downloads, else null.</summary>
    public double? Progress { get; private set; }

    /// <summary>Why the last install did not work, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The file of this version's download on GitHub.</summary>
    public static string AssetName => OperatingSystem.IsWindows() ? "ClutchPad.exe" : "clutch-pad-linux-x64";

    /// <summary>Asks GitHub for the newest version, if the setting allows it.</summary>
    public async Task Check()
    {
        if (!AppData.Settings.CheckUpdates)
        {
            Available = null;
            return;
        }

        try
        {
            using var answer = await _ask.GetAsync(Releases + "/latest");
            Available = NewerVersion(answer.Headers.Location?.ToString(), Host.Version);
            if (Available != null && Available != _logged)
            {
                _logged = Available;
                AppData.Log($"Version {Available} is out");
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // No internet, or GitHub is away: try again at the next check.
        }
    }

    /// <summary>The version in a link such as ".../releases/tag/v1.6.0" when it is newer than this one.</summary>
    internal static string? NewerVersion(string? link, string current)
    {
        if (link == null || TagLink().Match(link) is not { Success: true } tag
            || !Version.TryParse(tag.Groups[1].Value, out var latest) || !Version.TryParse(current, out var mine))
        {
            return null;
        }

        return latest > mine ? tag.Groups[1].Value : null;
    }

    /// <summary>
    /// Downloads, checks and puts the new version in place, then starts it. True when the new version was started:
    /// this one must quit right away. <paramref name="startArguments"/> go to the new version.
    /// </summary>
    public async Task<bool> Install(params string[] startArguments)
    {
        string? version = Available;
        string? program = Environment.ProcessPath;
        Problem = null;
        if (version == null || Progress != null)
        {
            return false;
        }

        if (program == null || Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            Problem = "This copy runs from the source code. Update it with git.";
            return false;
        }

        // Windows starts programs by the .exe at the end of the name.
        string fresh = OperatingSystem.IsWindows() ? Path.ChangeExtension(program, ".new.exe") : program + ".new";
        try
        {
            Progress = 0;
            string address = $"{Releases}/download/v{version}/{AssetName}";
            byte[] data = await Download(address);
            string signature = await _download.GetStringAsync(address + ".sig");
            if (!Verify(data, signature, PublicKey))
            {
                Problem = "The download did not pass the signature check, so it was not installed.";
                AppData.Log($"Update {version}: signature check failed");
                return false;
            }

            // A running single-file program reads from its own file, so this one stays as it is: the new version,
            // saved beside it, waits until this one has quit and then copies itself into place.
            await File.WriteAllBytesAsync(fresh, data);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(fresh, (UnixFileMode)0b111_101_101);
            }

            AppData.Log($"Update {version} downloaded and checked, installing it");
            Start(fresh, ["--install-update", Id(Environment.ProcessId), program, .. startArguments]);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            Problem = "The download did not work. Check the internet connection and try again.";
            AppData.Log("Update: " + e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Problem = $"Clutch Pad cannot replace its own file in {Path.GetDirectoryName(program)}. Download the new version from GitHub instead.";
            AppData.Log("Update: " + e.Message);
        }
        finally
        {
            Progress = null;
        }

        TryDelete(fresh);
        return false;
    }

    /// <summary>
    /// Call first at the start. The new version, started from its download beside the old file, waits for the old
    /// version to quit, copies itself over it and starts it there: then this process has to quit (true). Started
    /// there, it waits for that helper to end and removes the download.
    /// </summary>
    public static bool FinishUpdate(string[] args)
    {
        int at = Array.IndexOf(args, "--install-update");
        if (at >= 0 && at + 2 < args.Length && int.TryParse(args[at + 1], out int old))
        {
            string target = args[at + 2];
            string[] rest = [.. args[..at], .. args[(at + 3)..]];
            WaitFor(old);
            string self = Environment.ProcessPath!;
            try
            {
                CopyOver(self, target);
                AppData.Log("Update installed");
                Start(target, ["--updated", Id(Environment.ProcessId), self, .. rest]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppData.Log("Update could not be put in place: " + e.Message);
                Start(target, rest); // the old version, so that Clutch Pad still runs
            }

            return true;
        }

        at = Array.IndexOf(args, "--updated");
        if (at >= 0 && at + 2 < args.Length && int.TryParse(args[at + 1], out int helper))
        {
            WaitFor(helper);
            TryDelete(args[at + 2]);
        }

        return false;
    }

    private static string Id(int process) => process.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void Start(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process.Start(start)?.Dispose();
    }

    private static void WaitFor(int process)
    {
        try
        {
            using var running = Process.GetProcessById(process);
            running.WaitForExit(15_000);
        }
        catch (ArgumentException)
        {
            // It has quit already.
        }
    }

    /// <summary>Copies the new version over the old file. A virus scanner may hold the file for a moment.</summary>
    private static void CopyOver(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Copy(from, to, overwrite: true);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(to, (UnixFileMode)0b111_101_101);
                }

                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(500);
            }
        }
    }

    internal static bool Verify(byte[] data, string signature, string publicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private async Task<byte[]> Download(string address)
    {
        using var answer = await _download.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
        answer.EnsureSuccessStatusCode();
        long total = answer.Content.Headers.ContentLength ?? 0;
        await using var stream = await answer.Content.ReadAsStreamAsync();
        using var memory = new MemoryStream(total > 0 ? (int)total : 0);
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            memory.Write(buffer, 0, read);
            Progress = total > 0 ? Math.Min(0.99, (double)memory.Length / total) : 0;
        }

        return memory.ToArray();
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"/tag/v(\d+\.\d+\.\d+)/?$")]
    private static partial Regex TagLink();
}
