namespace Dealoware.Domain.Strategies;

/// <summary>T21 (task document 3.6): what a copy is attached to.</summary>
public enum StrategyTargetKind
{
    /// <summary>A listing (an artifact).</summary>
    Listing = 1,

    /// <summary>One negotiation.</summary>
    Negotiation = 2
}

/// <summary>
/// T63 (task document 2.11, 3.6): whether a copy is a default copy, and of which default. Stored
/// as an int, not null with a database default 0, so every copy the previous release writes is
/// <see cref="None"/>.
/// </summary>
public enum StrategyDefaultKind
{
    /// <summary>Not a default copy: every copy made as built (an attach, a start copy, a copy of a named strategy).</summary>
    None = 0,

    /// <summary>A copy of the side's own default (the original its participant marked).</summary>
    Own = 1,

    /// <summary>A copy of the platform default in use for the negotiation's type.</summary>
    Platform = 2
}

/// <summary>
/// T21 (E5.2, question 3, task document 2.4, 3.6): a copy of a strategy, attached to a listing
/// or to one negotiation for one side, holding everything the engine uses: its own name, body,
/// eight guardrails and <see cref="Version"/>. The original's ID and version are kept for display
/// only (<see cref="SourceStrategyId"/> has no foreign key): nothing done to the original changes
/// a copy. Each side has at most one live copy (<see cref="DetachedAt"/> null) on each target; a
/// detached copy keeps its row, with its time and reason.
/// <para>
/// T21b (task document 2.4, 2.8): a copy is made by <see cref="CopyOf"/> from an original as it
/// is stored, and changed only by its owner's edit (<see cref="ApplyEdit"/>, written by the
/// repository's conditional save) or by a detach (a conditional update of the repository).
/// </para>
/// </summary>
public sealed class AttachedStrategy
{
    public const string TableName = "AttachedStrategies";

    /// <summary>The longest detach reason stored.</summary>
    public const int DetachReasonMax = 24;

    /// <summary>Detached by its owner.</summary>
    public const string ReasonDetached = "detached";

    /// <summary>Replaced by a new copy on the same target and side.</summary>
    public const string ReasonReplaced = "replaced";

    /// <summary>Detached by the operator's move of the listing to another owner (T13).</summary>
    public const string ReasonOwnerMoved = "owner-moved";

    public Guid Id { get; private set; }

    /// <summary>The copy's owner: the side's sub.</summary>
    public string OwnerParticipantId { get; private set; } = string.Empty;

    public StrategyTargetKind TargetKind { get; private set; }

    /// <summary>The listing's or the negotiation's ID.</summary>
    public Guid TargetId { get; private set; }

    /// <summary>The original copied, for display only; no foreign key.</summary>
    public Guid SourceStrategyId { get; private set; }

    /// <summary>The original's <see cref="Strategy.Version"/> when copied.</summary>
    public uint SourceVersion { get; private set; }

    public string? Name { get; private set; }

    public string? StrategyBody { get; private set; }

    public decimal? LowestValue { get; private set; }

    public decimal? HighestValue { get; private set; }

    public string? Currency { get; private set; }

    public int? MaxRounds { get; private set; }

    public DateTimeOffset? LatestEndAt { get; private set; }

    public bool AcceptNeedsOwner { get; private set; } = true;

    /// <summary>The accepted terms as stored (column <c>AcceptedTerms</c>); null means none.</summary>
    public string? AcceptedTermsJson { get; private set; }

    public bool StricterAfterDeal { get; private set; }

    /// <summary>The copy's own concurrency token; never repeats for a side on a target.</summary>
    public uint Version { get; private set; }

    public DateTimeOffset AttachedAt { get; private set; }

    /// <summary>
    /// Set by each edit of the copy; null while it was never edited. T63f: also set by the migrate
    /// step's full pass when it clears a <see cref="NotSet"/> bit beside a value (task document
    /// 2.8, 2.13). Only an edit writes such a value, so that copy was edited already.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    public DateTimeOffset? DetachedAt { get; private set; }

    /// <summary><see cref="ReasonDetached"/>, <see cref="ReasonReplaced"/> or <see cref="ReasonOwnerMoved"/>.</summary>
    public string? DetachReason { get; private set; }

    /// <summary>
    /// T62 (task document 2.2, 3.6): on a start copy, the listing copy it was made from at the
    /// negotiation's start (or by the fill); null on every other copy. No foreign key: a start
    /// copy stands alone whatever happens to the listing copy. Answered as
    /// <c>copiedFrom.listingCopyId</c>.
    /// </summary>
    public Guid? SourceCopyId { get; private set; }

    /// <summary>
    /// T62 (task document 2.14, 3.6): on a listing copy, its end time as a duration in whole
    /// minutes (then <see cref="LatestEndAt"/> is null); each start copy made from it ends at its
    /// negotiation's start time plus the duration. Null on every other copy. Written from T62e on.
    /// </summary>
    public int? EndsAfterMinutes { get; private set; }

    /// <summary>
    /// T63 (task document 2.11, 3.6): <see cref="StrategyDefaultKind.Own"/> or
    /// <see cref="StrategyDefaultKind.Platform"/> on a default copy, the engine's copy for a side
    /// that had none; <see cref="StrategyDefaultKind.None"/> on every other copy. Answered to its
    /// owner only, as <c>copiedFrom.default</c> (field class <c>StrategyAttachment</c>). Written
    /// from T63f on.
    /// </summary>
    public StrategyDefaultKind DefaultKind { get; private set; }

    /// <summary>
    /// T63 (task document 2.11, 3.6): on a platform default copy, the type of negotiation its
    /// platform default was chosen for (one of <see cref="Negotiations.NegotiationTypes.All"/>);
    /// null on every other copy.
    /// </summary>
    public string? DefaultType { get; private set; }

    /// <summary>
    /// T63 (task document 2.8, 3.6): the parameters of a default copy that no default gave, as
    /// bits, the same as T62's "no limit" (<see cref="StrategyParameters.EndTimeBit"/>,
    /// <see cref="StrategyParameters.LowestValueBit"/>, <see cref="StrategyParameters.HighestValueBit"/>);
    /// their value columns are null. A bit counts only while its value column is null. 0 on every
    /// copy that is not a default copy, and on every copy the previous release writes (the
    /// database default). Answered to its owner only, as <c>guardrails.notSet</c> (field class
    /// <c>StrategyGuardrails</c>). Written from T63e (the copy's edit) and T63f (the copies).
    /// </summary>
    public int NotSet { get; private set; }

    /// <summary>
    /// T63e (task document 2.8): the bits of <see cref="NotSet"/> that count, each only while its
    /// value column is null (the end time's: <see cref="LatestEndAt"/> and
    /// <see cref="EndsAfterMinutes"/>): a value present is set, whatever the bit, and the guard
    /// judges it. While this is not 0 the doorway refuses the side's assistant's place and counter
    /// (<c>notSet</c>) and its accepts wait (<c>notSet</c>).
    /// </summary>
    public int NotSetInForce => NotSet
        & ((LatestEndAt is null && EndsAfterMinutes is null ? StrategyParameters.EndTimeBit : 0)
           | (LowestValue is null ? StrategyParameters.LowestValueBit : 0)
           | (HighestValue is null ? StrategyParameters.HighestValueBit : 0));

    /// <summary>
    /// T63e (task document 2.8, point T): the bits of <see cref="NotSet"/> after its owner's edit
    /// sends <paramref name="guardrails"/>. A parameter the edit gives a value (the end time as a
    /// date or a duration), or names in <c>noLimit</c>, is set: its bit cleared. A parameter not
    /// set (<see cref="NotSetInForce"/>) that the edit leaves out stays not set: its bit kept,
    /// unlike T21's rule that a member left out takes its default. A bit whose value column holds
    /// a value counts as set already, so it is not kept. An edit that sends no guardrails changes
    /// no parameter, and keeps the bits as stored.
    /// </summary>
    public int NotSetAfterEdit(StrategyGuardrailsInput? guardrails)
    {
        if (guardrails is null)
            return NotSet;

        var given = (guardrails.LatestEndAt is not null || guardrails.EndsAfterMinutes is not null ? StrategyParameters.EndTimeBit : 0)
                    | (guardrails.LowestValue is not null ? StrategyParameters.LowestValueBit : 0)
                    | (guardrails.HighestValue is not null ? StrategyParameters.HighestValueBit : 0);
        foreach (var name in guardrails.NoLimit ?? [])
            given |= StrategyParameters.BitOf(name);
        return NotSetInForce & ~given;
    }

    /// <summary>The eight guardrails as one value.</summary>
    public StrategyGuardrails Guardrails => new(
        LowestValue,
        HighestValue,
        Currency,
        MaxRounds,
        LatestEndAt,
        AcceptNeedsOwner,
        AcceptedTerms.FromStored(AcceptedTermsJson),
        StricterAfterDeal);

    private AttachedStrategy() { }

    /// <summary>
    /// T21b (task document 2.4): a new live copy of <paramref name="original"/> on the target, for
    /// the original's owner's side: its name, body and the four fixed guardrails as they are
    /// stored, without being checked again, the original's ID and version for display, and
    /// <paramref name="version"/>, one more than the highest of that side's copies on the target
    /// (0 for the first). Never edited yet (<see cref="UpdatedAt"/> null). T62 (task document
    /// 2.14): the four parameters as found for this assignment (<paramref name="parameters"/>):
    /// on a listing the end time may be a duration.
    /// </summary>
    public static AttachedStrategy CopyOf(
        Strategy original,
        StrategyTargetKind targetKind,
        Guid targetId,
        uint version,
        DateTimeOffset now,
        ResolvedParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(parameters);
        return new AttachedStrategy
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = original.OwnerParticipantId,
            TargetKind = targetKind,
            TargetId = targetId,
            SourceStrategyId = original.Id,
            SourceVersion = original.Version,
            Name = original.Name,
            StrategyBody = original.StrategyBody,
            LowestValue = parameters.LowestValue,
            HighestValue = parameters.HighestValue,
            Currency = parameters.Currency,
            MaxRounds = original.MaxRounds,
            LatestEndAt = parameters.LatestEndAt,
            EndsAfterMinutes = targetKind == StrategyTargetKind.Listing ? parameters.EndsAfterMinutes : null,
            AcceptNeedsOwner = original.AcceptNeedsOwner,
            AcceptedTermsJson = original.AcceptedTermsJson,
            StricterAfterDeal = original.StricterAfterDeal,
            Version = version,
            AttachedAt = now,
            UpdatedAt = null,
            DetachedAt = null,
            DetachReason = null
        };
    }

    /// <summary>
    /// T62 (task document 2.2, 2.9): the start copy of <paramref name="listingCopy"/>, the seller's
    /// live copy on the listing, for the seller's side of the negotiation: its name, body and
    /// eight guardrails as they are stored, without being checked again (an end time that has
    /// passed is copied as it is), as <see cref="CopyOf"/> copies an original. The end time: a
    /// listing copy's duration becomes <paramref name="negotiationStartedAt"/> (the negotiation's
    /// <c>CreatedAt</c>, cut to the microsecond as stored) plus the duration; a date is copied as
    /// it is. <see cref="SourceStrategyId"/> and <see cref="SourceVersion"/> are the listing copy's,
    /// so <c>copiedFrom.state</c> keeps T21's meaning, and <see cref="SourceCopyId"/> is the listing
    /// copy's ID. <paramref name="version"/>: 0 at the start, one more than the highest of the
    /// seller's copies there for the fill. Never edited yet (<see cref="UpdatedAt"/> null).
    /// </summary>
    public static AttachedStrategy CopyAtStart(
        AttachedStrategy listingCopy,
        Guid negotiationId,
        uint version,
        DateTimeOffset negotiationStartedAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(listingCopy);
        if (listingCopy.TargetKind != StrategyTargetKind.Listing)
            throw new ArgumentException("A start copy is made from a listing's copy.", nameof(listingCopy));

        return new AttachedStrategy
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = listingCopy.OwnerParticipantId,
            TargetKind = StrategyTargetKind.Negotiation,
            TargetId = negotiationId,
            SourceStrategyId = listingCopy.SourceStrategyId,
            SourceVersion = listingCopy.SourceVersion,
            SourceCopyId = listingCopy.Id,
            Name = listingCopy.Name,
            StrategyBody = listingCopy.StrategyBody,
            LowestValue = listingCopy.LowestValue,
            HighestValue = listingCopy.HighestValue,
            Currency = listingCopy.Currency,
            MaxRounds = listingCopy.MaxRounds,
            // A stored duration outside the range T62e admits (1 to 525,600 minutes) is held to it,
            // so no stored value can make a start or the fill fail (task document 4.3).
            LatestEndAt = listingCopy.EndsAfterMinutes is { } minutes
                ? StrategyRules.EndOf(negotiationStartedAt, minutes)
                : listingCopy.LatestEndAt,
            EndsAfterMinutes = null,
            AcceptNeedsOwner = listingCopy.AcceptNeedsOwner,
            AcceptedTermsJson = listingCopy.AcceptedTermsJson,
            StricterAfterDeal = listingCopy.StricterAfterDeal,
            Version = version,
            AttachedAt = now,
            UpdatedAt = null,
            DetachedAt = null,
            DetachReason = null
        };
    }

    /// <summary>
    /// T63b (E5.8, task document 2.2, 2.3, 2.8, 2.11): a default copy, the engine's copy for a
    /// side of a negotiation that has none, made for that side's owner (<paramref name="ownerParticipantId"/>)
    /// without asking the policy, as T62's start copy is. From the side's own default (an
    /// original, copied as <see cref="CopyOf"/> copies one: its name, body and four fixed
    /// guardrails, its ID and version as the source) or from a platform default (its name,
    /// guidance and fixed guardrails, its ID and version as the source, <see cref="DefaultType"/>
    /// the type of the platform default copied, and <see cref="AcceptNeedsOwner"/> always true,
    /// 2.9). The parameters as 2.8 finds them (<paramref name="parameters"/>), with their
    /// <see cref="NotSet"/> bits; a not-set parameter's value is null, and a platform default
    /// copy's two prices and its currency are not set whatever is passed. <paramref name="version"/>:
    /// one more than the highest of that side's copies there (0 at the start). Never edited yet
    /// (<see cref="UpdatedAt"/> null); never a start copy (<see cref="SourceCopyId"/> null).
    /// </summary>
    public static AttachedStrategy DefaultCopy(
        DefaultStrategySource source,
        string ownerParticipantId,
        Guid negotiationId,
        uint version,
        DateTimeOffset now,
        DefaultCopyParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerParticipantId);
        ArgumentNullException.ThrowIfNull(parameters);

        const int bothPrices = StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit;
        var notSet = parameters.NotSet & StrategyParameters.AllBits;
        // A platform default copy's prices are always not set, whatever parameters are passed (2.8, point I).
        if (source.Kind == StrategyDefaultKind.Platform)
            notSet |= bothPrices;
        var copy = new AttachedStrategy
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = ownerParticipantId,
            TargetKind = StrategyTargetKind.Negotiation,
            TargetId = negotiationId,
            SourceCopyId = null,
            LowestValue = (notSet & StrategyParameters.LowestValueBit) != 0 ? null : parameters.LowestValue,
            HighestValue = (notSet & StrategyParameters.HighestValueBit) != 0 ? null : parameters.HighestValue,
            // The currency goes with a price: none while both prices are not set.
            Currency = (notSet & bothPrices) == bothPrices ? null : parameters.Currency,
            LatestEndAt = (notSet & StrategyParameters.EndTimeBit) != 0 ? null : parameters.LatestEndAt,
            EndsAfterMinutes = null,
            NotSet = notSet,
            DefaultKind = source.Kind,
            Version = version,
            AttachedAt = now,
            UpdatedAt = null,
            DetachedAt = null,
            DetachReason = null
        };

        if (source.Kind == StrategyDefaultKind.Own)
        {
            var original = source.Original!;
            // Only the side's own original: nobody's default is ever made from another's.
            if (!string.Equals(original.OwnerParticipantId, ownerParticipantId, StringComparison.Ordinal))
                throw new ArgumentException("An own default copy is made only from the side's own original.", nameof(source));

            copy.SourceStrategyId = original.Id;
            copy.SourceVersion = original.Version;
            copy.Name = original.Name;
            copy.StrategyBody = original.StrategyBody;
            copy.MaxRounds = original.MaxRounds;
            copy.AcceptNeedsOwner = original.AcceptNeedsOwner;
            copy.AcceptedTermsJson = original.AcceptedTermsJson;
            copy.StricterAfterDeal = original.StricterAfterDeal;
            copy.DefaultType = null;
        }
        else
        {
            var platform = source.Platform!;
            copy.SourceStrategyId = platform.Id;
            copy.SourceVersion = platform.Version;
            copy.Name = platform.Name;
            copy.StrategyBody = platform.StrategyBody;
            copy.MaxRounds = platform.MaxRounds;
            copy.AcceptNeedsOwner = PlatformDefaultBuiltIns.AcceptNeedsOwner;
            copy.AcceptedTermsJson = platform.AcceptedTermsJson;
            copy.StricterAfterDeal = platform.StricterAfterDeal;
            copy.DefaultType = platform.NegotiationType;
        }

        return copy;
    }

    /// <summary>
    /// T21b (task document 2.4): whether attaching <paramref name="original"/> again would change
    /// nothing: this copy was made from that same original at its current version, and has not
    /// been edited since. T62 (task document 2.2): never for a start copy
    /// (<see cref="SourceCopyId"/> set), which may hold the listing copy's own edits. T62 (task
    /// document 2.14): and the four parameters as found for this assignment
    /// (<paramref name="parameters"/>) are the copy's, as they would be stored: so on a
    /// negotiation a duration, which counts from the time of each assignment, gives a new copy.
    /// T63b (task document 2.17, T63-23): and never for a default copy
    /// (<see cref="DefaultKind"/> not <see cref="StrategyDefaultKind.None"/>): attaching the
    /// original that is the side's own default, over its default copy, makes a new copy, its
    /// parameters asked as at any assignment.
    /// </summary>
    public bool IsUnchangedCopyOf(Strategy original, ResolvedParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(parameters);
        return SourceStrategyId == original.Id
               && SourceVersion == original.Version
               && UpdatedAt is null
               && SourceCopyId is null
               && DefaultKind == StrategyDefaultKind.None
               && LowestValue == parameters.LowestValue
               && HighestValue == parameters.HighestValue
               && string.Equals(Currency, parameters.Currency, StringComparison.Ordinal)
               && LatestEndAt == parameters.LatestEndAt
               && EndsAfterMinutes == (TargetKind == StrategyTargetKind.Listing ? parameters.EndsAfterMinutes : null);
    }

    /// <summary>
    /// T21b (task document 2.4, 2.8): this copy as its owner's edit leaves it, in memory only: the
    /// name, the body and the guardrails given, the edit's time, and the version one past
    /// <paramref name="expectedVersion"/>, the version the save checks. The repository's
    /// conditional save writes exactly these values, or nothing. T62 (task document 2.14): on a
    /// listing copy, <paramref name="endsAfterMinutes"/> sets the end time as a duration (the
    /// date then null); on a negotiation copy it is always null (a duration given there is turned
    /// into a date by the caller). T63e (task document 2.8): <paramref name="notSet"/>, when given,
    /// the copy's not-set bits after the edit (<see cref="NotSetAfterEdit"/>); else they are kept.
    /// </summary>
    public void ApplyEdit(
        string? name,
        string? strategyBody,
        StrategyGuardrails guardrails,
        uint expectedVersion,
        DateTimeOffset now,
        int? endsAfterMinutes = null,
        int? notSet = null)
    {
        ArgumentNullException.ThrowIfNull(guardrails);
        Name = name;
        StrategyBody = strategyBody;
        LowestValue = guardrails.LowestValue;
        HighestValue = guardrails.HighestValue;
        Currency = guardrails.Currency;
        MaxRounds = guardrails.MaxRounds;
        LatestEndAt = guardrails.LatestEndAt;
        AcceptNeedsOwner = guardrails.AcceptNeedsOwner;
        AcceptedTermsJson = guardrails.AcceptedTerms.ToStored();
        StricterAfterDeal = guardrails.StricterAfterDeal;
        EndsAfterMinutes = TargetKind == StrategyTargetKind.Listing ? endsAfterMinutes : null;
        if (EndsAfterMinutes is not null)
            LatestEndAt = null;
        NotSet = notSet ?? NotSet;
        UpdatedAt = now;
        Version = expectedVersion + 1;
    }
}

/// <summary>
/// T21b (task document 3.2): whether a copy's original is unchanged since the copy was made
/// (<c>same</c>), edited since (<c>changed</c>) or deleted (<c>deleted</c>). For display only.
/// </summary>
public enum CopiedFromState
{
    Same,
    Changed,
    Deleted
}

/// <summary>
/// T21b: a copy as one read gives it, with the state of its original read in the same statement
/// (a join to the owner's own original, deleted or not).
/// </summary>
public sealed record StrategyCopyView(AttachedStrategy Copy, CopiedFromState State)
{
    /// <summary>The state from the original's row as read: none or deleted, another version, or the same.</summary>
    public static CopiedFromState StateOf(AttachedStrategy copy, bool? originalKept, uint? originalVersion)
    {
        ArgumentNullException.ThrowIfNull(copy);
        if (originalKept is not true)
            return CopiedFromState.Deleted;
        return originalVersion == copy.SourceVersion ? CopiedFromState.Same : CopiedFromState.Changed;
    }
}
