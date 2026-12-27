using Dealoware.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T47 (KNO-13, task document 2.2): the bound of a knowledge file's history. The only delete of a
/// knowledge row the engine makes, so <c>KnowledgeRevisions</c> is the one knowledge table in
/// <see cref="DatabaseCheck.HardDeleteTables"/>.
/// </summary>
public static class KnowledgeHistory
{
    /// <summary>
    /// Removes the revisions of <paramref name="fileId"/> older than the latest
    /// <see cref="KnowledgeRevision.Kept"/>, once its revision <paramref name="newest"/> is added, on
    /// the caller's context and in the caller's transaction. A file's version moves by one at each
    /// change, so the versions say which those are. Returns how many went: one at most, a change at
    /// a time.
    /// </summary>
    public static Task<int> TrimAsync(DealowareDbContext db, Guid fileId, uint newest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (newest <= KnowledgeRevision.Kept)
            return Task.FromResult(0);

        var last = newest - KnowledgeRevision.Kept;
        return db.KnowledgeRevisions
            .Where(r => r.FileId == fileId && r.Version <= last)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
