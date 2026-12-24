namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T22 (task document 2.2, step 1; question 11): T16's request key of a doorway call, as the Domain
/// sees it. The API project implements it over its <c>DealKey</c>. A read ignores the key
/// (3.3, the <c>Idempotency-Key</c> row), so T22d's reads carry none; the members a move uses (the
/// replay that returns a committed twin's stored answer, 2.2, step 6) come with the moves.
/// </summary>
public interface IDoorwayRequestKey
{
}
