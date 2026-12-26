using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MonitorAndControl.Services;

/// <summary>
/// This PC's address on the home network (for example 192.168.1.20), for the links in phone alerts. A phone on the
/// home Wi-Fi usually cannot resolve the PC's Windows name, but it can always reach its IP address.
/// </summary>
public static class LanAddress
{
    /// <summary>One IPv4 address of one network adapter.</summary>
    public sealed record Candidate(IPAddress Address, NetworkInterfaceType Type, string Name, bool HasGateway);

    /// <summary>
    /// The address to put in links, or null when there is none worth using (then the PC's name is used). When the
    /// dashboard listens on one address only, that one; otherwise the best adapter's address.
    /// </summary>
    public static string? Find(string? bindAddress)
    {
        if (IPAddress.TryParse(bindAddress?.Trim(), out var bound) && bound.AddressFamily == AddressFamily.InterNetwork
            && !bound.Equals(IPAddress.Any) && !IPAddress.IsLoopback(bound))
            return bound.ToString();
        try { return Choose(Candidates())?.ToString(); }
        catch { return null; }
    }

    private static List<Candidate> Candidates()
    {
        var result = new List<Candidate>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var properties = nic.GetIPProperties();
            var hasGateway = properties.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var unicast in properties.UnicastAddresses)
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    result.Add(new Candidate(unicast.Address, nic.NetworkInterfaceType, nic.Name + " " + nic.Description, hasGateway));
        }
        return result;
    }

    /// <summary>
    /// The adapter that leads to the router (it has a default gateway) with a home-network address, on a real
    /// Ethernet or Wi-Fi card. Virtual adapters (Hyper-V, WSL, VirtualBox, VMware, Docker) and VPN addresses only win
    /// when there is nothing better.
    /// </summary>
    public static IPAddress? Choose(IEnumerable<Candidate> candidates) =>
        candidates
            .Where(c => Usable(c.Address) && (c.HasGateway || IsPrivate(c.Address)))
            .OrderByDescending(c => (c.HasGateway ? 8 : 0) + (IsPrivate(c.Address) ? 4 : 0)
                                    + (c.Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                                        or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT ? 2 : 0)
                                    + (LooksVirtual(c.Name) ? 0 : 1))
            .Select(c => c.Address)
            .FirstOrDefault();

    private static bool Usable(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address)
               && !(b[0] == 169 && b[1] == 254) && !(b[0] == 0);
    }

    /// <summary>10.x, 172.16-31.x and 192.168.x: the ranges home routers hand out.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }

    private static readonly string[] VirtualNames = { "vethernet", "hyper-v", "virtual", "vmware", "virtualbox", "wsl", "docker", "loopback", "npcap" };

    private static bool LooksVirtual(string name) =>
        VirtualNames.Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase));
}
