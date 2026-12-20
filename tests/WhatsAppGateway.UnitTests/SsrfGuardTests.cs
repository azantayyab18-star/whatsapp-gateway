using System.Net;
using WhatsAppGateway.Application.Common;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class SsrfGuardTests
{
    public static IEnumerable<object[]> AddressCases() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "ssrf-addresses.csv"))
            .Select(line => line.Split(','))
            .Select(row => new object[] { row[0], row[1] == "deny" });

    [Theory]
    [MemberData(nameof(AddressCases))]
    public void Address_policy_matches_the_engine(string address, bool blocked) =>
        Assert.Equal(blocked, SsrfGuard.IsDisallowedAddress(IPAddress.Parse(address)));
}
