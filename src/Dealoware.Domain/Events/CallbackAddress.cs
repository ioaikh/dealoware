using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E4.2): a participant's callback address. It stays pending until the
/// address answers the challenge. Removed addresses are not called.
/// </summary>
public sealed class CallbackAddress
{
    public const string TableName = "CallbackAddresses";

    public Guid Id { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    public string Host { get; private set; } = string.Empty;

    public string Status { get; private set; } = "pending";

    public string ChallengeHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ProvedAt { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    private CallbackAddress() { }

    public static (CallbackAddress Address, string Challenge) Create(string ownerSub, Uri url, DateTimeOffset now)
    {
        var challenge = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var address = new CallbackAddress
        {
            Id = Guid.NewGuid(),
            OwnerSub = ownerSub,
            Url = url.ToString(),
            Host = url.IdnHost,
            Status = "pending",
            ChallengeHash = Hash(challenge),
            CreatedAt = now.ToUniversalTime()
        };
        return (address, challenge);
    }

    public bool Prove(string answer, DateTimeOffset now)
    {
        if (Status != "pending" || RemovedAt is not null)
            return false;
        if (!string.Equals(ChallengeHash, Hash(answer.Trim()), StringComparison.Ordinal))
            return false;
        Status = "proved";
        ProvedAt = now.ToUniversalTime();
        ChallengeHash = string.Empty;
        return true;
    }

    public bool Remove(DateTimeOffset now)
    {
        if (RemovedAt is not null)
            return false;
        RemovedAt = now.ToUniversalTime();
        Status = "removed";
        return true;
    }

    public static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
