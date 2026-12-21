using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ClutchPad.Core;

namespace ClutchPad.Server;

/// <summary>Finds the address a tablet can reach, and opens the Windows Firewall for the home network only.</summary>
public static class LocalNetwork
{
    private const string RuleName = "Clutch Pad";
    private static readonly string[] VirtualAdapters =
        ["virtual", "hyper-v", "vpn", "tap-", "wireguard", "wintun", "tailscale", "zerotier", "vmware", "docker",
            "virbr", "veth", "br-", "wg", "tun", "lxc", "lxd", "podman", "vboxnet", "zt"];

    /// <summary>The address to type on the tablet.</summary>
    public static IPAddress Address()
    {
        if (IPAddress.TryParse(AppData.Settings.Address, out var chosen))
        {
            return chosen;
        }

        return Adapters().OrderByDescending(a => a.Score).Select(a => a.Address).FirstOrDefault() ?? IPAddress.Loopback;
    }

    /// <summary>True for this PC itself and for devices in one of its own networks.</summary>
    public static bool IsNeighbour(IPAddress? remote)
    {
        if (remote == null)
        {
            return false;
        }

        remote = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        return IPAddress.IsLoopback(remote)
            || (remote.AddressFamily == AddressFamily.InterNetwork
                && Adapters().Any(a => SameNetwork(a.Address, remote, a.Mask)));
    }

    internal static bool SameNetwork(IPAddress one, IPAddress other, IPAddress mask)
    {
        byte[] a = one.GetAddressBytes(), b = other.GetAddressBytes(), m = mask.GetAddressBytes();
        return a.Length == b.Length && a.Zip(b, m).All(x => (x.First & x.Third) == (x.Second & x.Third));
    }

    /// <summary>Asks Windows for permission once. Returns false when the player says no.</summary>
    public static async Task<bool> OpenFirewall(int port)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true; // Linux desktops usually have no firewall on; the README says what to do with ufw
        }

        try
        {
            // One port, and only for devices in the same network.
            string rule = $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=TCP "
                + $"localport={port} remoteip=localsubnet profile=any";
            using var netsh = Process.Start(new ProcessStartInfo("netsh.exe", rule)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            await netsh!.WaitForExitAsync();
            return netsh.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    public static bool FirewallIsOpen(int port)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            foreach (dynamic rule in policy.Rules)
            {
                if ((string)rule.Name == RuleName && (bool)rule.Enabled && (string)rule.LocalPorts == port.ToString())
                {
                    return true;
                }
            }
        }
        catch (Exception e)
        {
            AppData.Log("Firewall: " + e.Message);
        }

        return false;
    }

    private static List<Adapter> Adapters()
    {
        var found = new List<Adapter>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up
                || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            var properties = network.GetIPProperties();
            string name = (network.Name + " " + network.Description).ToLowerInvariant();
            int score = 0;
            score += properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) ? 4 : 0;
            score += VirtualAdapters.Any(name.Contains) ? 0 : 2;
            score += network.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                ? 1
                : 0;
            found.AddRange(properties.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => new Adapter(a.Address, a.IPv4Mask, score)));
        }

        return found;
    }

    private sealed record Adapter(IPAddress Address, IPAddress Mask, int Score);
}
