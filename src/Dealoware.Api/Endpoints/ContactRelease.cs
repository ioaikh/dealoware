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
/// </summary>
internal static class ContactRelease
{
    internal readonly record struct Released(bool Allowed, string? ContactEmail, bool Verified = false);

    internal static async Task<Released> ForNegotiationAsync(
        IAcceptGrantRepository grants,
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

        return await FromGrantorAsync(participants, fieldPolicy, callerSub, grant.GrantorSub, verifiedEmailRule, cancellationToken);
    }

    internal static async Task<Released> ForAcceptedOfferAsync(
        IAcceptGrantRepository grants,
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

        return await FromGrantorAsync(participants, fieldPolicy, callerSub, grant.GrantorSub, verifiedEmailRule, cancellationToken);
    }

    /// <summary>
    /// T17 (task document 2.8): the release for a grant in hand, such as the two the accept has
    /// just made and not yet saved: the same rule, with the grantee as the principal.
    /// </summary>
    internal static Task<Released> ForGrantAsync(
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        AcceptGrant grant,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return FromGrantorAsync(participants, fieldPolicy, grant.GranteeSub, grant.GrantorSub, verifiedEmailRule, cancellationToken);
    }

    /// <summary>
    /// T20 (task document 2.7): the release of a grantor already read (the accept's answer): the
    /// same rule as a grant's, for a counterparty in hand.
    /// </summary>
    internal static Released ForGrantor(IFieldPolicy fieldPolicy, string callerSub, Participant grantor, bool verifiedEmailRule)
    {
        ArgumentNullException.ThrowIfNull(grantor);
        var context = FieldResourceContext.ForAcceptedNegotiation(grantor.Sub, callerSub);
        var principal = FieldPrincipal.User(callerSub);
        if (!fieldPolicy.Evaluate(principal, FieldClass.ContactEmail, FieldAction.ShareOutbound, context))
            return default;

        // T24: a suspended grantor's email is not given, in the form T20 uses for one not verified.
        if (!grantor.IsActive)
            return new Released(true, null, false);

        var verified = grantor.ContactEmailVerifiedAt is not null
                       && fieldPolicy.Evaluate(principal, FieldClass.ContactEmailVerified, FieldAction.ShareOutbound, context);
        // Under the rule an email is shared only when it is verified (E4.1: "never shared").
        var email = verifiedEmailRule && !verified ? null : grantor.ContactEmail;
        return new Released(true, email, verified);
    }

    private static async Task<Released> FromGrantorAsync(
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        string callerSub,
        string grantorSub,
        bool verifiedEmailRule,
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

        return ForGrantor(fieldPolicy, callerSub, grantor, verifiedEmailRule);
    }
}
