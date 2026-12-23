using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;

namespace Dealoware.Infrastructure.AfterDealRules;

/// <summary>
/// T21d (E3.6, E5.1, PRD decision 61, question 2 (a), task document 2.6): the strategy's stricter
/// after-deal rule, registered in place of <see cref="NoStricterRule"/>. It answers yes exactly
/// when the copy that applies to the listing owner's side of the agreed negotiation has
/// <c>stricterAfterDeal</c> true: the owner's copy on that negotiation, or else, only for a
/// negotiation started before T62 and not yet filled, the owner's copy on the listing (2.5,
/// question 1 (a); T62 task document 2.3, 2.6: for a negotiation started from T62 the owner's copy
/// on the negotiation, the start copy or what the owner attached or edited there since, decides
/// alone, and with none there the answer is no). The other party's copy never decides what happens to the
/// owner's listing, and an owner who is not a party to the negotiation has no side there, so
/// nothing applies.
/// <para>
/// The copy is found only through <see cref="IStrategyResolver.ForSideAsync"/>, never from an
/// original or a strategy ID. The resolver works on the request's own database context, so the
/// accept's one read runs inside the accept's transaction, after its listing claim and its move to
/// Agreed, with no lock (2.8). The accept asks this rule only for a repeatable listing, so nothing
/// a strategy says can make a single item repeatable.
/// </para>
/// </summary>
public sealed class StrategyAfterDealRule : IAfterDealRule
{
    private readonly IStrategyResolver _resolver;

    public StrategyAfterDealRule(IStrategyResolver resolver)
    {
        _resolver = resolver;
    }

    public async Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        var applied = await _resolver.ForSideAsync(question.NegotiationId, question.OwnerParticipantId, cancellationToken);
        return applied?.Copy.StricterAfterDeal == true;
    }
}
