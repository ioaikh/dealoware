namespace Dealoware.Domain.Platform;

/// <summary>
/// T20 (E6.1 "every use is logged", task document 2.9): one row for each signed call to a power
/// route, written in the same transaction as the change it records, with its final outcome.
/// Append-only (a trigger on PostgreSQL; the engine never updates or deletes a row). The key ID
/// and the call's nonce are unique together, so no power call runs twice. It never holds an
/// email, a key, a pass, a signature or a session reference. T49: a rating's set names its
/// participant, its bot or its listing, never its score, level or reasons. T28: a contact email's set
/// names its participant and its negotiation, never the address.
/// </summary>
public sealed class PlatformUse
{
    public const string TableName = "PlatformUses";

    public const string NonceIndex = "IX_PlatformUses_PlatformKeyId_Nonce";

    public const int PowerMax = 32;
    public const int OutcomeMax = 16;
    public const int PassJtiMax = 64;
    public const int KeyIdMax = 32;
    public const int NonceMax = 64;
    public const int RequestIdMax = 64;

    // The powers (task document 2.9).
    public const string ParticipantCreate = "participant-create";
    public const string ContactSet = "contact-set";
    public const string BotCreate = "bot-create";
    public const string BotKeyReplace = "bot-key-replace";
    public const string BotCancel = "bot-cancel";
    public const string PassIssue = "pass-issue";
    public const string SessionEnd = "session-end";

    /// <summary>T49 (E6.1 power 4): the rating of a participant, a bot or a listing set.</summary>
    public const string RatingSet = "rating-set";

    /// <summary>T28 (E4.1, E6.1 power 1): the contact email of a participant's side of one negotiation set.</summary>
    public const string NegotiationContactSet = "negotiation-contact-set";

    // The outcomes.
    public const string Done = "done";
    public const string Repeat = "repeat";
    public const string Refused = "refused";
    public const string NotFound = "not-found";

    public static readonly IReadOnlyList<string> Powers = [ParticipantCreate, ContactSet, BotCreate, BotKeyReplace, BotCancel, PassIssue, SessionEnd, RatingSet, NegotiationContactSet];

    public static readonly IReadOnlyList<string> Outcomes = [Done, Repeat, Refused, NotFound];

    public Guid Id { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string Power { get; private set; } = string.Empty;

    public string Outcome { get; private set; } = string.Empty;

    public Guid? ParticipantId { get; private set; }

    public Guid? BotId { get; private set; }

    /// <summary>T49: the listing a rating's set was about; null on every other row.</summary>
    public Guid? ArtifactId { get; private set; }

    /// <summary>T28: the negotiation a contact email's set named, whatever came of it; null on every other row.</summary>
    public Guid? NegotiationId { get; private set; }

    public string? PassJti { get; private set; }

    public string PlatformKeyId { get; private set; } = string.Empty;

    public string Nonce { get; private set; } = string.Empty;

    public string? RequestId { get; private set; }

    private PlatformUse() { }

    public static PlatformUse Record(
        string power,
        string outcome,
        string platformKeyId,
        string nonce,
        DateTimeOffset at,
        Guid? participantId = null,
        Guid? botId = null,
        string? passJti = null,
        string? requestId = null,
        Guid? artifactId = null,
        Guid? negotiationId = null)
    {
        if (!Powers.Contains(power))
            throw new ArgumentException("Not a power.", nameof(power));
        if (!Outcomes.Contains(outcome))
            throw new ArgumentException("Not an outcome.", nameof(outcome));
        ArgumentException.ThrowIfNullOrWhiteSpace(platformKeyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        if (platformKeyId.Length > KeyIdMax || nonce.Length > NonceMax)
            throw new ArgumentException("A key ID is at most 32 characters and a nonce at most 64.");
        return new PlatformUse
        {
            Id = Guid.NewGuid(),
            At = at.ToUniversalTime(),
            Power = power,
            Outcome = outcome,
            ParticipantId = participantId,
            BotId = botId,
            ArtifactId = artifactId,
            NegotiationId = negotiationId,
            PassJti = passJti,
            PlatformKeyId = platformKeyId,
            Nonce = nonce,
            RequestId = requestId is { Length: > RequestIdMax } ? requestId[..RequestIdMax] : requestId
        };
    }
}
