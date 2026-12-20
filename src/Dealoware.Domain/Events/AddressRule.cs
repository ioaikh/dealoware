using System.Net;
using System.Net.Sockets;

namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (S2): HTTPS only, no Dealoware host, and no private, loopback, link-local
/// or cloud-metadata address. The caller resolves the name and passes the addresses.
/// </summary>
public static class AddressRule
{
    public const string NotHttps = "A callback address must be https.";

    public const string Refused = "This address cannot be used.";

    private static readonly string[] OwnHosts =
    [
        "dealoware.com",
        "api.core.dealoware.com",
        "admin.core.dealoware.com",
        "localhost"
    ];

    public static bool TryParse(string? raw, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var parsed))
        {
            error = NotHttps;
            return false;
        }

        if (!string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(parsed.Host))
        {
            error = NotHttps;
            return false;
        }

        if (OwnHosts.Contains(parsed.IdnHost, StringComparer.OrdinalIgnoreCase) || parsed.IdnHost.EndsWith(".dealoware.com", StringComparison.OrdinalIgnoreCase))
        {
            error = Refused;
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool Allows(IReadOnlyList<IPAddress> addresses)
        => addresses.Count > 0 && addresses.All(address => !IsForbidden(address));

    public static bool IsForbidden(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] == 10 || b[0] == 127)
                return true;
            if (b[0] == 169 && b[1] == 254)
                return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                return true;
            if (b[0] == 192 && b[1] == 168)
                return true;
            if (b[0] >= 224)
                return true;
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
                return true;
            var b = address.GetAddressBytes();
            // Unique local fc00::/7.
            if ((b[0] & 0xfe) == 0xfc)
                return true;
            return false;
        }

        return true;
    }
}
