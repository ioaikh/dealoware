using Dealoware.Api.Auth;
using Dealoware.Api.Knowledge;
using Dealoware.Application.Knowledge;
using Dealoware.Application.Paging;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T47 (E9.4, KNO-7, KNO-8, task document 2.7, 3.1 to 3.4): the owner's decisions on what their
/// assistant suggested for their knowledge files, on the pattern of <see cref="WaitingAcceptEndpoints"/>.
/// <list type="bullet">
/// <item><c>GET /knowledge/suggestions</c>: the caller's suggestions, newest first, those that wait
/// or all, with the operator's setting "private additions wait".</item>
/// <item><c>GET /knowledge/suggestions/{id}</c>: one of the caller's, in any status.</item>
/// <item><c>POST …/approve</c>: the lines are added to the file, its revision with them, in one
/// transaction with the row's move from <c>waiting</c>; a public file's checks run again first.</item>
/// <item><c>POST …/reject</c>: the row alone moves; the file is not touched.</item>
/// </list>
/// A decision repeated is 200 with the row as it is; the other one 409. A suggestion ends when its
/// listing or its bot is no longer there for its owner: read as <c>ended</c>, never written. No route
/// is marked for the assistant doorway, so T20's gate refuses an assistant key (403): an assistant
/// never decides on what it suggested. No line and no body is logged.
/// </summary>
public static class KnowledgeSuggestionEndpoints
{
    /// <summary>3.4: a decision on a suggestion that does not wait, or no longer does.</summary>
    public const string NoLongerWaiting = "This suggestion is no longer waiting.";

    /// <summary>3.4: an approval that would take the file past <see cref="KnowledgeText.MaxLength"/>.</summary>
    public const string FileTooLong = "Adding this suggestion would make the file longer than 16,000 characters. Shorten the file first.";

    /// <summary>3.3: a list asked for by any other word than <c>waiting</c> or <c>all</c>.</summary>
    public const string BadStatus = "status must be waiting or all.";

    /// <summary>The list's <c>status</c> for the caller's every suggestion.</summary>
    public const string AllStatuses = "all";

    public const int PerPage = 50;

    private const char SuggestionsLetter = 's';

    /// <summary>The list's cursor: when the last suggestion shown was made, and its ID.</summary>
    private static readonly PageCursor Cursors = new(new Dictionary<char, IReadOnlyList<ulong>>
    {
        [SuggestionsLetter] = [(ulong)DateTimeOffset.MaxValue.UtcTicks]
    });

    public static void MapKnowledgeSuggestionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/knowledge/suggestions");

        group.MapGet("/", ListAsync)
            .WithName("ListKnowledgeSuggestions")
            .Produces<KnowledgeSuggestionListResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetKnowledgeSuggestion")
            .Produces<KnowledgeSuggestionResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/approve", ApproveAsync)
            .WithName("ApproveKnowledgeSuggestion")
            .Produces<KnowledgeApprovalResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/reject", RejectAsync)
            .WithName("RejectKnowledgeSuggestion")
            .Produces<KnowledgeRejectionResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    /// <summary>What an approval needs.</summary>
    private sealed record ApprovalServices(
        DealowareDbContext Db,
        KnowledgeAccess Access,
        KnowledgeRepository Files,
        PublicKnowledgeChecks Checks,
        IEngineUnitOfWork UnitOfWork,
        TimeProvider Clock,
        ILoggerFactory Loggers);

    /// <summary>A suggestion of the caller's as it reads now.</summary>
    private sealed record OwnSuggestion(KnowledgeSuggestion Row, string Status, bool FromCancelledBot)
    {
        public KnowledgeSuggestionResponse Answer => KnowledgeSuggestionResponse.Of(Row, Status, FromCancelledBot);
    }

    /// <summary>
    /// The caller's suggestions that still wait (2.7): stored <c>waiting</c>, for their own file, a
    /// bot of theirs that is not cancelled, or a listing they own now and have not removed. A stored
    /// <c>waiting</c> outside these reads <c>ended</c>.
    /// </summary>
    private static IQueryable<KnowledgeSuggestion> StillWaiting(DealowareDbContext db, KnowledgeReader reader)
        => db.KnowledgeSuggestions.AsNoTracking().Where(s =>
            s.ParticipantId == reader.ParticipantId
            && s.Status == KnowledgeSuggestion.Waiting
            && ((s.SubjectKind == KnowledgeSubjectKind.Participant && s.SubjectId == reader.ParticipantId)
                || (s.SubjectKind == KnowledgeSubjectKind.Bot
                    && db.Bots.Any(b => b.Id == s.SubjectId && b.ParticipantId == reader.ParticipantId && b.CancelledAt == null))
                || (s.SubjectKind == KnowledgeSubjectKind.Listing
                    && db.Artifacts.Any(a => a.Id == s.SubjectId && a.DeletedAt == null && a.OwnerParticipantId == reader.Sub))));

    /// <summary>Each of <paramref name="rows"/> with the status it reads now, and whether its bot is cancelled.</summary>
    private static async Task<List<OwnSuggestion>> ReadAsync(
        DealowareDbContext db, KnowledgeReader reader, IQueryable<KnowledgeSuggestion> rows, CancellationToken cancellationToken)
    {
        var waiting = StillWaiting(db, reader);
        var read = await rows
            .Select(s => new
            {
                Row = s,
                Waits = waiting.Any(w => w.Id == s.Id),
                Cancelled = !db.Bots.Any(b => b.Id == s.BotId && b.CancelledAt == null)
            })
            .ToListAsync(cancellationToken);
        return read
            .Select(r => new OwnSuggestion(
                r.Row, r.Row.Status == KnowledgeSuggestion.Waiting && !r.Waits ? KnowledgeSuggestion.Ended : r.Row.Status, r.Cancelled))
            .ToList();
    }

    /// <summary>One of the caller's suggestions, in any status; null (404) for any other ID.</summary>
    private static async Task<OwnSuggestion?> OwnAsync(
        DealowareDbContext db, KnowledgeReader reader, Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(
                db, reader,
                db.KnowledgeSuggestions.AsNoTracking().Where(s => s.Id == id && s.ParticipantId == reader.ParticipantId),
                cancellationToken))
            .SingleOrDefault();

    private static async Task<IResult> ListAsync(
        HttpContext context,
        DealowareDbContext db,
        KnowledgeAccess access,
        AssistantSettings assistant,
        IEngineSettingRepository settings,
        CancellationToken cancellationToken)
    {
        if (await KnowledgeEndpoints.CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();

        var query = context.Request.Query;
        var faults = new List<string>();
        var status = query.TryGetValue("status", out var named) ? named.ToString() : KnowledgeSuggestion.Waiting;
        if (status is not (KnowledgeSuggestion.Waiting or AllStatuses))
            faults.Add(BadStatus);
        PageCursorPlace? place = null;
        if (query.TryGetValue("cursor", out var sent) && !string.IsNullOrWhiteSpace(sent) && !Cursors.TryDecode(sent.ToString(), out place))
            faults.Add(KnowledgeEndpoints.BadCursor);
        if (faults.Count > 0)
            return KnowledgeEndpoints.Invalid([.. faults]);

        var reader = KnowledgeReader.Of(caller);
        var rows = status == AllStatuses
            ? db.KnowledgeSuggestions.AsNoTracking().Where(s => s.ParticipantId == reader.ParticipantId)
            : StillWaiting(db, reader);
        if (place is not null)
        {
            var (at, last) = (new DateTimeOffset((long)place.Numbers[0], TimeSpan.Zero), place.Id);
            rows = rows.Where(s => s.CreatedAt < at || (s.CreatedAt == at && s.Id.CompareTo(last) < 0));
        }

        var read = await ReadAsync(
            db, reader, rows.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).Take(PerPage + 1), cancellationToken);
        var shown = read.Take(PerPage).ToList();
        return Results.Ok(new KnowledgeSuggestionListResponse
        {
            PrivateAdditionsWait = await assistant.PrivateAdditionsWaitAsync(settings, cancellationToken),
            Suggestions = shown
                .Where(s => access.MayOwn(reader, s.Row.Audience, FieldAction.List) && access.MayOwn(reader, s.Row.Audience, FieldAction.Read))
                .Select(s => s.Answer)
                .ToList(),
            NextCursor = read.Count > PerPage
                ? Cursors.Encode(SuggestionsLetter, [(ulong)shown[^1].Row.CreatedAt.UtcTicks], shown[^1].Row.Id)
                : null
        });
    }

    private static async Task<IResult> GetAsync(
        HttpContext context, Guid id, DealowareDbContext db, KnowledgeAccess access, CancellationToken cancellationToken)
    {
        if (await KnowledgeEndpoints.CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var reader = KnowledgeReader.Of(caller);
        return await OwnAsync(db, reader, id, cancellationToken) is { } own && access.MayOwn(reader, own.Row.Audience, FieldAction.Read)
            ? Results.Ok(own.Answer)
            : Results.NotFound();
    }

    /// <summary>
    /// The checks, in 3.4's order: sign-in (401); the suggestion the caller's, and the rulebook's
    /// Write and Read (404); its status (409, or 200 for a repeat); the new body and a public
    /// file's checks (409), with no transaction open. Then one transaction: the row from
    /// <c>waiting</c> to <c>approved</c> if it still waits (409), the size (409), the file if its version is
    /// still the one read, its revision, the trim. A file another write changed first rolls it all
    /// back: the engine's own 409 (<see cref="EngineWriteConflictMiddleware"/>), and the
    /// suggestion waits on.
    /// </summary>
    private static async Task<IResult> ApproveAsync(
        HttpContext context, Guid id, [AsParameters] ApprovalServices services, CancellationToken cancellationToken)
    {
        if (await KnowledgeEndpoints.CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var (db, access) = (services.Db, services.Access);
        var reader = KnowledgeReader.Of(caller);
        if (await OwnAsync(db, reader, id, cancellationToken) is not { } own
            || !access.MayOwn(reader, own.Row.Audience, FieldAction.Write)
            || !access.MayOwn(reader, own.Row.Audience, FieldAction.Read))
            return Results.NotFound();

        var row = own.Row;
        var (via, fullBot) = WaitingAcceptEndpoints.DecidedBy(caller);
        var logger = services.Loggers.CreateLogger(KnowledgeEndpoints.LogCategory);
        if (own.Status == KnowledgeSuggestion.Approved)
            return await ApprovedBeforeAsync(access, reader, own, cancellationToken);
        if (own.Status != KnowledgeSuggestion.Waiting
            || await access.OwnSubjectAsync(reader, row.SubjectKind, row.SubjectId, cancellationToken) is not { } subject)
            return Refused(logger, row, via, NoLongerWaiting);

        var read = await access.OwnFileAsync(reader, subject, row.Audience, cancellationToken);
        if (read is not null && !access.May(FieldPrincipal.User(reader.Sub), read))
            return Results.NotFound();

        // The size is refused in the transaction, after the status there; no check reads a text past it.
        var body = KnowledgeSuggestion.JoinTo(read?.File.Body ?? string.Empty, row.Lines);
        if (await services.Checks.RefusalAsync(body, row.Audience, cancellationToken) is { } refusal && refusal != KnowledgeText.TooLong)
            return Refused(logger, row, via, refusal);

        var now = StrategyRules.ToStoredInstant(services.Clock.GetUtcNow());
        var change = new KnowledgeChange(
            reader.ParticipantId, subject.Kind, subject.Id, row.Audience, body, read?.File.Version ?? 0, now);
        KnowledgeFile? written = null;
        var tooLong = false;
        await services.UnitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await DecideAsync(StillWaiting(db, reader), row.Id, KnowledgeSuggestion.Approved, via, fullBot, now, ct) != 1)
                    return false;
                tooLong = body.Length > KnowledgeText.MaxLength;
                if (tooLong)
                    return false;
                written = await services.Files.WriteAsync(
                    change, file => KnowledgeRevision.FromSuggestion(file.Id, file.Version, file.Body, via, row.BotId, row.Id, now), ct);
                return true;
            },
            cancellationToken);
        if (tooLong)
            return Refused(logger, row, via, FileTooLong);

        var after = await OwnAsync(db, reader, id, cancellationToken);
        if (written is null)
        {
            // It was decided, or ended, since it was read. Another approval of it is this one's repeat.
            return after?.Status == KnowledgeSuggestion.Approved
                ? await ApprovedBeforeAsync(access, reader, after, cancellationToken)
                : Refused(logger, row, via, NoLongerWaiting);
        }

        logger.LogInformation(
            "Knowledge suggestion approved: {Subject} {Audience}, version {Version}, {Size} characters, by {Via}",
            row.SubjectKind, row.Audience, written.Version, written.Body.Length, via);
        return Results.Ok(new KnowledgeApprovalResponse
        {
            Suggestion = after!.Answer,
            File = KnowledgeFileResponse.Of(subject.Kind, subject.Id, row.Audience, written)
        });
    }

    /// <summary>A repeated approval: 200, nothing changed, with the file as it is now if the caller still reaches it.</summary>
    private static async Task<IResult> ApprovedBeforeAsync(
        KnowledgeAccess access, KnowledgeReader reader, OwnSuggestion own, CancellationToken cancellationToken)
    {
        var row = own.Row;
        KnowledgeFileResponse? file = null;
        if (await access.OwnSubjectAsync(reader, row.SubjectKind, row.SubjectId, cancellationToken) is { } subject
            && await access.OwnFileAsync(reader, subject, row.Audience, cancellationToken) is { } read
            && access.May(FieldPrincipal.User(reader.Sub), read))
        {
            file = KnowledgeFileResponse.Of(subject.Kind, subject.Id, row.Audience, read.File);
        }

        return Results.Ok(new KnowledgeApprovalResponse { Suggestion = own.Answer, File = file });
    }

    /// <summary>
    /// The suggestion the caller's (404); approved or added (409); then the row from <c>waiting</c>
    /// to <c>rejected</c>, if it is still stored as waiting: an ended one can be rejected too. A
    /// repeat changes nothing and is 200.
    /// </summary>
    private static async Task<IResult> RejectAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        KnowledgeAccess access,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        if (await KnowledgeEndpoints.CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var reader = KnowledgeReader.Of(caller);
        if (await OwnAsync(db, reader, id, cancellationToken) is not { } own || !access.MayOwn(reader, own.Row.Audience, FieldAction.Read))
            return Results.NotFound();

        var (via, fullBot) = WaitingAcceptEndpoints.DecidedBy(caller);
        var logger = loggers.CreateLogger(KnowledgeEndpoints.LogCategory);
        if (own.Status is KnowledgeSuggestion.Waiting or KnowledgeSuggestion.Ended)
        {
            var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
            var rejected = await unitOfWork.ExecuteAsync(
                async ct => await DecideAsync(
                    db.KnowledgeSuggestions.Where(s => s.Status == KnowledgeSuggestion.Waiting),
                    id, KnowledgeSuggestion.Rejected, via, fullBot, now, ct) == 1,
                cancellationToken);
            if (rejected)
            {
                logger.LogInformation(
                    "Knowledge suggestion rejected: {Subject} {Audience}, by {Via}", own.Row.SubjectKind, own.Row.Audience, via);
            }

            own = (await OwnAsync(db, reader, id, cancellationToken))!;
        }

        return own.Status == KnowledgeSuggestion.Rejected
            ? Results.Ok(new KnowledgeRejectionResponse { Suggestion = own.Answer })
            : Refused(logger, own.Row, via, NoLongerWaiting);
    }

    /// <summary>The conditional update of a decision: the row, if it is still one of <paramref name="undecided"/>.</summary>
    private static Task<int> DecideAsync(
        IQueryable<KnowledgeSuggestion> undecided, Guid id, string status, string via, Guid? fullBot, DateTimeOffset now, CancellationToken cancellationToken)
        => undecided
            .Where(s => s.Id == id)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(s => s.Status, status)
                    .SetProperty(s => s.DecidedAt, now)
                    .SetProperty(s => s.DecidedVia, via)
                    .SetProperty(s => s.DecidedByBotId, fullBot)
                    .SetProperty(s => s.Version, s => s.Version + 1),
                cancellationToken);

    /// <summary>409: nothing was written. A registered check's sentence is not logged: it may quote the text.</summary>
    private static IResult Refused(ILogger logger, KnowledgeSuggestion row, string via, string reason)
    {
        logger.LogInformation(
            "Knowledge suggestion's decision refused: {Subject} {Audience}, by {Via}: {Reason}",
            row.SubjectKind, row.Audience, via,
            reason is NoLongerWaiting or FileTooLong || KnowledgeText.IsOwnRefusal(reason) ? reason : "a registered check of public text");
        return Results.Conflict(new { error = reason });
    }
}
