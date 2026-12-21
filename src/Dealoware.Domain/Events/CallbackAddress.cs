using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E4.2): a participant's callback address. Pending until the caller proves it with the code
/// a challenge sent to it (decision 4 of 21 December 2026); only then are messages sent to it.
/// Removing it keeps the row (for the attempt records and the challenge limits) and marks it
/// removed. Only the code's hash is kept, for <see cref="CodeLifetime"/>; the plain code exists only
/// in the one challenge message.
/// </summary>
public sealed class CallbackAddress
{
    public const string TableName = "CallbackAddresses";

    public const string Pending = "pending";
    public const string Proved = "proved";
    public const string Removed = "removed";

    /// <summary>The most addresses a participant may have that are not removed.</summary>
    public const int MostPerParticipant = 5;

    /// <summary>The most wrong codes of one challenge before its code is void.</summary>
    public const int MostWrongCodes = 5;

    /// <summary>Challenges per address per window.</summary>
    public const int ChallengesPerAddress = 5;

    /// <summary>Challenges per participant per window, across every address, removed ones included.</summary>
    public const int ChallengesPerParticipant = 10;

    public static readonly TimeSpan ChallengeWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// Review C1: adds per participant in the last <see cref="AddWindow"/>, removed addresses
    /// counted, so add and remove cannot be looped to make the engine look up names without end.
    /// </summary>
    public const int AddsPerParticipant = 10;

    public static readonly TimeSpan AddWindow = TimeSpan.FromHours(1);

    /// <summary>Review C2: a code longer than this is wrong without being hashed (a real one is 32).</summary>
    public const int MaxCodeLength = 64;

    public static readonly TimeSpan CodeLifetime = TimeSpan.FromHours(1);

    public const int MaxUrlLength = 500;
    public const int MaxHostLength = 255;
    public const int MaxStatusLength = 20;
    public const int MaxOwnerLength = 200;
    public const int CodeHashLength = 64;

    public Guid Id { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    /// <summary>The host in its ASCII form, lower case: what logs and the operator see.</summary>
    public string Host { get; private set; } = string.Empty;

    public string Status { get; private set; } = Pending;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ProvedAt { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>SHA-256 of the current code, hex; null when there is none (never sent, proved, void).</summary>
    public string? CodeHash { get; private set; }

    public DateTimeOffset? CodeExpiresAt { get; private set; }

    /// <summary>Tries of the current code (each counted before it is compared).</summary>
    public int WrongCodes { get; private set; }

    /// <summary>Challenges sent in the window that began at <see cref="ChallengeWindowStart"/>.</summary>
    public int Challenges { get; private set; }

    public DateTimeOffset? ChallengeWindowStart { get; private set; }

    private CallbackAddress() { }

    public static CallbackAddress Add(string ownerSub, string url, string host, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSub);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new CallbackAddress
        {
            Id = Guid.NewGuid(),
            OwnerSub = ownerSub,
            Url = url,
            Host = host,
            Status = Pending,
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>A fresh code: 128 random bits, as 32 lower-case hex characters.</summary>
    public static string NewCode() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>The SHA-256 of a code as sent back (trimmed, lower case), as 64 lower-case hex characters.</summary>
    public static string HashOf(string code)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim().ToLowerInvariant()))).ToLowerInvariant();

    /// <summary>Compares two hashes in fixed time.</summary>
    public static bool SameHash(string a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
