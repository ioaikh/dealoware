namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63 (answer Q3's follow-ups, task document 2.7, 3.6): one side's goal in one negotiation,
/// written once by the start and never changed: the buyer's as given at the start, else the
/// buyer's profile goal; the seller's profile goal. A side with no row (a negotiation started
/// before T63, or by the previous release) reads <see cref="NegotiationGoals.Default"/>, not
/// picked. Keyed by the negotiation and the side; no foreign key and no participant column, as
/// T22's doorway rows. Read by its owner only (field class <c>StrategyDefaults</c>); read and add
/// only for the API's login. T63a adds the table and this entity; the start writes the rows from
/// T63f on (<see cref="AtStart"/>).
/// </summary>
public sealed class NegotiationSideGoal
{
    public const string TableName = "NegotiationSideGoals";

    /// <summary>Party A's side (the buyer, who starts the negotiation).</summary>
    public const string SideA = "a";

    /// <summary>Party B's side (the seller, the listing's owner).</summary>
    public const string SideB = "b";

    /// <summary>The longest side stored.</summary>
    public const int SideMax = 1;

    public Guid NegotiationId { get; private set; }

    /// <summary><see cref="SideA"/> or <see cref="SideB"/>.</summary>
    public string Side { get; private set; } = string.Empty;

    /// <summary>One of <see cref="NegotiationGoals.All"/>.</summary>
    public string Goal { get; private set; } = string.Empty;

    /// <summary>False when the goal is the default of a person who never picked one.</summary>
    public bool Picked { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private NegotiationSideGoal() { }

    /// <summary>
    /// T63f (task document 2.7): the goal of one side at the start: <paramref name="given"/> when
    /// the side gave one there (the buyer's <c>goal</c>), else the side's profile goal
    /// (<paramref name="profileGoal"/>), else <see cref="NegotiationGoals.Default"/>, not picked.
    /// A code not of <see cref="NegotiationGoals.All"/> counts as none (the start refuses one
    /// given; the database checks the profile's).
    /// </summary>
    public static NegotiationSideGoal AtStart(Guid negotiationId, string side, string? given, string? profileGoal, DateTimeOffset now)
    {
        if (side is not (SideA or SideB))
            throw new ArgumentException("A side is a or b.", nameof(side));

        var goal = IsGoal(given) ? given : IsGoal(profileGoal) ? profileGoal : null;
        return new NegotiationSideGoal
        {
            NegotiationId = negotiationId,
            Side = side,
            Goal = goal ?? NegotiationGoals.Default,
            Picked = goal is not null,
            CreatedAt = now
        };
    }

    private static bool IsGoal(string? code) => code is not null && NegotiationGoals.All.Contains(code, StringComparer.Ordinal);
}
