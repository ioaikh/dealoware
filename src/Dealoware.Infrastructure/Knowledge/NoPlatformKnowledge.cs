using Dealoware.Domain.Knowledge;

namespace Dealoware.Infrastructure.Knowledge;

/// <summary>T47 (E9.7): the engine runs with no platform-knowledge store until one is configured.</summary>
public sealed class NoPlatformKnowledge : IPlatformKnowledge
{
    public Task<string?> ReadAsync(string subjectKind, string subjectId, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);
}
