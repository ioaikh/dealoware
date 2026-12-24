namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T22e1 (task document 2.2, the tool table): <c>create_offer</c>'s members: the negotiation, and
/// the offer's amount, currency and terms, each optional as on <c>POST /negotiations/{id}/offers</c>.
/// </summary>
public sealed record PlaceParameters(Guid NegotiationId, decimal? Amount, string? Currency, string? Terms) : DoorwayParameters
{
    public override Guid? TargetId => NegotiationId;
}

/// <summary>
/// T22e1 (2.2): <c>counter_offer</c>'s members: the offer countered, and the counter's amount,
/// currency and terms, each optional as on <c>POST /offers/{id}/counter</c>.
/// </summary>
public sealed record CounterParameters(Guid OfferId, decimal? Amount, string? Currency, string? Terms) : DoorwayParameters
{
    public override Guid? TargetId => OfferId;
}

/// <summary>T22e1 (2.2): <c>decline_offer</c> and <c>withdraw_offer</c> (and, from T22f, <c>accept_offer</c>): the offer named.</summary>
public sealed record OfferTarget(Guid OfferId) : DoorwayParameters
{
    public override Guid? TargetId => OfferId;
}
