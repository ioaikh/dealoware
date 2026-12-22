namespace Dealoware.Domain.Speed;

/// <summary>
/// T18 (E6.5, NFR-8, task document §2.4): one counter that every copy of the engine shares: a row
/// per kind and subject, its count in the current window. The window starts at a whole multiple
/// of its length since 1970 on the database's clock, so every copy agrees on it. Written only by
/// the one counting statement (<c>INSERT ... ON CONFLICT ... RETURNING</c>), which sets
/// <see cref="ChangedAt"/> to the database's time on every write, and deleted by the clean-up two
/// hours after its window started. No raw address and no key is ever stored: an address is its
/// keyed HMAC; a key and a participant are their IDs.
/// </summary>
public sealed class SpeedWindow
{
    public const string TableName = "SpeedWindows";

    public const int KindMax = 16;

    public const int SubjectMax = 64;

    /// <summary>Every counted request, per address (the HMAC of the address).</summary>
    public const string AddressKind = "address";

    /// <summary>Every request with a valid credential, per key (the key's ID).</summary>
    public const string KeyKind = "key";

    /// <summary>Changing calls with a valid credential, per participant (the participant's ID).</summary>
    public const string ChangesKind = "changes";

    /// <summary><c>GET /search/artifacts</c> with a valid credential, per participant.</summary>
    public const string SearchesKind = "searches";

    /// <summary><c>POST /auth/register</c>, per address.</summary>
    public const string RegisterKind = "register";

    /// <summary><c>POST /auth/token</c>, per address.</summary>
    public const string TokenKind = "token";

    /// <summary>T20 (task document 2.10): every signed call of the Platform, under the one subject <see cref="PlatformSubject"/>.</summary>
    public const string PlatformKind = "platform";

    /// <summary>The one subject of <see cref="PlatformKind"/>.</summary>
    public const string PlatformSubject = "platform";

    public string Kind { get; private set; } = string.Empty;

    public string Subject { get; private set; } = string.Empty;

    public DateTimeOffset WindowStartedAt { get; private set; }

    public int Count { get; private set; }

    /// <summary>The database's time of the last write; the restore test's change column.</summary>
    public DateTimeOffset ChangedAt { get; private set; }

    private SpeedWindow() { }

    /// <summary>A row as a test or the clean-up's tests set one up; the engine writes rows only by its statement.</summary>
    public static SpeedWindow Of(string kind, string subject, DateTimeOffset windowStartedAt, int count, DateTimeOffset changedAt)
        => new()
        {
            Kind = kind,
            Subject = subject,
            WindowStartedAt = windowStartedAt.ToUniversalTime(),
            Count = count,
            ChangedAt = changedAt.ToUniversalTime()
        };
}
