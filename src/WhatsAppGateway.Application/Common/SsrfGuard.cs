using System.Net;
using System.Net.Sockets;

namespace WhatsAppGateway.Application.Common;

// Phase 7, Step 20 — shared "is this IP address inside a private/reserved
// range" check. Used at two points: webhook registration
// (RegisterWebhookRequestValidator, literal-IP hosts only — no DNS I/O
// belongs in a validator) and, more robustly, at delivery time
// (HttpWebhookDeliverySender, after resolving the hostname) — a hostname's
// DNS answer can change between registration and any later delivery
// attempt (DNS rebinding), so the delivery-time check is the one that
// actually matters for SSRF protection; the registration-time check is a
// cheap, early rejection of the obvious case.
//
// Deliberately practical, not exhaustive (Step 20: "make it practical and
// compatible with legitimate production webhook endpoints") — blocks
// loopback, link-local (including the 169.254.169.254 cloud metadata
// address), private-use (RFC1918 / RFC4193), and other non-routable
// ranges, while leaving every real public address alone.
public static class SsrfGuard
{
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

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsDisallowedIPv4(address),
            AddressFamily.InterNetworkV6 => IsDisallowedIPv6(address),
            _ => true
        };
    }

    private static bool IsDisallowedIPv4(IPAddress address)
    {
        var b = address.GetAddressBytes();

        return b[0] switch
        {
            0 => true,                                   // 0.0.0.0/8 ("this network")
            10 => true,                                   // 10.0.0.0/8
            127 => true,                                   // 127.0.0.0/8
            169 when b[1] == 254 => true,                 // 169.254.0.0/16 (link-local; cloud metadata lives here)
            172 when b[1] is >= 16 and <= 31 => true,     // 172.16.0.0/12
            192 when b[1] == 168 => true,                 // 192.168.0.0/16
            _ => b[0] >= 224                               // multicast (224-239) / reserved (240-255)
        };
    }

    private static bool IsDisallowedIPv6(IPAddress address)
    {
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
        {
            return true;
        }

        // fc00::/7 — unique local addresses (RFC4193), IPv6's equivalent
        // of RFC1918 private-use ranges.
        var firstByte = address.GetAddressBytes()[0];
        return (firstByte & 0xFE) == 0xFC;
    }
}
