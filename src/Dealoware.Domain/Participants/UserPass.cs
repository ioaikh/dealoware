using System.Security.Cryptography;

namespace Dealoware.Domain.Participants;

/// <summary>
/// T20 (E6.1): a pass the Platform obtains while the user is signed in.
/// It acts as that user for ten minutes.
/// </summary>
public sealed class UserPass
{
    public const string TableName = "UserPasses";

    public const string Prefix = "dwp_";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public Guid Id { get; private set; }

    public string ParticipantSub { get; private set; } = string.Empty;

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    private UserPass() { }

    public static (UserPass Pass, string Token) Issue(string participantSub, DateTimeOffset now)
    {
        var raw = Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var at = now.ToUniversalTime();
        var pass = new UserPass
        {
            Id = Guid.NewGuid(),
            ParticipantSub = participantSub,
            TokenHash = ApiKeyCredential.HashKey(raw),
            CreatedAt = at,
            ExpiresAt = at.Add(Lifetime)
        };
        return (pass, raw);
    }

    public bool IsCurrent(DateTimeOffset now) => now.ToUniversalTime() < ExpiresAt;
}
