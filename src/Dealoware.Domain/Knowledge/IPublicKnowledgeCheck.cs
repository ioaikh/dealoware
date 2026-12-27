namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.6, task document 2.6): one of the listing checks a public knowledge text passes, beside
/// the engine's own contact check (<see cref="KnowledgeText.Refusal"/>). The prohibited list and
/// the field check register theirs behind it. A file has no held state, so a check that would hold
/// a listing refuses the text. It is asked before any transaction opens, since it may call out to
/// another service.
/// </summary>
public interface IPublicKnowledgeCheck
{
    Task<PublicKnowledgeCheckResult> CheckAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>The answer of a public check: it passes, or it refuses with a reason the owner can read.</summary>
public sealed record PublicKnowledgeCheckResult
{
    private PublicKnowledgeCheckResult(string? reason) => Reason = reason;

    /// <summary>The refusal's reason; null when the text passes.</summary>
    public string? Reason { get; }

    public bool Passes => Reason is null;

    public static readonly PublicKnowledgeCheckResult Pass = new(reason: null);

    public static PublicKnowledgeCheckResult Refuse(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new PublicKnowledgeCheckResult(reason);
    }
}

/// <summary>The default adapter: it passes every text, so an engine with no other check works.</summary>
public sealed class PassingPublicKnowledgeCheck : IPublicKnowledgeCheck
{
    public Task<PublicKnowledgeCheckResult> CheckAsync(string text, CancellationToken cancellationToken = default)
        => Task.FromResult(PublicKnowledgeCheckResult.Pass);
}

/// <summary>Every registered <see cref="IPublicKnowledgeCheck"/>, asked in order: the first refusal is the answer.</summary>
public sealed class PublicKnowledgeChecks
{
    private readonly IReadOnlyList<IPublicKnowledgeCheck> _checks;

    public PublicKnowledgeChecks(IEnumerable<IPublicKnowledgeCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        _checks = checks.ToList();
    }

    public async Task<PublicKnowledgeCheckResult> CheckAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var check in _checks)
        {
            var result = await check.CheckAsync(text, cancellationToken).ConfigureAwait(false);
            if (!result.Passes)
                return result;
        }

        return PublicKnowledgeCheckResult.Pass;
    }

    /// <summary>
    /// Every check of a text, by an approval and by a suggestion: null when it may be stored in a
    /// file of <paramref name="audience"/>, otherwise the refusal's sentence. An owner's rewrite asks
    /// the same two one by one, since the file's version is compared between them. The
    /// engine's own (<see cref="KnowledgeText.Refusal"/>) first; the registered ones only for a
    /// public body that passed them. No transaction is open here: a check may call another service.
    /// </summary>
    public async Task<string?> RefusalAsync(string body, string audience, CancellationToken cancellationToken = default)
        => KnowledgeText.Refusal(body, audience)
           ?? (audience == KnowledgeAudience.Public ? (await CheckAsync(body, cancellationToken).ConfigureAwait(false)).Reason : null);
}
