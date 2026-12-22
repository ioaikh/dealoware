using System.Net;
using Dealoware.Api.Admin;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-06 (task document §2.2): the address a request is counted under. Behind the load balancer
/// (a peer inside the trusted networks) only the last entry of <c>X-Forwarded-For</c> is read; from
/// any other peer the header is ignored; IPv6 is cut to its /64; an IPv4 address written as IPv6 is
/// IPv4; the table holds only the keyed HMAC.
/// </summary>
public sealed class SpeedAddressTests
{
    private const string LoadBalancer = "10.0.3.7";

    [Theory]
    [InlineData("192.0.2.5", "192.0.2.5")]
    [InlineData("::ffff:192.0.2.5", "192.0.2.5")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:eeee:dddd:9", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void T18_06_TheAddressText(string address, string counted)
        => Assert.Equal(counted, SpeedAddress.Text(IPAddress.Parse(address)));

    [Fact]
    public void T18_06_NoAddress_IsUnknown()
        => Assert.Equal("unknown", SpeedAddress.Text(null));

    [Fact]
    public async Task T18_06_BehindTheLoadBalancer_OnlyItsOwnLastEntryIsRead_AndFromAnUntrustedPeerTheHeaderIsIgnored()
    {
        await using var host = new SpeedWebApplicationFactory(new Dictionary<string, string?>
        {
            [ForwardedHeadersTrust.ConfigurationKey] = "10.0.0.0/16",
        });
        var hasher = host.Services.GetRequiredService<IIpHasher>();

        // Through the load balancer: whatever the caller wrote to the left, the last entry counts.
        foreach (var written in new[] { "203.0.113.1", "203.0.113.2, 203.0.113.3" })
        {
            using var client = host.ClientFrom(LoadBalancer);
            client.DefaultRequestHeaders.Add("X-Forwarded-For", written + ", 198.51.100.80");
            using (await client.GetAsync("/health/ready")) { }
        }

        // From a peer outside the trusted networks, its own address counts, not the header.
        using (var direct = host.ClientFrom("198.51.100.90"))
        {
            direct.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.80");
            using (await direct.GetAsync("/health/ready")) { }
        }

        var counters = await CountersAsync(host, SpeedWindow.AddressKind);
        Assert.Equal(2, counters.Single(c => c.Subject == hasher.Hash("198.51.100.80")).Count);
        Assert.Equal(1, counters.Single(c => c.Subject == hasher.Hash("198.51.100.90")).Count);
        Assert.Equal(2, counters.Count);
        Assert.DoesNotContain(counters, c => c.Subject.Contains("203.0.113", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T18_06_IPv6IsCountedByItsSlash64_AMappedIPv4AsIPv4_AndTheTableHoldsOnlyTheHmac()
    {
        await using var host = new SpeedWebApplicationFactory();
        var hasher = host.Services.GetRequiredService<IIpHasher>();

        foreach (var peer in new[] { "2001:db8:1:2::1", "2001:db8:1:2:ffff:eeee:dddd:9", "2001:db8:1:3::1", "192.0.2.5", "::ffff:192.0.2.5" })
        {
            using var client = host.ClientFrom(peer);
            using (await client.GetAsync("/health/ready")) { }
        }

        var counters = await CountersAsync(host, SpeedWindow.AddressKind);
        Assert.Equal(3, counters.Count);
        Assert.Equal(2, counters.Single(c => c.Subject == hasher.Hash("2001:db8:1:2::/64")).Count);
        Assert.Equal(1, counters.Single(c => c.Subject == hasher.Hash("2001:db8:1:3::/64")).Count);
        Assert.Equal(2, counters.Single(c => c.Subject == hasher.Hash("192.0.2.5")).Count);

        // No row holds an address as text: every subject is the HMAC's shape.
        var subjects = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking().Select(w => w.Subject).ToListAsync());
        Assert.All(subjects.Where(s => !Guid.TryParse(s, out _)), s =>
        {
            Assert.DoesNotContain(":", s, StringComparison.Ordinal);
            Assert.DoesNotContain("192.0.2", s, StringComparison.Ordinal);
            Assert.Equal(44, s.Length);
        });
    }
}
