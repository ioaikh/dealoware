using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (S2, task document 2.10): the rule every address the engine calls must pass: its form,
/// checked at save and before every call, and the network addresses its name may resolve to,
/// checked on every call. One rule for callback addresses now, and for a user's own AI address
/// later. Every refusal other than the form gives the caller one sentence,
/// <see cref="CannotBeUsed"/>, so the answer never tells what a name resolves to.
/// </summary>
public static class AddressRule
{
    public const int MaxLength = 500;
    public const int MaxHostLength = 255;

    /// <summary>The answer to an address of the wrong form.</summary>
    public const string BadForm = "A callback address must be an https address with a host name.";

    /// <summary>The answer to every other refusal, a name that does not resolve included.</summary>
    public const string CannotBeUsed = "This address cannot be used.";

    /// <summary>A list of extra names to refuse, comma or space separated; empty by default.</summary>
    public const string RefusedHostsSetting = "DEALOWARE_ADDRESS_RULE_REFUSED_HOSTS";

    /// <summary>Dealoware's own names; the addresses they resolve to at the time of a call are refused too.</summary>
    public static readonly IReadOnlyList<string> OwnNames = ["dealoware.com", "api.core.dealoware.com", "admin.core.dealoware.com"];

    private static readonly string[] AlwaysRefused = ["dealoware.com", "localhost"];

    private static readonly Regex Label = new("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant);
    private static readonly Regex HexNumber = new("^0x[0-9a-f]*$", RegexOptions.CultureInvariant);
    private static readonly IdnMapping Idn = new() { AllowUnassigned = false, UseStd3AsciiRules = true };

    public enum Verdict
    {
        Allowed,
        WrongForm,
        RefusedName
    }

    /// <summary>The outcome of the form check: the verdict, and for an allowed address its URL and host.</summary>
    public sealed record FormResult(Verdict Verdict, Uri? Url, string? Host)
    {
        public bool IsAllowed => Verdict == Verdict.Allowed;
    }

    /// <summary>The extra refused names of the setting, normalised.</summary>
    public static IReadOnlyList<string> RefusedHostsFrom(string? setting)
        => string.IsNullOrWhiteSpace(setting)
            ? []
            : setting.Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(h => h.Trim().TrimEnd('.').ToLowerInvariant())
                .Where(h => h.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();

    /// <summary>
    /// The form (2.10): an absolute https URL of at most 500 characters, port 443, no user
    /// information, no fragment, a DNS name of two labels or more and never an IP address in any
    /// form. Then the names: Dealoware's own (unless <paramref name="ownNamesAllowed"/>, for the
    /// Platform), <c>localhost</c>, and <paramref name="refusedHosts"/>, each with every name under it.
    /// </summary>
    public static FormResult CheckForm(string? url, IReadOnlyCollection<string> refusedHosts, bool ownNamesAllowed = false)
    {
        ArgumentNullException.ThrowIfNull(refusedHosts);
        var wrong = new FormResult(Verdict.WrongForm, null, null);
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxLength || url.Trim().Length != url.Length)
            return wrong;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return wrong;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
            return wrong;
        if (uri.UserInfo.Length > 0 || url.Contains('#', StringComparison.Ordinal))
            return wrong;
        if (uri.Port != 443)
            return wrong;
        if (uri.HostNameType != UriHostNameType.Dns)
            return wrong;

        var host = HostOf(uri);
        if (host is null)
            return wrong;

        if (IsNamed(host, AlwaysRefused.Where(n => ownNamesAllowed ? n != "dealoware.com" : true))
            || IsNamed(host, refusedHosts))
        {
            return new FormResult(Verdict.RefusedName, null, null);
        }

        return new FormResult(Verdict.Allowed, uri, host);
    }

    /// <summary>
    /// The host as compared: percent-decoded, in its ASCII (IDN) form, lower case, with a final
    /// dot removed. Null when it is not a DNS name of two labels or more of letters, digits and
    /// hyphens, or when it could be read as an IP address (all-digit or hex last label included).
    /// </summary>
    public static string? HostOf(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string host;
        try
        {
            var raw = Uri.UnescapeDataString(uri.IdnHost);
            host = Idn.GetAscii(raw.TrimEnd('.')).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (host.Length == 0 || host.Length > MaxHostLength || IPAddress.TryParse(host, out _))
            return null;

        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(l => !Label.IsMatch(l)))
            return null;

        var last = labels[^1];
        if (last.All(char.IsAsciiDigit) || HexNumber.IsMatch(last))
            return null;

        return host;
    }

    private static bool IsNamed(string host, IEnumerable<string> names)
        => names.Any(n => string.Equals(host, n, StringComparison.Ordinal)
                          || host.EndsWith("." + n, StringComparison.Ordinal));

    /// <summary>
    /// True for an address the engine never calls (2.10's table). IPv4-mapped IPv6 is checked as
    /// the IPv4 address it holds. For IPv6 everything outside <c>2000::/3</c> is refused, and
    /// inside it <c>2001::/23</c>, <c>2001:db8::/32</c>, <c>2002::/16</c> and <c>3fff::/20</c>.
    /// </summary>
    public static bool IsRefused(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return RefusedV4.Any(r => r.Contains(b));
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return true;

        if ((b[0] & 0xE0) != 0x20)
            return true;
        return RefusedV6InGlobal.Any(r => r.Contains(b));
    }

    private static readonly Range[] RefusedV4 =
    [
        new([0, 0, 0, 0], 8),
        new([10, 0, 0, 0], 8),
        new([100, 64, 0, 0], 10),
        new([127, 0, 0, 0], 8),
        new([169, 254, 0, 0], 16),
        new([172, 16, 0, 0], 12),
        new([192, 0, 0, 0], 24),
        new([192, 0, 2, 0], 24),
        new([192, 88, 99, 0], 24),
        new([192, 168, 0, 0], 16),
        new([198, 18, 0, 0], 15),
        new([198, 51, 100, 0], 24),
        new([203, 0, 113, 0], 24),
        new([224, 0, 0, 0], 4),
        new([240, 0, 0, 0], 4)
    ];

    private static readonly Range[] RefusedV6InGlobal =
    [
        new([0x20, 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 23),
        new([0x20, 0x01, 0x0d, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 32),
        new([0x20, 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 16),
        new([0x3f, 0xff, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 20)
    ];

    private sealed record Range(byte[] Prefix, int Bits)
    {
        public bool Contains(byte[] address)
        {
            if (address.Length != Prefix.Length)
                return false;
            var full = Bits / 8;
            for (var i = 0; i < full; i++)
            {
                if (address[i] != Prefix[i])
                    return false;
            }

            var rest = Bits % 8;
            if (rest == 0)
                return true;
            var mask = (byte)(0xFF << (8 - rest));
            return (address[full] & mask) == (Prefix[full] & mask);
        }
    }
}
