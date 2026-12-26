using Dealoware.Api.Auth;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Knowledge;

/// <summary>T47: whoever asks for knowledge, as a participant: the sub and the ID of one row.</summary>
public sealed record KnowledgeReader(string Sub, Guid ParticipantId)
{
    public static KnowledgeReader Of(CheckedCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new KnowledgeReader(caller.Sub, caller.ParticipantId);
    }
}

/// <summary>T47: a subject the caller owns now: its kind (<see cref="KnowledgeSubjectKind"/>) and its ID.</summary>
public sealed record OwnKnowledgeSubject(string Kind, Guid Id);

/// <summary>
/// T47 (task document 2.3): a stored file and the context the rulebook judges it in. The context's
/// owner is the sub of the participant on the file's own row, never of whoever the code that picked
/// the row took it for.
/// </summary>
public sealed record KnowledgeRead(KnowledgeFile File, FieldResourceContext Context)
{
    public FieldClass FieldClass => KnowledgeAccess.ClassOf(File.Audience);
}

/// <summary>T47: a listing's public file, for a caller who may read it; no file when it was never written.</summary>
public sealed record ListingKnowledge(bool Own, KnowledgeRead? Read);

/// <summary>T47 (E9.5): what a party of a negotiation may read of the listing and of the other side; files that hold text only.</summary>
public sealed record NegotiationKnowledge(ListingKnowledge? Listing, KnowledgeRead? OtherParty, IReadOnlyList<KnowledgeRead> OtherBots);

/// <summary>
/// T47 (task document 2.5): one file of <c>read_knowledge</c>'s answer: whether it was picked as the
/// caller's own side's, what it is about, for whom, and the stored row (none when never written).
/// </summary>
public sealed record AssistantKnowledge(bool Own, string SubjectKind, string Audience, KnowledgeRead? Read);

/// <summary>T47: one of the caller's written files, with no body.</summary>
public sealed record KnowledgeFileEntry(
    Guid Id, string SubjectKind, Guid SubjectId, string Audience, uint Version, int Size, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool Cancelled);

/// <summary>
/// T47 (E9.2, E9.5, KNO-2, KNO-3, task document 2.3): the one place that decides which knowledge
/// files a caller may read and write.
/// <list type="bullet">
/// <item>Their own: the participant's, each of their bots' (a cancelled one's too) and each listing's
/// they own now and have not removed, both audiences.</item>
/// <item>A listing's public file, for whoever search shows the listing to.</item>
/// <item>In a negotiation, while it is Open or Paused: the other participant's public file and those
/// of its bots that moved at the doorway there. Nothing of a participant who is inactive or deleted,
/// or of a cancelled bot.</item>
/// <item>The operator: a listing's public file.</item>
/// </list>
/// Every owner is a participant ID here; a listing's and a negotiation's subs are converted by one
/// lookup (<see cref="ParticipantAsync"/>). What is picked here is judged again by the rulebook
/// (<see cref="May"/>), by the owner stored on the file's row.
/// </summary>
public sealed class KnowledgeAccess
{
    /// <summary>The most bots of the other side whose public file is answered, the latest movers first (2.5).</summary>
    public const int OtherBotsShown = 5;

    private readonly DealowareDbContext _db;
    private readonly IArtifactRepository _artifacts;
    private readonly IFieldPolicy _fieldPolicy;

    public KnowledgeAccess(DealowareDbContext db, IArtifactRepository artifacts, IFieldPolicy fieldPolicy)
    {
        _db = db;
        _artifacts = artifacts;
        _fieldPolicy = fieldPolicy;
    }

    public static FieldClass ClassOf(string audience) => audience switch
    {
        KnowledgeAudience.Public => FieldClass.KnowledgePublic,
        KnowledgeAudience.Private => FieldClass.KnowledgePrivate,
        _ => throw new ArgumentException("The audience is public or private.", nameof(audience))
    };

    /// <summary>
    /// The rulebook's answer on a file, by the owner stored on its row. A refusal is the route's 404.
    /// </summary>
    public bool May(FieldPrincipal principal, KnowledgeRead read, FieldAction action = FieldAction.Read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return _fieldPolicy.Evaluate(principal, read.FieldClass, action, read.Context);
    }

    /// <summary>
    /// Whether the operator may read a file (E9.2, E9.5): a listing's public one alone. The class
    /// cannot say it, since it does not know its subject's kind.
    /// </summary>
    public bool OperatorMay(FieldPrincipal coreOwner, KnowledgeRead read)
    {
        ArgumentNullException.ThrowIfNull(coreOwner);
        ArgumentNullException.ThrowIfNull(read);
        return coreOwner.Type == PrincipalType.CoreOwner
               && read.File.SubjectKind == KnowledgeSubjectKind.Listing
               && May(coreOwner, read);
    }

    /// <summary>Whether the rulebook lets the caller do <paramref name="action"/> on their own files of an audience, written or not.</summary>
    public bool MayOwn(KnowledgeReader caller, string audience, FieldAction action)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return _fieldPolicy.Evaluate(
            FieldPrincipal.User(caller.Sub), ClassOf(audience), action, FieldResourceContext.ForNegotiation(caller.Sub, caller.Sub));
    }

    /// <summary>
    /// The subject when the caller owns it now, otherwise null (404): their own participant, one of
    /// their bots whatever its state, or a listing they own and have not removed.
    /// </summary>
    public async Task<OwnKnowledgeSubject?> OwnSubjectAsync(
        KnowledgeReader caller, string kind, Guid id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var owns = kind switch
        {
            KnowledgeSubjectKind.Participant => id == caller.ParticipantId,
            KnowledgeSubjectKind.Bot => await _db.Bots.AsNoTracking()
                .AnyAsync(b => b.Id == id && b.ParticipantId == caller.ParticipantId, cancellationToken),
            KnowledgeSubjectKind.Listing => await OwnsListingAsync(caller, id, cancellationToken),
            _ => throw new ArgumentException("The subject is a participant, a bot or a listing.", nameof(kind))
        };
        return owns ? new OwnKnowledgeSubject(kind, id) : null;
    }

    /// <summary>The caller's own file of a subject <see cref="OwnSubjectAsync"/> gave; null when it was never written.</summary>
    public Task<KnowledgeRead?> OwnFileAsync(
        KnowledgeReader caller, OwnKnowledgeSubject subject, string audience, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(subject);
        return ReadAsync(subject.Kind, subject.Id, audience, caller.ParticipantId, caller.Sub, cancellationToken);
    }

    /// <summary>
    /// Up to <paramref name="take"/> of the caller's written files they can reach now, the latest
    /// first written first, strictly after <paramref name="after"/> when given.
    /// </summary>
    public async Task<IReadOnlyList<KnowledgeFileEntry>> OwnFilesAsync(
        KnowledgeReader caller, int take, PartyListPlace? after, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var files = _db.KnowledgeFiles.AsNoTracking().Where(f =>
            f.ParticipantId == caller.ParticipantId
            && ((f.SubjectKind == KnowledgeSubjectKind.Participant && f.SubjectId == caller.ParticipantId)
                || (f.SubjectKind == KnowledgeSubjectKind.Bot
                    && _db.Bots.Any(b => b.Id == f.SubjectId && b.ParticipantId == caller.ParticipantId))
                || (f.SubjectKind == KnowledgeSubjectKind.Listing
                    && _db.Artifacts.Any(a => a.Id == f.SubjectId && a.DeletedAt == null && a.OwnerParticipantId == caller.Sub))));
        if (after is { } place)
        {
            files = files.Where(f => f.CreatedAt < place.CreatedAt
                                     || (f.CreatedAt == place.CreatedAt && f.Id.CompareTo(place.Id) < 0));
        }

        var rows = files
            .OrderByDescending(f => f.CreatedAt)
            .ThenByDescending(f => f.Id)
            .Take(take)
            .Select(f => new
            {
                File = f,
                Cancelled = f.SubjectKind == KnowledgeSubjectKind.Bot
                            && _db.Bots.Any(b => b.Id == f.SubjectId && b.CancelledAt != null)
            })
            .AsAsyncEnumerable();

        // The size is counted as the limit is, in UTF-16 units, which neither database's length()
        // is; read a row at a time, so no more than one body is held.
        var entries = new List<KnowledgeFileEntry>();
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            entries.Add(new KnowledgeFileEntry(
                row.File.Id, row.File.SubjectKind, row.File.SubjectId, row.File.Audience, row.File.Version,
                row.File.Body.Length, row.File.CreatedAt, row.File.UpdatedAt, row.Cancelled));
        }

        return entries;
    }

    /// <summary>
    /// A listing's public file for the caller: the owner's own, or that of a listing search shows
    /// them; null (404) for any other listing. It is the current owner's file, so a listing the
    /// operator moved starts with an empty one.
    /// </summary>
    public Task<ListingKnowledge?> ListingAsync(KnowledgeReader caller, Guid listingId, CancellationToken cancellationToken = default)
        => ListingAsync(caller, listingId, counterpartySub: null, cancellationToken);

    /// <summary>
    /// What the caller, a party of <paramref name="negotiation"/>, may read of the other side. The
    /// caller of this method has found the negotiation as the party's and applied its end time
    /// (<see cref="Endpoints.ExpiryOnRead"/>): only its status is asked here. A file of the other
    /// side that holds no text is left out, whatever the reason, so an answer never tells an empty
    /// file from an inactive person or a cancelled bot.
    /// </summary>
    public async Task<NegotiationKnowledge> InNegotiationAsync(
        KnowledgeReader caller, Negotiation negotiation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(negotiation);
        var callerIsA = negotiation.PartyAParticipantId == caller.Sub;
        if (!callerIsA && negotiation.PartyBParticipantId != caller.Sub)
            throw new ArgumentException("The caller is not a party of the negotiation.", nameof(caller));

        var listing = await ListingAsync(caller, negotiation.ArtifactId, caller.Sub, cancellationToken);

        // Question 4: only while the negotiation goes on.
        if (negotiation.Status is not (NegotiationStatus.Open or NegotiationStatus.Paused))
            return new NegotiationKnowledge(listing, null, []);

        var otherSub = callerIsA ? negotiation.PartyBParticipantId : negotiation.PartyAParticipantId;
        if (await ParticipantAsync(otherSub, cancellationToken) is not { Live: true } other)
            return new NegotiationKnowledge(listing, null, []);

        var otherParty = await ReadAsync(
            KnowledgeSubjectKind.Participant, other.Id, KnowledgeAudience.Public, other.Id, caller.Sub, cancellationToken);
        return new NegotiationKnowledge(
            listing,
            otherParty is { File.Body.Length: > 0 } ? otherParty : null,
            await OtherBotsAsync(negotiation.Id, other.Id, caller.Sub, cancellationToken));
    }

    /// <summary>
    /// The files the assistant <paramref name="botId"/> reads for its owner (2.5), the private one of
    /// each subject first: its owner's own and its own, written or not; with a negotiation, whose end
    /// time has been applied, also the listing's and the other side's, as
    /// <see cref="InNegotiationAsync"/> gives them. At most twelve.
    /// </summary>
    public async Task<IReadOnlyList<AssistantKnowledge>> ForAssistantAsync(
        KnowledgeReader caller, Guid botId, Negotiation? negotiation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var files = new List<AssistantKnowledge>();
        foreach (var (kind, id) in new[] { (KnowledgeSubjectKind.Participant, caller.ParticipantId), (KnowledgeSubjectKind.Bot, botId) })
        {
            if (await OwnSubjectAsync(caller, kind, id, cancellationToken) is not { } subject)
                continue;
            files.Add(await OwnForAssistantAsync(caller, subject, KnowledgeAudience.Private, cancellationToken));
            files.Add(await OwnForAssistantAsync(caller, subject, KnowledgeAudience.Public, cancellationToken));
        }

        if (negotiation is null)
            return files;

        var known = await InNegotiationAsync(caller, negotiation, cancellationToken);
        if (known.Listing is { } listing)
            files.AddRange(await ListingFilesAsync(caller, negotiation.ArtifactId, listing, cancellationToken));
        if (known.OtherParty is { } party)
            files.Add(new AssistantKnowledge(false, KnowledgeSubjectKind.Participant, KnowledgeAudience.Public, party));
        files.AddRange(known.OtherBots.Select(bot => new AssistantKnowledge(false, KnowledgeSubjectKind.Bot, KnowledgeAudience.Public, bot)));
        return files;
    }

    /// <summary>
    /// A listing's files for an assistant that names it (2.5): both for its owner's, the public one
    /// for one search shows its owner; null (404) for any other.
    /// </summary>
    public async Task<IReadOnlyList<AssistantKnowledge>?> ListingForAssistantAsync(
        KnowledgeReader caller, Guid listingId, CancellationToken cancellationToken = default)
        => await ListingAsync(caller, listingId, cancellationToken) is { } listing
            ? await ListingFilesAsync(caller, listingId, listing, cancellationToken)
            : null;

    private async Task<IReadOnlyList<AssistantKnowledge>> ListingFilesAsync(
        KnowledgeReader caller, Guid listingId, ListingKnowledge listing, CancellationToken cancellationToken)
    {
        var shown = new AssistantKnowledge(listing.Own, KnowledgeSubjectKind.Listing, KnowledgeAudience.Public, listing.Read);
        if (listing.Own)
        {
            var subject = new OwnKnowledgeSubject(KnowledgeSubjectKind.Listing, listingId);
            return [await OwnForAssistantAsync(caller, subject, KnowledgeAudience.Private, cancellationToken), shown];
        }

        return listing.Read is { File.Body.Length: > 0 } ? [shown] : [];
    }

    private async Task<AssistantKnowledge> OwnForAssistantAsync(
        KnowledgeReader caller, OwnKnowledgeSubject subject, string audience, CancellationToken cancellationToken)
        => new(true, subject.Kind, audience, await OwnFileAsync(caller, subject, audience, cancellationToken));

    /// <summary>
    /// The public files that hold text of the bots of <paramref name="other"/>, not cancelled, whose
    /// assistant key made a doorway move in the negotiation (T22's record on the offer history).
    /// </summary>
    private async Task<IReadOnlyList<KnowledgeRead>> OtherBotsAsync(
        Guid negotiationId, Guid other, string callerSub, CancellationToken cancellationToken)
    {
        var moved = _db.OfferHistory.AsNoTracking()
            .Where(h => h.NegotiationId == negotiationId && h.DoorwayBotId != null)
            .GroupBy(h => h.DoorwayBotId)
            .Select(g => new { BotId = g.Key, Last = g.Max(h => h.CreatedAt) });
        var rows = await (
                from m in moved
                join b in _db.Bots.AsNoTracking() on m.BotId equals b.Id
                join f in _db.KnowledgeFiles.AsNoTracking() on b.Id equals f.SubjectId
                join p in _db.Participants.AsNoTracking() on f.ParticipantId equals p.Id
                where b.ParticipantId == other && b.CancelledAt == null
                      && f.SubjectKind == KnowledgeSubjectKind.Bot && f.Audience == KnowledgeAudience.Public
                      && f.ParticipantId == other && f.Body != string.Empty
                orderby m.Last descending, b.Id
                select new { File = f, OwnerSub = p.Sub })
            .Take(OtherBotsShown)
            .ToListAsync(cancellationToken);
        return rows.Select(r => new KnowledgeRead(r.File, FieldResourceContext.ForNegotiation(r.OwnerSub, callerSub))).ToList();
    }

    private async Task<ListingKnowledge?> ListingAsync(
        KnowledgeReader caller, Guid listingId, string? counterpartySub, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (await OwnsListingAsync(caller, listingId, cancellationToken))
        {
            return new ListingKnowledge(true, await ReadAsync(
                KnowledgeSubjectKind.Listing, listingId, KnowledgeAudience.Public, caller.ParticipantId, caller.Sub, cancellationToken));
        }

        if (await _artifacts.GetShownOwnerAsync(listingId, caller.Sub, cancellationToken) is not { } ownerSub)
            return null;
        // Whether an owner's state hides the listing is search's rule; its public file goes with it.
        var owner = await ParticipantAsync(ownerSub, cancellationToken);
        return new ListingKnowledge(false, owner is null ? null : await ReadAsync(
            KnowledgeSubjectKind.Listing, listingId, KnowledgeAudience.Public, owner.Id, counterpartySub, cancellationToken));
    }

    private Task<bool> OwnsListingAsync(KnowledgeReader caller, Guid listingId, CancellationToken cancellationToken)
        => _db.Artifacts.AsNoTracking()
            .AnyAsync(a => a.Id == listingId && a.DeletedAt == null && a.OwnerParticipantId == caller.Sub, cancellationToken);

    private sealed record ParticipantRow(Guid Id, bool Live);

    /// <summary>The participant a sub names, and whether they are active and not deleted.</summary>
    private Task<ParticipantRow?> ParticipantAsync(string sub, CancellationToken cancellationToken)
        => _db.Participants.AsNoTracking()
            .Where(p => p.Sub == sub)
            .Select(p => new ParticipantRow(p.Id, p.IsActive && p.DeletedAt == null))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// The stored row of one file, with the sub of the participant the row names as its owner;
    /// <paramref name="counterpartySub"/> is the caller, or null for another's listing read outside
    /// a negotiation (2.3).
    /// </summary>
    private async Task<KnowledgeRead?> ReadAsync(
        string kind, Guid subjectId, string audience, Guid owner, string? counterpartySub, CancellationToken cancellationToken)
    {
        var row = await (
                from f in _db.KnowledgeFiles.AsNoTracking()
                join p in _db.Participants.AsNoTracking() on f.ParticipantId equals p.Id
                where f.SubjectKind == kind && f.SubjectId == subjectId && f.Audience == audience && f.ParticipantId == owner
                select new { File = f, OwnerSub = p.Sub })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : new KnowledgeRead(row.File, FieldResourceContext.ForNegotiation(row.OwnerSub, counterpartySub));
    }
}
