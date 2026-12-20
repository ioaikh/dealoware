using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Infrastructure.Events;

/// <summary>T17 (E4.4): HMAC of the deal body. The key id travels with the signature.</summary>
public static class DealSignatures
{
    public const string KeyVariable = "DEALOWARE_EVENT_SIGNING_KEY";

    public const string KeyIdVariable = "DEALOWARE_EVENT_KEY_ID";

    public static string KeyId => Environment.GetEnvironmentVariable(KeyIdVariable) is { Length: > 0 } id ? id : "primary";

    public static string Sign(string body)
    {
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        if (string.IsNullOrWhiteSpace(key))
            key = "dealoware-dev-event-key";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(body));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
