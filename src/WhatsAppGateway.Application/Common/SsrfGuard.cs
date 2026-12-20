using System.Net;
using System.Net.Sockets;

namespace WhatsAppGateway.Application.Common;

// Keep this policy aligned with whatsapp-engine/internal/engine/media.go.
public static class SsrfGuard
{
    private static readonly IPNetwork[] BlockedNetworks =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
        IPNetwork.Parse("64:ff9b::/96"),
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("fc00::/7")
    ];

    private static readonly IPNetwork CompatibleIpv4 = IPNetwork.Parse("::/96");
    private static readonly IPNetwork SixToFour = IPNetwork.Parse("2002::/16");

    public static bool IsDisallowedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (CompatibleIpv4.Contains(address))
            {
                return IsDisallowedAddress(new IPAddress(address.GetAddressBytes().AsSpan(12, 4)));
            }
            if (SixToFour.Contains(address))
            {
                return IsDisallowedAddress(new IPAddress(address.GetAddressBytes().AsSpan(2, 4)));
            }

            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            {
                return true;
            }
        }
        return BlockedNetworks.Any(network => network.Contains(address));
    }
}
