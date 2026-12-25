namespace Dealoware.Domain.Strategies;

/// <summary>
/// Negotiation Strategy entity bound to owning Participant: an original, as its owner keeps it
/// under <c>/strategies</c>.
/// MVP Stage B minimal CRUD (P3 partial) - opaque/text StrategyBody.
/// <para>
/// T21 (E5.1, task document 2.2, 3.6): the eight guardrails, each with a database default, and
/// <see cref="Version"/>, a concurrency token as <c>Artifacts.Version</c>, which every edit and
/// the delete move. Copies made from it (<see cref="AttachedStrategy"/>) stand alone: nothing
/// done here changes them.
/// </para>
///
/// Ownership: OwnerParticipantId == principal sub (query-plane enforced).
/// FieldClass ACL: StrategyBody - User R/W; OwnAgent R/W; Counterparty/Stranger/Unauth Deny.
/// StrategyGuardrails - User R/W; OwnAgent Read; everyone else Deny.
///
/// OUT: Free-form condition engine (V1); Strategy sandbox A5 (V4);
///      Assistant runtime (Stage C/X1).
/// </summary>
public sealed class Strategy
{
    public const string TableName = "Strategies";

    /// <summary>
    /// Internal database identifier.
    /// </summary>
    public Guid Id { get; private set; }

    /// <summary>
    /// Owning Participant's subject identifier.
    /// Query-plane authorization: OwnerParticipantId == principal sub.
    /// </summary>
    public string OwnerParticipantId { get; private set; } = string.Empty;

    /// <summary>
    /// Optional human-readable name for this strategy.
    /// </summary>
    public string? Name { get; private set; }

    /// <summary>
    /// The strategy body content (opaque/text for MVP).
    /// FieldClass: StrategyBody - User R/W; OwnAgent R/W; Counterparty/Stranger Deny.
    ///
    /// MVP delivers minimal CRUD only, not full free-form evaluation engine.
    /// Free-form conditions → V1; sandbox (A5) → V4.
    /// </summary>
    public string? StrategyBody { get; private set; }

    /// <summary>
    /// When this strategy was created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// When this strategy was last updated.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Whether this strategy is active.
    /// </summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>T21: the lowest acceptable value, in <see cref="Currency"/>; null when none.</summary>
    public decimal? LowestValue { get; private set; }

    /// <summary>T21: the highest acceptable value, in <see cref="Currency"/>; null when none.</summary>
    public decimal? HighestValue { get; private set; }

    /// <summary>T21: the one unit of the values (AST-2), three letters upper-cased; null when none.</summary>
    public string? Currency { get; private set; }

    /// <summary>T21: the most rounds the side's assistant may make in one negotiation; null when none.</summary>
    public int? MaxRounds { get; private set; }

    /// <summary>T21: after it the assistant makes no move; null when none.</summary>
    public DateTimeOffset? LatestEndAt { get; private set; }

    /// <summary>T21: whether a doorway accept waits for the owner. Database default true.</summary>
    public bool AcceptNeedsOwner { get; private set; } = true;

    /// <summary>T21: the accepted terms as stored, a JSON array of strings (column <c>AcceptedTerms</c>); null means none.</summary>
    public string? AcceptedTermsJson { get; private set; }

    /// <summary>T21: whether a deal on the owner's repeatable listing holds it as a single item. Database default false.</summary>
    public bool StricterAfterDeal { get; private set; }

    /// <summary>T21 (question 7): the concurrency token; every edit and the delete move it.</summary>
    public uint Version { get; private set; }

    /// <summary>
    /// T62 (task document 2.14, 3.6): the end time's default as a duration in whole minutes; null
    /// when none. From T62e an original's end time is only this; <see cref="LatestEndAt"/>, which
    /// T21 wrote, is converted to it and cleared (<c>StrategyFill</c>), and nothing writes it after.
    /// </summary>
    public int? EndsAfterMinutes { get; private set; }

    /// <summary>
    /// T62 (task document 2.14, 3.6): which parameters default to "no limit" (1 the end time, 2
    /// the lowest value, 4 the highest value; <see cref="StrategyParameters"/>). Database default 0.
    /// </summary>
    public int NoLimitDefaults { get; private set; }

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

    /// <summary>T62 (task document 2.14): the defaults of the four parameters, as an assignment reads them.</summary>
    public ParameterDefaults Defaults => new(EndsAfterMinutes, LowestValue, HighestValue, Currency, NoLimitDefaults);

    private Strategy() { }

    /// <summary>
    /// Creates a new Strategy for the specified owner.
    /// </summary>
    /// <param name="ownerParticipantId">The owning participant's sub.</param>
    /// <param name="name">Optional name for the strategy.</param>
    /// <param name="strategyBody">Optional strategy body content.</param>
    /// <param name="guardrails">The checked guardrails; null takes the defaults.</param>
    /// <param name="now">The time of the create; null takes the clock's.</param>
    /// <param name="endsAfterMinutes">T62: the end time's default as a duration; null when none.</param>
    /// <param name="noLimitDefaults">T62: the parameters that default to "no limit".</param>
    /// <returns>Tuple of (Strategy, Errors).</returns>
    public static (Strategy? Strategy, IList<string> Errors) Create(
        string ownerParticipantId,
        string? name = null,
        string? strategyBody = null,
        StrategyGuardrails? guardrails = null,
        DateTimeOffset? now = null,
        int? endsAfterMinutes = null,
        int noLimitDefaults = 0)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(ownerParticipantId))
        {
            errors.Add("OwnerParticipantId is required");
        }

        errors.AddRange(StrategyRules.NameAndBodyFaults(name, strategyBody));

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var at = now ?? DateTimeOffset.UtcNow;
        var strategy = new Strategy
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = ownerParticipantId,
            Name = name,
            StrategyBody = strategyBody,
            CreatedAt = at,
            UpdatedAt = at,
            IsActive = true,
            Version = 0,
            EndsAfterMinutes = endsAfterMinutes,
            NoLimitDefaults = noLimitDefaults & StrategyParameters.AllBits
        };
        strategy.SetGuardrails(guardrails ?? StrategyGuardrails.Default);

        return (strategy, errors);
    }

    /// <summary>
    /// T62c (E5.2, PRD decisions 114 and 118, task document 2.5, 2.14, 3.3): a new original saved
    /// from <paramref name="copy"/>, a live copy of its owner's, for that owner: version 0, made at
    /// <paramref name="now"/>. Its name is <paramref name="name"/> when given, else the copy's;
    /// its body and its four fixed guardrails are the copy's as stored, not checked again; the
    /// four parameters become its defaults: the lowest and highest value and the currency as they
    /// are, a bound with no value a "no limit" default; the end time a duration, never a date: a
    /// listing copy's duration as it is (held to 1 to 525,600 minutes, as no call writes another);
    /// a date converted from when the copy was attached (<see cref="StrategyRules.DurationFrom"/>:
    /// at or before it, no default); no end time, a "no limit" default. <c>EndsAfterClamped</c>
    /// says the duration was cut to the most allowed. Nothing links the original to the copy.
    /// T63f (task document 2.17, 5.4 item 10): a parameter not set on a default copy
    /// (<see cref="AttachedStrategy.NotSetInForce"/>) gives the new original no default at all,
    /// neither a value nor "no limit", so it is asked at the next assignment.
    /// </summary>
    public static (Strategy Strategy, bool EndsAfterClamped) SavedFrom(AttachedStrategy copy, string? name, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(copy);

        int? minutes = null;
        var clamped = false;
        var noLimit = 0;
        var notSet = copy.NotSetInForce;
        if (copy.EndsAfterMinutes is { } kept)
        {
            minutes = Math.Clamp(kept, StrategyRules.EndsAfterMinutesLowest, StrategyRules.EndsAfterMinutesHighest);
            clamped = kept > StrategyRules.EndsAfterMinutesHighest;
        }
        else if (copy.LatestEndAt is { } date)
        {
            (minutes, clamped) = StrategyRules.DurationFrom(date, copy.AttachedAt);
        }
        else
        {
            noLimit |= StrategyParameters.EndTimeBit;
        }

        if (copy.LowestValue is null)
            noLimit |= StrategyParameters.LowestValueBit;
        if (copy.HighestValue is null)
            noLimit |= StrategyParameters.HighestValueBit;

        // A not-set parameter is no "no limit": the person never chose one (decision 120).
        noLimit &= ~notSet;

        var strategy = new Strategy
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = copy.OwnerParticipantId,
            Name = name ?? copy.Name,
            StrategyBody = copy.StrategyBody,
            CreatedAt = now,
            UpdatedAt = now,
            IsActive = true,
            Version = 0,
            EndsAfterMinutes = minutes,
            NoLimitDefaults = noLimit
        };
        strategy.SetGuardrails(copy.Guardrails with { LatestEndAt = null });
        return (strategy, clamped);
    }

    /// <summary>
    /// T21 (task document 2.8): this strategy as an edit leaves it, in memory only: the name, the
    /// body and the guardrails given, the edit's time, and the version one past
    /// <paramref name="expectedVersion"/>, the version the save checks. The repository's
    /// conditional save writes exactly these values, or nothing. T62: and the end time's default
    /// as a duration and the "no limit" defaults.
    /// </summary>
    public void ApplyEdit(
        string? name,
        string? strategyBody,
        StrategyGuardrails guardrails,
        uint expectedVersion,
        DateTimeOffset now,
        int? endsAfterMinutes,
        int noLimitDefaults)
    {
        ArgumentNullException.ThrowIfNull(guardrails);
        Name = name;
        StrategyBody = strategyBody;
        SetGuardrails(guardrails);
        EndsAfterMinutes = endsAfterMinutes;
        NoLimitDefaults = noLimitDefaults & StrategyParameters.AllBits;
        UpdatedAt = now;
        Version = expectedVersion + 1;
    }

    private void SetGuardrails(StrategyGuardrails guardrails)
    {
        LowestValue = guardrails.LowestValue;
        HighestValue = guardrails.HighestValue;
        Currency = guardrails.Currency;
        MaxRounds = guardrails.MaxRounds;
        LatestEndAt = guardrails.LatestEndAt;
        AcceptNeedsOwner = guardrails.AcceptNeedsOwner;
        AcceptedTermsJson = guardrails.AcceptedTerms.ToStored();
        StricterAfterDeal = guardrails.StricterAfterDeal;
    }
}
