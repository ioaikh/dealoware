using Dealoware.Api.Auth;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.Api.Knowledge;

/// <summary>
/// T47 (E9.6, E1.8, task document 2.6, D3; T61's task document, section 1): T61's field check of a
/// public knowledge text, behind <see cref="IPublicKnowledgeCheck"/>. The whole text passes the
/// listing contact rules and the chain of descriptions, as a listing's description does. A file has
/// no held state, so a text the check would hold a listing for is refused, with the check's own
/// fixed sentence. A blank text is not checked, as a listing's blank field is not.
/// <para>
/// The request's caller is the participant whose share of an outside service's day the check takes
/// (T61's task document 2.4), so one person's notes cannot use the day up for the others. A word the
/// AI model proposes waits for the operator, as from a listing (T61's 2.7): it is kept right after
/// the check, since no transaction is open here, whatever becomes of the write.
/// </para>
/// </summary>
public sealed class PublicKnowledgeFieldCheck : IPublicKnowledgeCheck
{
    /// <summary>What the refusal's sentence calls the text, as <see cref="KnowledgeText.ContactDetails"/> does.</summary>
    public const string Field = "Public knowledge";

    private readonly FieldCheckRunner _fieldCheck;
    private readonly FieldTermIntake _proposals;
    private readonly IHttpContextAccessor _request;

    public PublicKnowledgeFieldCheck(FieldCheckRunner fieldCheck, FieldTermIntake proposals, IHttpContextAccessor request)
    {
        _fieldCheck = fieldCheck;
        _proposals = proposals;
        _request = request;
    }

    public async Task<PublicKnowledgeCheckResult> CheckAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
            return PublicKnowledgeCheckResult.Pass;

        var caller = _request.HttpContext is { } context ? await AuthHelper.GetCallerAsync(context, cancellationToken) : null;
        var check = await _fieldCheck.CheckAsync(
            new FieldCheckRequest([new CheckedText(FieldKinds.Description, Field, text)]) { ParticipantId = caller?.Sub },
            cancellationToken);
        await _proposals.KeepAsync(check);

        if (check.IsRefused)
            return PublicKnowledgeCheckResult.Refuse(check.Messages[0]);
        return check.Doubt is null
            ? PublicKnowledgeCheckResult.Pass
            : PublicKnowledgeCheckResult.Refuse(FieldCheckCopy.NotAccepted(Field));
    }
}
