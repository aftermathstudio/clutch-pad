namespace ClutchPad.Core;

/// <summary>
/// The friendly ask for a coffee. The tablet shows it after the first finished match and once more after
/// <see cref="SecondAsk"/> matches, never during a match, and never again after a tap on the coffee.
/// Nothing is counted or sent anywhere: the answer only stays in the settings on this PC.
/// </summary>
public static class Support
{
    public const string Page = "https://buymeacoffee.com/aftermathstudio";
    private const int SecondAsk = 25;

    public static bool ShouldAsk(int matches)
    {
        var settings = AppData.Settings;
        return !settings.SupportGiven
            && (settings.SupportAsks == 0 && matches >= 1 || settings.SupportAsks == 1 && matches >= SecondAsk);
    }

    public static void Answer(bool gave)
    {
        AppData.Settings.SupportAsks++;
        AppData.Settings.SupportGiven |= gave;
        AppData.Save();
    }
}
