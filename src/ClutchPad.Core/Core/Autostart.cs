using Microsoft.Win32;

namespace ClutchPad.Core;

/// <summary>Start with the computer, for the current user only: the Run key on Windows, an autostart entry on Linux.</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ClutchPad";

    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    private static string DesktopFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config
            ? config
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart",
        "clutch-pad.desktop");

    private static string DesktopEntry =>
        $"""
        [Desktop Entry]
        Type=Application
        Name=Clutch Pad
        Comment=Live CS2 and Discord panel for your tablet
        Exec={Command}
        Icon=clutch-pad
        Terminal=false
        X-GNOME-Autostart-enabled=true

        """;

    public static bool Enabled
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                return File.Exists(DesktopFile) && File.ReadAllText(DesktopFile) == DesktopEntry;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            if (!OperatingSystem.IsWindows())
            {
                if (value)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
                    File.WriteAllText(DesktopFile, DesktopEntry);
                }
                else
                {
                    File.Delete(DesktopFile);
                }

                return;
            }

            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                key.SetValue(ValueName, Command);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
    }
}
