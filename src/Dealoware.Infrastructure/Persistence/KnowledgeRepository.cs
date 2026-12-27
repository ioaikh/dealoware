using Dealoware.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T47 (task document 2.4, 2.13): one change of a knowledge file: the file, its whole new body, and
/// the version the change was made from (0 for a file not written yet).
/// </summary>
public sealed record KnowledgeChange(
    Guid ParticipantId, string SubjectKind, Guid SubjectId, string Audience, string Body, uint VersionRead, DateTimeOffset Now);

/// <summary>
/// T47 (task document 2.4, 2.13): the file is no longer at the version a change was made from, so
/// the change is not made and its transaction rolls back. A <see cref="DbUpdateConcurrencyException"/>,
/// as every engine write that lost to another: the owner's rewrite answers its own 409, any other
/// route the engine's.
/// </summary>
public sealed class KnowledgeFileChangedException(Exception? inner = null)
    : DbUpdateConcurrencyException("The knowledge file has changed since it was read.", inner);

/// <summary>
/// T47 (E9.1, E9.3, task document 2.2, 2.4, 2.13): the one writer of the knowledge files and of
/// their history. It decides nothing about who may write: its callers ask that first.
/// </summary>
public sealed class KnowledgeRepository
{
    /// <summary>SQLite's names of the unique indexes' columns (<see cref="DatabaseErrors.IsUniqueViolationOfIndex"/>).</summary>
    private const string SubjectColumns =
        KnowledgeFile.TableName + "." + nameof(KnowledgeFile.SubjectKind) + ", "
        + KnowledgeFile.TableName + "." + nameof(KnowledgeFile.SubjectId) + ", "
        + KnowledgeFile.TableName + "." + nameof(KnowledgeFile.Audience) + ", "
        + KnowledgeFile.TableName + "." + nameof(KnowledgeFile.ParticipantId);

    private const string RevisionColumns =
        KnowledgeRevision.TableName + "." + nameof(KnowledgeRevision.FileId) + ", "
        + KnowledgeRevision.TableName + "." + nameof(KnowledgeRevision.Version);

    private readonly DealowareDbContext _db;

    public KnowledgeRepository(DealowareDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Makes <paramref name="change"/> in the caller's transaction: the file written only if its
    /// version is still the one read (or inserted, for version 0), the revision that
    /// <paramref name="revisionOf"/> makes of the file as written, and the history trimmed. Returns
    /// the file as written; throws <see cref="KnowledgeFileChangedException"/> when another write
    /// came first, a first write that met another on the unique index included.
    /// </summary>
    public async Task<KnowledgeFile> WriteAsync(
        KnowledgeChange change, Func<KnowledgeFile, KnowledgeRevision> revisionOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(revisionOf);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A knowledge file is written with its revision, in one transaction.");

        var stored = _db.KnowledgeFiles.Where(f =>
            f.SubjectKind == change.SubjectKind && f.SubjectId == change.SubjectId
            && f.Audience == change.Audience && f.ParticipantId == change.ParticipantId);
        KnowledgeFile written;
        if (change.VersionRead == 0)
        {
            if (await stored.AnyAsync(cancellationToken).ConfigureAwait(false))
                throw new KnowledgeFileChangedException();
            written = KnowledgeFile.FirstWrite(
                change.ParticipantId, change.SubjectKind, change.SubjectId, change.Audience, change.Body, change.Now);
            _db.KnowledgeFiles.Add(written);
        }
        else
        {
            var updated = await stored.Where(f => f.Version == change.VersionRead)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(f => f.Body, change.Body)
                        .SetProperty(f => f.Size, change.Body.Length)
                        .SetProperty(f => f.UpdatedAt, change.Now)
                        .SetProperty(f => f.Version, f => f.Version + 1),
                    cancellationToken)
                .ConfigureAwait(false);
            if (updated != 1)
                throw new KnowledgeFileChangedException();
            // The row is held until the commit, so this reads the change just made.
            written = await stored.AsNoTracking().SingleAsync(cancellationToken).ConfigureAwait(false);
        }

        _db.KnowledgeRevisions.Add(revisionOf(written));
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException fault) when (
            DatabaseErrors.IsUniqueViolationOfIndex(fault, KnowledgeFileEntityConfiguration.SubjectIndex, SubjectColumns)
            || DatabaseErrors.IsUniqueViolationOfIndex(fault, KnowledgeRevisionEntityConfiguration.FileIndex, RevisionColumns))
        {
            throw new KnowledgeFileChangedException(fault);
        }

        await KnowledgeHistory.TrimAsync(_db, written.Id, written.Version, cancellationToken).ConfigureAwait(false);
        return written;
    }

    /// <summary>The version stored now; 0 for a file never written.</summary>
    public Task<uint> VersionAsync(
        Guid participantId, string subjectKind, Guid subjectId, string audience, CancellationToken cancellationToken = default)
        => _db.KnowledgeFiles.AsNoTracking()
            .Where(f => f.SubjectKind == subjectKind && f.SubjectId == subjectId
                        && f.Audience == audience && f.ParticipantId == participantId)
            .Select(f => f.Version)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>Up to <paramref name="take"/> revisions of a file, newest first, only older than <paramref name="before"/> when given.</summary>
    public async Task<IReadOnlyList<KnowledgeRevision>> HistoryAsync(
        Guid fileId, uint? before, int take, CancellationToken cancellationToken = default)
    {
        var revisions = _db.KnowledgeRevisions.AsNoTracking().Where(r => r.FileId == fileId);
        if (before is { } version)
            revisions = revisions.Where(r => r.Version < version);
        return await revisions
            .OrderByDescending(r => r.Version)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
