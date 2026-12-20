using System.Diagnostics;
using System.Runtime.InteropServices;
using ClutchPad.Core;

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

/// <summary>The volume of CS2, Discord and the whole PC, like the Windows volume mixer, and the microphone.</summary>
public sealed class Mixer : IMixer
{
    public const string Master = "master";

    private static readonly (string Process, string Name)[] Programs = [("cs2", "CS2"), ("Discord", "Discord")];

    public IReadOnlyList<Channel> Channels() => Try<IReadOnlyList<Channel>>([], () =>
    {
        var found = new Dictionary<string, (Channel Channel, bool Active)>();
        ForEachSession((process, active, volume) =>
        {
            string name = Programs.First(p => p.Process == process).Name;
            volume.GetMasterVolume(out float level);
            volume.GetMute(out bool muted);
            if (active || !found.TryGetValue(process, out var earlier) || !earlier.Active)
            {
                found[process] = (new Channel(process, name, Percent(level), muted), active);
            }
        });

        var rows = Programs.Where(p => found.ContainsKey(p.Process)).Select(p => found[p.Process].Channel).ToList();
        if (Endpoint(DataFlow.Output, Role.Multimedia) is { } speakers)
        {
            speakers.GetMasterVolumeLevelScalar(out float level);
            speakers.GetMute(out bool muted);
            rows.Add(new Channel(Master, "Master", Percent(level), muted));
        }

        return rows;
    });

    public void SetVolume(string id, double percent) => Try(false, () =>
    {
        float level = (float)Math.Clamp(percent / 100, 0, 1);
        var context = Guid.Empty;
        if (id == Master)
        {
            Endpoint(DataFlow.Output, Role.Multimedia)?.SetMasterVolumeLevelScalar(level, ref context);
            return true;
        }

        ForEachSession((process, _, volume) =>
        {
            if (process != id)
            {
                return;
            }

            volume.SetMasterVolume(level, ref context);
            if (level > 0)
            {
                volume.SetMute(false, ref context);
            }
        });
        return true;
    });

    public void ToggleMute(string id) => Try(false, () =>
    {
        var context = Guid.Empty;
        if (id == Master)
        {
            if (Endpoint(DataFlow.Output, Role.Multimedia) is { } speakers)
            {
                speakers.GetMute(out bool muted);
                speakers.SetMute(!muted, ref context);
            }

            return true;
        }

        bool? target = null; // a program can have several sounds: all get the same state
        ForEachSession((process, _, volume) =>
        {
            if (process != id)
            {
                return;
            }

            if (target == null)
            {
                volume.GetMute(out bool muted);
                target = !muted;
            }

            volume.SetMute(target.Value, ref context);
        });
        return true;
    });

    public bool? MicrophoneMuted() => Try<bool?>(null, () =>
    {
        if (Microphone() is not { } microphone)
        {
            return null;
        }

        microphone.GetMute(out bool muted);
        return muted;
    });

    public bool ToggleMicrophone() => Try(false, () =>
    {
        if (MicrophoneMuted() is not { } muted)
        {
            return false;
        }

        // Windows can use one microphone for calls and another for everything else.
        var context = Guid.Empty;
        foreach (var role in new[] { Role.Communications, Role.Console })
        {
            Endpoint(DataFlow.Input, role)?.SetMute(!muted, ref context);
        }

        return true;
    });

    private static T Try<T>(T fallback, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            AppData.Log("Sound: " + e.Message);
            return fallback;
        }
    }

    private static int Percent(float level) => (int)Math.Round(level * 100);

    private static IAudioEndpointVolume? Microphone() =>
        Endpoint(DataFlow.Input, Role.Communications) ?? Endpoint(DataFlow.Input, Role.Console);

    private static IAudioEndpointVolume? Endpoint(DataFlow flow, Role role)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (devices.GetDefaultAudioEndpoint(flow, role, out var device) != 0)
        {
            return null;
        }

        var id = typeof(IAudioEndpointVolume).GUID;
        return device.Activate(ref id, ClsCtxAll, IntPtr.Zero, out object volume) == 0 ? (IAudioEndpointVolume)volume : null;
    }

    /// <summary>Goes through every output: Discord may use the headset while the game uses the speakers.</summary>
    private static void ForEachSession(Action<string, bool, ISimpleAudioVolume> action)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (devices.EnumAudioEndpoints(DataFlow.Output, ActiveDevices, out var outputs) != 0)
        {
            return;
        }

        outputs.GetCount(out uint count);
        for (uint i = 0; i < count; i++)
        {
            var id = typeof(IAudioSessionManager2).GUID;
            if (outputs.Item(i, out var device) != 0
                || device.Activate(ref id, ClsCtxAll, IntPtr.Zero, out object manager) != 0
                || ((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions) != 0)
            {
                continue;
            }

            sessions.GetCount(out int sessionCount);
            for (int s = 0; s < sessionCount; s++)
            {
                if (sessions.GetSession(s, out object session) == 0
                    && session is IAudioSessionControl2 control
                    && session is ISimpleAudioVolume volume
                    && control.GetState(out var state) == 0
                    && state != SessionState.Expired
                    && ProcessName(control) is { } name
                    && Programs.Any(p => p.Process == name))
                {
                    action(name, state == SessionState.Active, volume);
                }
            }
        }
    }

    private static string? ProcessName(IAudioSessionControl2 control)
    {
        if (control.GetProcessId(out uint pid) != 0 || pid == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return null; // it has just closed
        }
    }

    // ---------- Windows Core Audio. Only the functions in use have real names and parameters. ----------

    private const int ClsCtxAll = 23;
    private const int ActiveDevices = 1;

    private enum DataFlow
    {
        Output = 0,
        Input = 1,
    }

    private enum Role
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2,
    }

    private enum SessionState
    {
        Inactive = 0,
        Active = 1,
        Expired = 2,
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(DataFlow flow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(DataFlow flow, Role role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void Unused1();
        void Unused2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out SessionState state);
        void Unused1();
        void Unused2();
        void Unused3();
        void Unused4();
        void Unused5();
        void Unused6();
        void Unused7();
        void Unused8();
        void Unused9();
        void Unused10();
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void Unused1();
        void Unused2();
        void Unused3();
        void Unused4();
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        void Unused5();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void Unused6();
        void Unused7();
        void Unused8();
        void Unused9();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
