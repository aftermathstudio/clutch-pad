using System.Security.Cryptography;
using System.Text;

namespace ClutchPad.Server;

public enum PairResult
{
    Paired,
    WrongCode,
    NoCode,
}

/// <summary>
/// Decides which tablets may connect. A tablet trades a one-time code for a long random key in a cookie.
/// Only a fingerprint of that key is stored on the PC.
/// </summary>
public sealed class Pairing(IEnumerable<string> devices, Func<DateTime>? now = null)
{
    private const int MaxTries = 5;
    private static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    private readonly HashSet<string> _devices = [.. devices];
    private string? _code;
    private DateTime _codeEnds;
    private int _tries;

    /// <summary>The list of paired tablets has changed and should be stored.</summary>
    public event Action<IReadOnlyCollection<string>>? DevicesChanged;

    public int DeviceCount
    {
        get
        {
            lock (_gate)
            {
                return _devices.Count;
            }
        }
    }

    /// <summary>A fresh code of 6 digits. It works once, for 10 minutes, and ends after 5 wrong tries.</summary>
    public string NewCode()
    {
        lock (_gate)
        {
            _tries = 0;
            _codeEnds = _now() + CodeLife;
            return _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        }
    }

    public void EndCode()
    {
        lock (_gate)
        {
            _code = null;
        }
    }

    public PairResult TryPair(string code, out string key)
    {
        key = "";
        HashSet<string> devices;
        lock (_gate)
        {
            if (_code == null || _now() > _codeEnds || ++_tries > MaxTries)
            {
                _code = null;
                return PairResult.NoCode;
            }

            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(_code)))
            {
                return PairResult.WrongCode;
            }

            _code = null;
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            _devices.Add(Fingerprint(key));
            devices = [.. _devices];
        }

        DevicesChanged?.Invoke(devices);
        return PairResult.Paired;
    }

    public bool IsPaired(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        lock (_gate)
        {
            return _devices.Contains(Fingerprint(key));
        }
    }

    public void ForgetAll()
    {
        lock (_gate)
        {
            _devices.Clear();
        }

        DevicesChanged?.Invoke([]);
    }

    private static string Fingerprint(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
