namespace Dealoware.Domain.Strategies;

/// <summary>
/// Negotiation Strategy entity bound to owning Participant.
/// MVP Stage B minimal CRUD (P3 partial) - opaque/text StrategyBody.
/// 
/// Ownership: OwnerParticipantId == principal sub (query-plane enforced).
/// FieldClass ACL: StrategyBody - User R/W; OwnAgent R/W; Counterparty/Stranger/Unauth Deny.
/// 
/// OUT: Free-form condition engine (V1); Strategy sandbox A5 (V4);
///      Assistant runtime (Stage C/X1).
/// </summary>
public sealed class Strategy
{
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

    /// <summary>T21 (E5.1): the lowest value the owner will accept, in <see cref="ValueCurrency"/>.</summary>
    public decimal? LowestValue { get; private set; }

    /// <summary>T21 (E5.1): the highest value the owner will accept, in <see cref="ValueCurrency"/>.</summary>
    public decimal? HighestValue { get; private set; }

    /// <summary>T21 (E5.1): the unit of the two bounds. Required when either bound is set.</summary>
    public string? ValueCurrency { get; private set; }

    /// <summary>T21 (E5.1): the most rounds the owner will allow.</summary>
    public int? MaxRounds { get; private set; }

    /// <summary>T21 (E5.1): the latest time the owner will let the negotiation run.</summary>
    public DateTimeOffset? LatestEndAt { get; private set; }

    /// <summary>
    /// T21 (E5.1): an accept needs the owner unless this is false.
    /// Null on a row from before T21 means it does.
    /// </summary>
    public bool? AcceptNeedsOwner { get; private set; }

    /// <summary>T21 (E5.1): the terms the owner accepts, one per line.</summary>
    public string? AcceptedTerms { get; private set; }

    /// <summary>T21 (E5.1, E3.6): when true, a repeatable listing is treated as a single item. Never the other way.</summary>
    public bool? StricterAfterDeal { get; private set; }

    public bool NeedsOwnerToAccept => AcceptNeedsOwner != false;

    public const int AcceptedTermsMax = 2000;

    public const int MaxRoundsLimit = 100;

    private Strategy() { }

    /// <summary>
    /// Creates a new Strategy for the specified owner.
    /// </summary>
    /// <param name="ownerParticipantId">The owning participant's sub.</param>
    /// <param name="name">Optional name for the strategy.</param>
    /// <param name="strategyBody">Optional strategy body content.</param>
    /// <returns>Tuple of (Strategy, Errors).</returns>
    public static (Strategy? Strategy, IList<string> Errors) Create(
        string ownerParticipantId,
        string? name = null,
        string? strategyBody = null)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(ownerParticipantId))
        {
            errors.Add("OwnerParticipantId is required");
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var now = DateTimeOffset.UtcNow;
        var strategy = new Strategy
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = ownerParticipantId,
            Name = name,
            StrategyBody = strategyBody,
            CreatedAt = now,
            UpdatedAt = now,
            IsActive = true
        };

        return (strategy, errors);
    }

    /// <summary>
    /// Updates the strategy name.
    /// </summary>
    public void UpdateName(string? name)
    {
        Name = name;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Updates the strategy body (owner-only operation).
    /// </summary>
    public void UpdateStrategyBody(string? strategyBody)
    {
        StrategyBody = strategyBody;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Deactivates this strategy.
    /// </summary>
    public void Deactivate()
    {
        IsActive = false;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// T21 (E5.1): replaces the guardrails. An omitted accept-needs-owner is true.
    /// An omitted stricter after-deal rule is false.
    /// </summary>
    public IList<string> SetGuardrails(
        decimal? lowest,
        decimal? highest,
        string? currency,
        int? maxRounds,
        DateTimeOffset? latestEndAt,
        bool? acceptNeedsOwner,
        string? acceptedTerms,
        bool? stricterAfterDeal)
    {
        var errors = new List<string>();
        var unit = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();
        if (lowest is not null || highest is not null)
        {
            if (unit is null || unit.Length is < 1 or > 8)
                errors.Add("valueCurrency is required when a value bound is set.");
        }
        else if (unit is not null)
        {
            errors.Add("valueCurrency is set only with a value bound.");
        }

        if (lowest is { } low && highest is { } high && low > high)
            errors.Add("lowestValue cannot be above highestValue.");

        if (maxRounds is < 1 or > MaxRoundsLimit)
            errors.Add($"maxRounds is a whole number from 1 to {MaxRoundsLimit}.");

        var terms = string.IsNullOrWhiteSpace(acceptedTerms) ? null : acceptedTerms.Trim();
        if (terms is { Length: > AcceptedTermsMax })
            errors.Add($"acceptedTerms is at most {AcceptedTermsMax} characters.");

        if (errors.Count > 0)
            return errors;

        LowestValue = lowest;
        HighestValue = highest;
        ValueCurrency = unit;
        MaxRounds = maxRounds;
        LatestEndAt = latestEndAt?.ToUniversalTime();
        AcceptNeedsOwner = acceptNeedsOwner ?? true;
        AcceptedTerms = terms;
        StricterAfterDeal = stricterAfterDeal ?? false;
        UpdatedAt = DateTimeOffset.UtcNow;
        return errors;
    }
}
