using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T14 (E4.3): after an accept, either party can read the other's contact email
/// on a later read. The grant names whose email this caller may see. The field
/// policy still has to allow ShareOutbound, and the login email is never read.
/// </summary>
internal static class ContactRelease
{
    internal readonly record struct Released(bool Allowed, string? ContactEmail);

    internal static async Task<Released> ForNegotiationAsync(
        IAcceptGrantRepository grants,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        Guid negotiationId,
        string callerSub,
        bool requireVerified,
        CancellationToken cancellationToken)
    {
        var grant = await grants.GetByNegotiationAndGranteeAsync(negotiationId, callerSub, cancellationToken);
        if (grant is null)
            return default;

        return await FromGrantorAsync(participants, fieldPolicy, callerSub, grant.GrantorSub, requireVerified, cancellationToken);
    }

    internal static async Task<Released> ForAcceptedOfferAsync(
        IAcceptGrantRepository grants,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        Guid offerId,
        string callerSub,
        bool requireVerified,
        CancellationToken cancellationToken)
    {
        var grant = await grants.GetByOfferAndGranteeAsync(offerId, callerSub, cancellationToken);
        if (grant is null)
            return default;

        return await FromGrantorAsync(participants, fieldPolicy, callerSub, grant.GrantorSub, requireVerified, cancellationToken);
    }

    private static async Task<Released> FromGrantorAsync(
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        string callerSub,
        string grantorSub,
        bool requireVerified,
        CancellationToken cancellationToken)
    {
        var context = FieldResourceContext.ForAcceptedNegotiation(grantorSub, callerSub);
        var allowed = fieldPolicy.Evaluate(
            FieldPrincipal.User(callerSub),
            FieldClass.ContactEmail,
            FieldAction.ShareOutbound,
            context);
        if (!allowed)
            return default;

        var grantor = await participants.GetBySubAsync(grantorSub, cancellationToken);
        if (requireVerified && grantor?.ContactEmailVerified != true)
            return default;
        return new Released(true, grantor?.ContactEmail);
    }
}
