using System.Security.Cryptography;
using System.Text;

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

    /// <summary>
    /// T22 (task document 2.7; E5.7): a side's assistant's doorway calls on one negotiation in a
    /// UTC day, under <see cref="DoorwayDaySubject"/>, window <see cref="DaySeconds"/>.
    /// </summary>
    public const string DoorwayDayKind = "doorway-day";

    /// <summary>
    /// T22 (task document 2.7; E6.4): a participant's doorway calls in a UTC day, all tools and all
    /// its assistant keys, under <see cref="DoorwaySafetySubject"/>, window <see cref="DaySeconds"/>.
    /// </summary>
    public const string DoorwaySafetyKind = "doorway-safety";

    /// <summary>The two doorway kinds, which the clean-up keeps two days (task document 2.7).</summary>
    public static readonly IReadOnlyList<string> DoorwayKinds = [DoorwayDayKind, DoorwaySafetyKind];

    /// <summary>
    /// T61 (task document 2.4; E1.8): the calls of an outside field check in a UTC day, all copies
    /// together, under the adapter's name, window <see cref="DaySeconds"/>.
    /// </summary>
    public const string FieldCheckDayKind = "field-check-day";

    /// <summary>
    /// T61 (task document 2.4): one participant's calls to the outside field checks in a UTC day,
    /// under <see cref="FieldCheckWhoSubject"/>, window <see cref="DaySeconds"/>.
    /// </summary>
    public const string FieldCheckWhoKind = "field-check-who";

    /// <summary>The kinds whose window is a day, which the clean-up keeps two days: the doorway's and the field checks'.</summary>
    public static readonly IReadOnlyList<string> DayKinds = [.. DoorwayKinds, FieldCheckDayKind, FieldCheckWhoKind];

    /// <summary>
    /// T22: the doorway counters' window, 86,400 seconds; windows start at whole multiples of their
    /// length since 1970, so this window is exactly the UTC day.
    /// </summary>
    public const int DaySeconds = 86_400;

    /// <summary>Whether a kind is one of the two doorway kinds.</summary>
    public static bool IsDoorwayKind(string kind) => kind is DoorwayDayKind or DoorwaySafetyKind;

    /// <summary>Whether a kind is one of <see cref="DayKinds"/>.</summary>
    public static bool IsDayKind(string kind) => DayKinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>
    /// T22: the subject of <see cref="DoorwayDayKind"/>: the negotiation's ID (<c>N</c> format) and
    /// the side, <c>a</c> or <c>b</c> (<c>{negotiationId:N}:a</c>, 34 characters).
    /// </summary>
    public static string DoorwayDaySubject(Guid negotiationId, string side)
    {
        if (side is not ("a" or "b"))
            throw new ArgumentException("A side is a or b.", nameof(side));
        return negotiationId.ToString("N") + ":" + side;
    }

    /// <summary>
    /// T22: the subject of <see cref="DoorwaySafetyKind"/>: the participant's ID (<c>D</c> format, 36
    /// characters), as T18 keys its own rows by participant ID, never the sub.
    /// </summary>
    public static string DoorwaySafetySubject(Guid participantId) => participantId.ToString("D");

    /// <summary>
    /// T61: the subject of <see cref="FieldCheckWhoKind"/>: the participant's ID, as in the other
    /// kinds. A sub of another form than <c>participant:{id}</c>, which can be longer than
    /// <see cref="SubjectMax"/>, is counted by its SHA-256.
    /// </summary>
    public static string FieldCheckWhoSubject(string sub)
    {
        ArgumentNullException.ThrowIfNull(sub);
        const string prefix = "participant:";
        return sub.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(sub.AsSpan(prefix.Length), "D", out var id)
            ? id.ToString("D")
            : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sub)));
    }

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
