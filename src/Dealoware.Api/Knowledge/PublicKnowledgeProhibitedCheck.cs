using Dealoware.Application.Prohibited;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;

namespace Dealoware.Api.Knowledge;

/// <summary>
/// T23 (E9.6, task document 3.7): the prohibited list's check of a public knowledge text, behind
/// <see cref="IPublicKnowledgeCheck"/>, registered before the field check so that no outside call is
/// made for a text the list refuses. A file has no held state, so a word that would hold a listing
/// refuses the file too. The text is read as it is written.
/// </summary>
public sealed class PublicKnowledgeProhibitedCheck : IPublicKnowledgeCheck
{
    private readonly ProhibitedListCheck _check;

    public PublicKnowledgeProhibitedCheck(ProhibitedListCheck check)
    {
        _check = check;
    }

    public async Task<PublicKnowledgeCheckResult> CheckAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
            return PublicKnowledgeCheckResult.Pass;

        var refusal = await _check.RefusalAsync(
            new CheckedText(FieldKinds.Description, PublicKnowledgeFieldCheck.Field, text), cancellationToken);
        return refusal is null ? PublicKnowledgeCheckResult.Pass : PublicKnowledgeCheckResult.Refuse(refusal);
    }
}
