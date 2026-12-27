namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.7, task document 2.8): the engine's one handle on the secure store of platform
/// knowledge, chosen by settings. It reads and has no way to write: the store's writer is the
/// Platform, never the engine. What it reads is for the operator's review queue alone, so no route
/// or tool of a participant or a bot may answer it (KNO-4).
/// </summary>
public interface IPlatformKnowledgeReader
{
    /// <summary>The notes the store holds about one subject, in the store's order; none when it holds none.</summary>
    /// <exception cref="PlatformKnowledgeUnavailableException">The store did not answer in its form.</exception>
    Task<IReadOnlyList<PlatformKnowledgeNote>> ReadAsync(PlatformKnowledgeSubject subject, CancellationToken cancellationToken = default);
}

/// <summary>What platform knowledge is about: a participant, a bot or a listing, by its ID.</summary>
public sealed record PlatformKnowledgeSubject
{
    public PlatformKnowledgeSubject(string kind, Guid id)
    {
        if (!KnowledgeSubjectKind.IsKnown(kind))
            throw new ArgumentException("The subject is a participant, a bot or a listing.", nameof(kind));
        if (id == Guid.Empty)
            throw new ArgumentException("Knowledge names its subject.", nameof(id));
        Kind = kind;
        Id = id;
    }

    /// <summary>One of <see cref="KnowledgeSubjectKind"/>.</summary>
    public string Kind { get; }

    public Guid Id { get; }
}

/// <summary>One note of the store: its text, when it was made (UTC) and where it came from.</summary>
public sealed record PlatformKnowledgeNote(string Text, DateTimeOffset At, string From);

/// <summary>
/// The one fault of a store that could not be read, whatever went wrong. It holds no address, no
/// key, nothing of the answer and no inner exception, since any of them may name the store.
/// </summary>
public sealed class PlatformKnowledgeUnavailableException : Exception
{
    public const string Text = "Platform knowledge could not be read.";

    public PlatformKnowledgeUnavailableException() : base(Text)
    {
    }
}
