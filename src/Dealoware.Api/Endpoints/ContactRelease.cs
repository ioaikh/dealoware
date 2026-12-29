using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T14 (E4.3): after an accept, either party can read the other's contact email
/// on a later read. The grant names whose email this caller may see. The field
/// policy still has to allow ShareOutbound, and the login email is never read.
/// <para>
/// T20 (E4.1, task document 2.7, 3.5): with the email goes whether it carries the Platform's
/// verified mark (<see cref="Released.Verified"/>). Under the verified-email rule (a Platform
/// identity is set) an email is given only when its owner has the mark; otherwise the release is
/// still allowed but holds no email.
/// </para>
/// <para>
/// T24 (E6.7, the owner's answer of 21 December 2026, T24 task document 3.4): while the owner of the
/// email is suspended the release holds no email and says "not verified", in every contact read, the
/// accept's answer and its replay, and a deal signed meanwhile. The next read after a reinstatement
/// has it again; a signed deal is never rewritten.
/// </para>
/// <para>
/// T28 (E4.1, E4.3): the email is the one of the grantor's side of the grant's negotiation, which the
/// deal fixed, also when that negotiation is marked deleted. An empty side, of a deal made before T28
/// or without a Platform identity, gives the grantor's own, as before. With no such negotiation the
/// release holds no email: the grantor's own may be a newer one, which this caller must not get.
/// </para>
/// </summary>
internal static class ContactRelease
{
    internal readonly record struct Released(bool Allowed, string? ContactEmail, bool Verified = false);

    internal static async Task<Released> ForNegotiationAsync(
        IAcceptGrantRepository grants,
        INegotiationRepository negotiations,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        Guid negotiationId,
        string callerSub,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        var grant = await grants.GetByNegotiationAndGranteeAsync(negotiationId, callerSub, cancellationToken);
        if (grant is null)
            return default;

        return await ForGrantAsync(
            participants, fieldPolicy, grant, await negotiations.GetContactsAsync(grant.NegotiationId, cancellationToken), verifiedEmailRule, cancellationToken);
    }

    internal static async Task<Released> ForAcceptedOfferAsync(
        IAcceptGrantRepository grants,
        INegotiationRepository negotiations,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        Guid offerId,
        string callerSub,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        var grant = await grants.GetByOfferAndGranteeAsync(offerId, callerSub, cancellationToken);
        if (grant is null)
            return default;

        return await ForGrantAsync(
            participants, fieldPolicy, grant, await negotiations.GetContactsAsync(grant.NegotiationId, cancellationToken), verifiedEmailRule, cancellationToken);
    }

    /// <summary>
    /// T17 (task document 2.8): the release for a grant in hand, such as the two the accept has
    /// just made and not yet saved: the same rule, with the grantee as the principal. T28:
    /// <paramref name="contacts"/> are the sides of the grant's negotiation, null when it has no row.
    /// </summary>
    internal static async Task<Released> ForGrantAsync(
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        AcceptGrant grant,
        NegotiationContacts? contacts,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        var allowed = fieldPolicy.Evaluate(
            FieldPrincipal.User(grant.GranteeSub),
            FieldClass.ContactEmail,
            FieldAction.ShareOutbound,
            FieldResourceContext.ForAcceptedNegotiation(grant.GrantorSub, grant.GranteeSub));
        if (!allowed)
            return default;

        // A deleted grantor is not found; the read stays sealed, as the accept's
        // answer does for a deleted counterparty. A grantor with no contact email
        // set is released with no address (includesContactEmail true, the email
        // absent), as the accept's answer releases it; T20 makes it a verified one.
        var grantor = await participants.GetBySubAsync(grant.GrantorSub, cancellationToken);
        if (grantor is null)
            return default;

        return ForGrantor(fieldPolicy, grant.GranteeSub, grantor, contacts, verifiedEmailRule);
    }

    /// <summary>
    /// T20 (task document 2.7): the release of a grantor already read (the accept's answer): the
    /// same rule as a grant's, for a counterparty in hand.
    /// </summary>
    internal static Released ForGrantor(
        IFieldPolicy fieldPolicy, string callerSub, Participant grantor, NegotiationContacts? contacts, bool verifiedEmailRule)
    {
        ArgumentNullException.ThrowIfNull(grantor);
        var context = FieldResourceContext.ForAcceptedNegotiation(grantor.Sub, callerSub);
        var principal = FieldPrincipal.User(callerSub);
        if (!fieldPolicy.Evaluate(principal, FieldClass.ContactEmail, FieldAction.ShareOutbound, context))
            return default;

        // T24: a suspended grantor's email is not given, in the form T20 uses for one not verified.
        // T28: nor is any without the negotiation it was given in.
        if (!grantor.IsActive || contacts is null)
            return new Released(true, null, false);

        var verified = grantor.ContactEmailVerifiedAt is not null
                       && fieldPolicy.Evaluate(principal, FieldClass.ContactEmailVerified, FieldAction.ShareOutbound, context);
        // Under the rule an email is shared only when it is verified (E4.1: "never shared"). T28: the
        // side's, which is only ever a verified one, else the grantor's own.
        var email = verifiedEmailRule && !verified ? null : contacts.Of(grantor.Sub)?.Email ?? grantor.ContactEmail;
        return new Released(true, email, verified);
    }
}
