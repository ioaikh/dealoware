namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T13 (spec §10, HLS E3.6; PRD decisions 30 and 61): the one place where a strategy's answer
/// "treat this repeatable listing as single" is read. The accept asks it only for a repeatable
/// listing, inside its transaction, after the negotiation's write; for a single listing it is
/// never asked, so no answer can make a single item repeatable. The engine's own answer is
/// always no; T21 replaces it.
/// </summary>
public interface IAfterDealRule
{
    /// <summary>True when this deal on a repeatable listing is to be treated as single.</summary>
    Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken cancellationToken);
}

/// <summary>What the accept tells the hook: the listing, its owner, the negotiation and the offer.</summary>
public sealed record AfterDealQuestion(
    Guid ArtifactId,
    string OwnerParticipantId,
    Guid NegotiationId,
    Guid OfferId);
