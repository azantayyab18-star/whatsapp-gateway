using System.Net;
using FluentAssertions;
using WhatsAppGateway.Application.Common;
using Xunit;

namespace WhatsAppGateway.UnitTests;

// Phase 7, Step 20 — SsrfGuard is deliberately practical, not exhaustive:
// blocks the well-known private/reserved ranges (including the cloud
// metadata address, since that's the highest-value SSRF target in
// practice) while never blocking an ordinary public address.
public class SsrfGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]      // loopback
    [InlineData("10.0.0.5")]       // RFC1918
    [InlineData("172.16.0.1")]     // RFC1918
    [InlineData("172.31.255.255")] // RFC1918 (upper bound)
    [InlineData("192.168.1.1")]    // RFC1918
    [InlineData("169.254.169.254")] // link-local / cloud metadata
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]      // multicast
    public void IsDisallowedAddress_flags_known_private_and_reserved_ipv4_ranges(string ip)
    {
        SsrfGuard.IsDisallowedAddress(IPAddress.Parse(ip)).Should().BeTrue();
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.15.255.255")] // just below the RFC1918 172.16/12 block
    [InlineData("172.32.0.1")]     // just above it
    [InlineData("203.0.113.5")]
    public void IsDisallowedAddress_allows_ordinary_public_ipv4_addresses(string ip)
    {
        SsrfGuard.IsDisallowedAddress(IPAddress.Parse(ip)).Should().BeFalse();
    }

    [Theory]
    [InlineData("::1")]          // loopback
    [InlineData("fe80::1")]      // link-local
    [InlineData("fc00::1")]      // unique local (RFC4193)
    [InlineData("fd12:3456::1")] // unique local (RFC4193)
    public void IsDisallowedAddress_flags_known_private_and_reserved_ipv6_ranges(string ip)
    {
        SsrfGuard.IsDisallowedAddress(IPAddress.Parse(ip)).Should().BeTrue();
    }

    [Fact]
    public void IsDisallowedAddress_allows_an_ordinary_public_ipv6_address()
    {
        SsrfGuard.IsDisallowedAddress(IPAddress.Parse("2606:4700:4700::1111")).Should().BeFalse();
    }
}
