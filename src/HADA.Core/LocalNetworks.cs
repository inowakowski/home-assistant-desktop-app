using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HADA.Core;

/// <param name="Name">What the system calls it, e.g. <c>Wi-Fi</c> or <c>eth0</c>; the bridge knows it by the same name.</param>
/// <param name="HasIPv6">Whether it has the IPv6 address every connection of Matter needs, one that works on the link it is on.</param>
public sealed record LocalNetwork(string Name, string Description, bool IsWired, bool HasIPv6);

/// <summary>
/// The network interfaces that lead to the home's network, for what has to be announced there and nowhere else:
/// not on a VPN, and not on the virtual networks of virtual machines.
/// </summary>
public static class LocalNetworks
{
    // Names of adapters that lead into a tunnel. Some of them have a router, too.
    private static readonly string[] Tunnels = ["ZeroTier", "Tailscale", "WireGuard", "Wintun", "OpenVPN", "TAP-", "VPN"];

    // And of those of virtual machines, one of which may lead to the home's network, as Hyper-V's does when it shares the real one.
    private static readonly string[] VirtualAdapters = ["Hyper-V", "VMware", "VirtualBox", "Virtual"];

    /// <summary>
    /// The interfaces that lead to a router: real ones before those of VPNs and virtual machines, and of the real
    /// ones the one traffic to the internet takes first.
    /// </summary>
    public static IReadOnlyList<LocalNetwork> List()
    {
        try
        {
            var route = AddressOfDefaultRoute();
            return
            [
                .. NetworkInterface.GetAllNetworkInterfaces()
                    .Where(LeadsToRouter)
                    .Select(network => (Network: network, Addresses: network.GetIPProperties().UnicastAddresses.Select(one => one.Address).ToArray()))
                    .OrderBy(one => IsTunnel(one.Network.Description))
                    .ThenBy(one => IsVirtual(one.Network.Description))
                    .ThenByDescending(one => route is not null && one.Addresses.Contains(route))
                    .ThenByDescending(one => IsWired(one.Network))
                    .ThenBy(one => one.Network.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(one => new LocalNetwork(
                        one.Network.Name,
                        one.Network.Description,
                        IsWired(one.Network),
                        one.Addresses.Any(address => address.IsIPv6LinkLocal))),
            ];
        }
        catch (Exception ex) when (ex is NetworkInformationException or SocketException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>
    /// The interface to use: the one named, while it is there, else the one traffic to the internet takes. Never a
    /// VPN's unless it is named; one that takes all traffic is passed over for the interface it runs on.
    /// </summary>
    public static LocalNetwork? Choose(string? name)
    {
        var all = List();
        return string.IsNullOrWhiteSpace(name)
            ? all.FirstOrDefault(network => !IsTunnel(network.Description))
            : all.FirstOrDefault(network => network.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsTunnel(string description) =>
        Tunnels.Any(name => description.Contains(name, StringComparison.OrdinalIgnoreCase));

    internal static bool IsVirtual(string description) =>
        VirtualAdapters.Any(name => description.Contains(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsWired(NetworkInterface network) =>
        network.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2);

    private static bool LeadsToRouter(NetworkInterface network) =>
        network.OperationalStatus == OperationalStatus.Up
        && network.NetworkInterfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.Wireless80211
        && network.GetIPProperties().GatewayAddresses.Any(gateway => !gateway.Address.Equals(IPAddress.Any) && !gateway.Address.Equals(IPAddress.IPv6Any));

    /// <summary>The address this computer would send from to the internet. Nothing is sent: a UDP socket only picks a route.</summary>
    private static IPAddress? AddressOfDefaultRoute()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9));
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
