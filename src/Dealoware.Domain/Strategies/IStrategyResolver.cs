namespace Dealoware.Domain.Strategies;

/// <summary>
/// T21c (task document 2.5): the copy that applies to one side of one negotiation, with its
/// name, body, guardrails and version as one statement read them, and where it is attached:
/// <see cref="StrategyTargetKind.Negotiation"/> (the side's own copy on the negotiation) or
/// <see cref="StrategyTargetKind.Listing"/> (the side's copy on the listing it owns).
/// </summary>
public sealed record AppliedStrategy(AttachedStrategy Copy, StrategyTargetKind From);

/// <summary>
/// T21c (E5.2, question 1 (a), task document 2.5): the one way to find which copy applies to one
/// side of one negotiation. T21's after-deal rule uses it; T22's guardrail check, its round count
/// and its doorway read of a strategy must use it too, never a strategy ID the assistant sends,
/// and never an original (2.9).
/// <list type="number">
/// <item>The caller must be a party to the negotiation; otherwise none applies.</item>
/// <item>That side's live copy on the negotiation applies.</item>
/// <item>Otherwise, only for a negotiation whose marker
/// (<see cref="Negotiations.Negotiation.StrategyCopiedAtStart"/>) is false, if that side owns the
/// negotiation's listing, its live copy on the listing applies. A listing copy whose owner is no
/// longer the listing's owner is ignored. T62 (task document 2.3): a negotiation started from T62,
/// or filled since (2.9), is marked, so there the listing's copy never applies; a seller who
/// detaches the negotiation's copy leaves none applying there.</item>
/// <item>Otherwise none applies.</item>
/// </list>
/// One SQL statement reads the side's live copies on the negotiation and on its listing, joined to
/// the listing's owner (a left join, used only for rule 3), so on PostgreSQL it reads one consistent picture; the choice between the
/// two rows is made in code. It never reads <c>Strategies</c>, so nothing done to an original
/// changes its answer. It takes no lock, and filters on no status of the negotiation or the
/// listing: each caller checks the statuses it needs.
/// </summary>
public interface IStrategyResolver
{
    /// <summary>The copy that applies to <paramref name="sub"/>'s side of the negotiation; null when none does.</summary>
    Task<AppliedStrategy?> ForSideAsync(Guid negotiationId, string sub, CancellationToken cancellationToken = default);
}
