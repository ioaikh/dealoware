using System.Net;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-20 and T17-21 (task document 2.10): the address rule's form, and the network ranges it
/// refuses. Pure checks, no host.
/// </summary>
public class AddressRuleTests
{
    private static readonly string[] NoExtra = [];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" https://receiver.example.com/hook")]
    [InlineData("receiver.example.com/hook")]
    [InlineData("/hook")]
    [InlineData("http://receiver.example.com/hook")]
    [InlineData("ftp://receiver.example.com/hook")]
    [InlineData("wss://receiver.example.com/hook")]
    [InlineData("https://user:secret@receiver.example.com/hook")]
    [InlineData("https://user@receiver.example.com/hook")]
    [InlineData("https://receiver.example.com/hook#part")]
    [InlineData("https://receiver.example.com:8443/hook")]
    [InlineData("https://receiver.example.com:80/hook")]
    [InlineData("https://intranet/hook")]
    [InlineData("https://intranet./hook")]
    [InlineData("https://localhost/hook")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://169.254.169.254/latest")]
    [InlineData("https://2130706433/hook")]
    [InlineData("https://017700000001/hook")]
    [InlineData("https://0177.0.0.1/hook")]
    [InlineData("https://0x7f.1/hook")]
    [InlineData("https://0x7f000001/hook")]
    [InlineData("https://127.1/hook")]
    [InlineData("https://8.8.8.8/hook")]
    [InlineData("https://%31%32%37.0.0.1/hook")]
    [InlineData("https://%31%32%37%2e%30%2e%30%2e%31/hook")]
    [InlineData("https://%64ealoware.com/hook")]
    [InlineData("https://%72eceiver.example.com/hook")]
    [InlineData("https://[::1]/hook")]
    [InlineData("https://[::ffff:127.0.0.1]/hook")]
    [InlineData("https://[2606:4700::1111]/hook")]
    [InlineData("https://receiver.123/hook")]
    [InlineData("https://receiver.0x1f/hook")]
    [InlineData("https://under_score.example.com/hook")]
    [InlineData("https://-receiver.example.com/hook")]
    [InlineData("https://receiver..example.com/hook")]
    public void T17_20_AnAddressOfTheWrongForm_IsRefusedAsTheForm(string? url)
    {
        var result = AddressRule.CheckForm(url, NoExtra);

        Assert.Equal(AddressRule.Verdict.WrongForm, result.Verdict);
        Assert.Null(result.Url);
        Assert.Null(result.Host);
    }

    [Fact]
    public void T17_20_AnAddressLongerThan500Characters_IsRefusedAsTheForm()
    {
        var url = "https://receiver.example.com/" + new string('a', AddressRule.MaxLength);

        Assert.Equal(AddressRule.Verdict.WrongForm, AddressRule.CheckForm(url, NoExtra).Verdict);
        Assert.Equal(AddressRule.Verdict.Allowed, AddressRule.CheckForm(url[..AddressRule.MaxLength], NoExtra).Verdict);
    }

    [Theory]
    [InlineData("https://receiver.example.com/hook", "receiver.example.com")]
    [InlineData("https://receiver.example.com:443/hook", "receiver.example.com")]
    [InlineData("https://Receiver.Example.COM/hook", "receiver.example.com")]
    [InlineData("https://receiver.example.com./hook", "receiver.example.com")]
    [InlineData("https://hooks.receiver.example.org/a/b?c=d", "hooks.receiver.example.org")]
    [InlineData("https://b\u00fccher.example/hook", "xn--bcher-kva.example")]
    [InlineData("https://xn--bcher-kva.example/hook", "xn--bcher-kva.example")]
    [InlineData("https://notdealoware.com/hook", "notdealoware.com")]
    [InlineData("https://dealoware.com.example.net/hook", "dealoware.com.example.net")]
    [InlineData("https://a1.example/hook", "a1.example")]
    public void T17_20_AnAddressOfTheRightForm_IsAllowed_WithItsNameAsCompared(string url, string host)
    {
        var result = AddressRule.CheckForm(url, NoExtra);

        Assert.Equal(AddressRule.Verdict.Allowed, result.Verdict);
        Assert.Equal(host, result.Host);
        Assert.Equal(443, result.Url!.Port);
    }

    [Theory]
    [InlineData("https://dealoware.com/hook")]
    [InlineData("https://DEALOWARE.com/hook")]
    [InlineData("https://dealoware.com./hook")]
    [InlineData("https://api.core.dealoware.com/hook")]
    [InlineData("https://Api.Core.Dealoware.Com./hook")]
    [InlineData("https://admin.core.dealoware.com/hook")]
    [InlineData("https://anything.under.dealoware.com/hook")]
    [InlineData("https://name.localhost/hook")]
    [InlineData("https://NAME.LOCALHOST./hook")]
    public void T17_20_DealowaresOwnNames_AndLocalhost_AreRefusedNames(string url)
    {
        Assert.Equal(AddressRule.Verdict.RefusedName, AddressRule.CheckForm(url, NoExtra).Verdict);
    }

    [Fact]
    public void T17_20_ThePlatform_MayUseDealowaresOwnNames_ButNeverLocalhost()
    {
        Assert.Equal(
            AddressRule.Verdict.Allowed,
            AddressRule.CheckForm("https://api.core.dealoware.com/platform/events", NoExtra, ownNamesAllowed: true).Verdict);
        Assert.Equal(
            AddressRule.Verdict.RefusedName,
            AddressRule.CheckForm("https://name.localhost/platform/events", NoExtra, ownNamesAllowed: true).Verdict);
        Assert.Equal(
            AddressRule.Verdict.WrongForm,
            AddressRule.CheckForm("http://api.core.dealoware.com/platform/events", NoExtra, ownNamesAllowed: true).Verdict);
    }

    [Fact]
    public void T17_20_TheSettingsNames_AreRefused_WithEveryNameUnderThem()
    {
        var refused = AddressRule.RefusedHostsFrom(" Internal.Example.org., partner.example.net\nother.test ");
        Assert.Equal(["internal.example.org", "partner.example.net", "other.test"], refused);
        Assert.Empty(AddressRule.RefusedHostsFrom(null));
        Assert.Empty(AddressRule.RefusedHostsFrom("  "));

        Assert.Equal(AddressRule.Verdict.RefusedName, AddressRule.CheckForm("https://internal.example.org/x", refused).Verdict);
        Assert.Equal(AddressRule.Verdict.RefusedName, AddressRule.CheckForm("https://a.b.INTERNAL.example.org./x", refused).Verdict);
        Assert.Equal(AddressRule.Verdict.RefusedName, AddressRule.CheckForm("https://hooks.other.test/x", refused).Verdict);
        Assert.Equal(AddressRule.Verdict.Allowed, AddressRule.CheckForm("https://notinternal.example.org/x", refused).Verdict);

        var settings = AddressRuleSettings.From(key => key == AddressRule.RefusedHostsSetting ? "partner.example.net" : null);
        Assert.Equal(["partner.example.net"], settings.RefusedHosts);
    }

    [Theory]
    // IPv4
    [InlineData("0.0.0.0")]
    [InlineData("0.255.255.255")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.170.2")]
    [InlineData("169.254.170.23")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.1")]
    [InlineData("192.0.0.170")]
    [InlineData("192.0.2.1")]
    [InlineData("192.88.99.1")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    // IPv6 outside 2000::/3
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::127.0.0.1")]
    [InlineData("::8.8.8.8")]
    [InlineData("64:ff9b::808:808")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("100::1")]
    [InlineData("fc00::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("1fff:ffff::1")]
    [InlineData("4000::1")]
    // IPv6 inside 2000::/3
    [InlineData("2001::1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    [InlineData("2001:1ff:ffff::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2001:db8:ffff::1")]
    [InlineData("2002::1")]
    [InlineData("2002:c000:204::1")]
    [InlineData("3fff::1")]
    [InlineData("3fff:fff:ffff::1")]
    // IPv4-mapped, checked as the IPv4 address
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:192.168.1.1")]
    public void T17_21_ARefusedAddress_IsRefused(string address)
    {
        Assert.True(AddressRule.IsRefused(IPAddress.Parse(address)), address);
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("93.184.215.14")]
    [InlineData("1.0.0.0")]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.0")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.0")]
    [InlineData("126.255.255.255")]
    [InlineData("128.0.0.0")]
    [InlineData("169.253.255.255")]
    [InlineData("169.255.0.0")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.0.1.1")]
    [InlineData("192.0.3.0")]
    [InlineData("192.88.98.255")]
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.0")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.0")]
    [InlineData("198.51.99.255")]
    [InlineData("203.0.112.255")]
    [InlineData("223.255.255.255")]
    [InlineData("2001:200::1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2001:db9::1")]
    [InlineData("2003::1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450:4001::1")]
    [InlineData("3ffe::1")]
    [InlineData("3fff:1000::1")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("::ffff:1.1.1.1")]
    public void T17_21_APublicAddress_IsAllowed(string address)
    {
        Assert.False(AddressRule.IsRefused(IPAddress.Parse(address)), address);
    }
}
