namespace ClutchPad.Audio;

/// <summary>One row of sound on the tablet.</summary>
public sealed record Channel(string Id, string Name, int Volume, bool Muted);

public interface IMixer
{
    IReadOnlyList<Channel> Channels();

    /// <summary>Null when there is no microphone.</summary>
    bool? MicrophoneMuted();

    void SetVolume(string id, double percent);

    void ToggleMute(string id);

    bool ToggleMicrophone();
}

/// <summary>Names shared by every mixer.</summary>
public static class Mixer
{
    /// <summary>The id of the row for the whole computer.</summary>
    public const string Master = "master";
}
