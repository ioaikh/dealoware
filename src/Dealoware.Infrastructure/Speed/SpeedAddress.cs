using System.Net;
using System.Net.Sockets;

namespace Dealoware.Infrastructure.Speed;

/// <summary>
/// T18 (task document §2.2): the address a request is counted under. It is the connection's
/// address after <c>UseForwardedHeaders</c> (only the load balancer's own last entry of
/// <c>X-Forwarded-For</c>, and only from a trusted network: <c>ForwardedHeadersTrust</c>). An IPv4
/// address written as IPv6 (<c>::ffff:a.b.c.d</c>) is taken as IPv4; an IPv6 address is cut to its
/// first 64 bits, since one subscriber usually holds a whole /64. No address: <see cref="Unknown"/>
/// (tests only). The counter stores only the keyed HMAC of this text, never the text.
/// </summary>
public static class SpeedAddress
{
    public const string Unknown = "unknown";

    public static string Text(IPAddress? address)
    {
        if (address is null)
            return Unknown;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        var bytes = address.GetAddressBytes();
        for (var i = 8; i < 16; i++)
            bytes[i] = 0;
        return new IPAddress(bytes).ToString() + "/64";
    }
}
