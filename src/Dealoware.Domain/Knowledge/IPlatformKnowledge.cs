namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.7): the secure store for platform knowledge. With no store set, every read is empty.
/// No participant or bot call uses this. The Platform is the only writer, and that writer is not in the engine.
/// </summary>
public interface IPlatformKnowledge
{
    Task<string?> ReadAsync(string subjectKind, string subjectId, CancellationToken cancellationToken = default);
}
