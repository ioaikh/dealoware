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
        CancellationToken cancellationToken)
    {
        var grant = await grants.GetByNegotiationAndGranteeAsync(negotiationId, callerSub, cancellationToken);
        if (grant is null)
            return default;

        return await FromGrantorAsync(participants, fieldPolicy, callerSub, grant.GrantorSub, cancellationToken);
    }

    internal static async Task<Released> ForAcceptedOfferAsync(
        IAcceptGrantRepository grants,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        Guid offerId,
        string callerSub,
        CancellationToken cancellationToken)
    {
        var grant = await grants.GetByOfferAndGranteeAsync(offerId, callerSub, cancellationToken);
        if (grant is null)
            return default;

        return await FromGrantorAsync(participants, fieldPolicy, callerSub, grant.GrantorSub, cancellationToken);
    }

    /// <summary>
    /// T17 (task document 2.8): the release for a grant in hand, such as the two the accept has
    /// just made and not yet saved: the same rule, with the grantee as the principal.
    /// </summary>
    internal static Task<Released> ForGrantAsync(
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        AcceptGrant grant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return FromGrantorAsync(participants, fieldPolicy, grant.GranteeSub, grant.GrantorSub, cancellationToken);
    }

    private static async Task<Released> FromGrantorAsync(
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        string callerSub,
        string grantorSub,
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

        // A deleted grantor is not found; the read stays sealed, as the accept's
        // answer does for a deleted counterparty. A grantor with no contact email
        // set is released with no address (includesContactEmail true, the email
        // absent), as the accept's answer releases it; T20 makes it a verified one.
        var grantor = await participants.GetBySubAsync(grantorSub, cancellationToken);
        if (grantor is null)
            return default;

        return new Released(true, grantor.ContactEmail);
    }
}
