using Dealoware.Domain.Knowledge;

namespace Dealoware.Infrastructure.Knowledge;

/// <summary>T47 (E9.7, task document 2.8): the default adapter, an engine with no store: no subject has notes.</summary>
public sealed class NoPlatformKnowledge : IPlatformKnowledgeReader
{
    public Task<IReadOnlyList<PlatformKnowledgeNote>> ReadAsync(PlatformKnowledgeSubject subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return Task.FromResult<IReadOnlyList<PlatformKnowledgeNote>>([]);
    }
}
