using System.Net;
using Dealoware.Domain.Events;

namespace Dealoware.Api.Tests;

/// <summary>T17 (S2, E7.3): the address rule, and events that carry no contact.</summary>
public class EventCallbackTests
{
    [Theory]
    [InlineData("http://example.com/hook")]
    [InlineData("https://localhost/hook")]
    [InlineData("https://api.core.dealoware.com/hook")]
    [InlineData("not a url")]
    public void AddressRule_RefusesUnsafeAddresses(string raw)
    {
        Assert.False(AddressRule.TryParse(raw, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void AddressRule_AllowsAPublicAddress_AndRefusesPrivateOnes()
    {
        Assert.True(AddressRule.TryParse("https://hooks.example.com/dealoware", out var uri, out _));
        Assert.Equal("hooks.example.com", uri!.IdnHost);
        Assert.True(AddressRule.Allows([IPAddress.Parse("93.184.216.34")]));
        Assert.False(AddressRule.Allows([IPAddress.Parse("127.0.0.1")]));
        Assert.False(AddressRule.Allows([IPAddress.Parse("10.1.1.1")]));
        Assert.False(AddressRule.Allows([IPAddress.Parse("192.168.1.9")]));
        Assert.False(AddressRule.Allows([IPAddress.Parse("169.254.169.254")]));
    }
}
