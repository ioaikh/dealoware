using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Knowledge;
using Dealoware.Application.Knowledge;
using Dealoware.Application.Paging;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T47 (E9.1, E9.3, E9.5, KNO-5, task document 2.3, 2.4, 3.1 to 3.4): the owner's calls on their
/// knowledge files, and the reads of the public files others may see.
/// <list type="bullet">
/// <item><c>GET /knowledge/files</c>: the caller's written files they can reach now, no bodies.</item>
/// <item><c>GET</c> and <c>PUT /knowledge/{subject}/{audience}</c>, and <c>GET …/history</c>:
/// <c>{subject}</c> is <c>participant</c>, <c>bots/{botId}</c> or <c>artifacts/{artifactId}</c>.</item>
/// <item><c>GET /artifacts/{id}/knowledge</c>: a listing's public file, for its owner and for
/// whoever search shows the listing to.</item>
/// <item><c>GET /negotiations/{id}/knowledge</c>: for a party, the listing's public file, and the
/// other side's while the negotiation is Open or Paused.</item>
/// </list>
/// Which file a caller reaches is <see cref="KnowledgeAccess"/>'s to say, and the rulebook judges
/// each body again by the owner on its row; either refusal is 404 with no body. No route is marked
/// for the assistant doorway, so T20's gate refuses an assistant key (403). No body is logged. The
/// owner's decisions on what their assistant suggested are <see cref="KnowledgeSuggestionEndpoints"/>'s.
/// </summary>
public static class KnowledgeEndpoints
{
    public const string BodyMustBeText = "body must be text.";

    public const string VersionMustBeWhole = "version must be a whole number from 0 to 4,294,967,295: the version you read.";

    public const string BadCursor = "cursor is not valid.";

    /// <summary>2.4: a rewrite of a file that changed since the version it names was read.</summary>
    public const string FileChanged = "This file has changed since you read it. Read it again.";

    public const int FilesPerPage = 100;

    public const int RevisionsPerPage = 20;

    /// <summary>The category of the log lines of an owner's writes (4.5).</summary>
    public const string LogCategory = "Dealoware.Api.Knowledge";

    private const char FilesLetter = 'f';

    private const char HistoryLetter = 'h';

    /// <summary>
    /// The cursors of the two lists: the files' holds when a file was first written and its ID, the
    /// history's the last version shown and the file's ID, so it is good for that file alone.
    /// </summary>
    private static readonly PageCursor Cursors = new(new Dictionary<char, IReadOnlyList<ulong>>
    {
        [FilesLetter] = [(ulong)DateTimeOffset.MaxValue.UtcTicks],
        [HistoryLetter] = [uint.MaxValue]
    });

    public static void MapKnowledgeEndpoints(this WebApplication app)
    {
        var knowledge = app.MapGroup("/knowledge");

        knowledge.MapGet("/files", ListFilesAsync)
            .WithName("ListKnowledgeFiles")
            .Produces<KnowledgeFileListResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        MapSubject(knowledge, "/participant", KnowledgeSubjectKind.Participant, "Participant", hasId: false);
        MapSubject(knowledge, "/bots/{id:guid}", KnowledgeSubjectKind.Bot, "Bot", hasId: true);
        MapSubject(knowledge, "/artifacts/{id:guid}", KnowledgeSubjectKind.Listing, "Listing", hasId: true);

        app.MapGet("/artifacts/{id:guid}/knowledge", GetOfListingAsync)
            .WithName("GetListingPublicKnowledge")
            .Produces<PublicKnowledgeResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        app.MapGet("/negotiations/{id:guid}/knowledge", GetOfNegotiationAsync)
            .WithName("GetNegotiationKnowledge")
            .Produces<NegotiationKnowledgeResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// The three routes of one kind of subject. <c>{audience}</c> has no constraint: an unknown one
    /// is 404 after the sign-in and the gate, as 3.4 orders them. The participant's own files have no
    /// ID in the path, so none is bound: a query's would be.
    /// </summary>
    private static void MapSubject(RouteGroupBuilder group, string subject, string kind, string name, bool hasId)
    {
        var file = subject + "/{audience}";
        Delegate get = hasId
            ? (HttpContext context, Guid id, string audience, KnowledgeAccess access, CancellationToken ct)
                => GetFileAsync(context, kind, id, audience, access, ct)
            : (HttpContext context, string audience, KnowledgeAccess access, CancellationToken ct)
                => GetFileAsync(context, kind, null, audience, access, ct);
        group.MapGet(file, get)
            .WithName($"Get{name}Knowledge")
            .Produces<KnowledgeFileResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        Delegate put = hasId
            ? (HttpContext context, Guid id, string audience, [AsParameters] RewriteServices services, CancellationToken ct)
                => PutFileAsync(context, kind, id, audience, services, ct)
            : (HttpContext context, string audience, [AsParameters] RewriteServices services, CancellationToken ct)
                => PutFileAsync(context, kind, null, audience, services, ct);
        group.MapPut(file, put)
            .WithName($"Put{name}Knowledge")
            .Accepts<KnowledgeWriteRequest>("application/json")
            .Produces<KnowledgeFileResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        Delegate history = hasId
            ? (HttpContext context, Guid id, string audience, KnowledgeAccess access, KnowledgeRepository files, CancellationToken ct)
                => GetHistoryAsync(context, kind, id, audience, access, files, ct)
            : (HttpContext context, string audience, KnowledgeAccess access, KnowledgeRepository files, CancellationToken ct)
                => GetHistoryAsync(context, kind, null, audience, access, files, ct);
        group.MapGet(file + "/history", history)
            .WithName($"Get{name}KnowledgeHistory")
            .Produces<KnowledgeHistoryResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>What a rewrite needs.</summary>
    private sealed record RewriteServices(
        KnowledgeAccess Access,
        KnowledgeRepository Files,
        PublicKnowledgeChecks Checks,
        IEngineUnitOfWork UnitOfWork,
        TimeProvider Clock,
        ILoggerFactory Loggers);

    private static async Task<IResult> ListFilesAsync(HttpContext context, KnowledgeAccess access, CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        if (!TryReadCursor(context.Request, FilesLetter, out var place))
            return Invalid(BadCursor);

        var reader = KnowledgeReader.Of(caller);
        PartyListPlace? after = place is null ? null : new PartyListPlace(new DateTimeOffset((long)place.Numbers[0], TimeSpan.Zero), place.Id);
        var rows = await access.OwnFilesAsync(reader, FilesPerPage + 1, after, cancellationToken);
        var shown = rows.Take(FilesPerPage).ToList();
        return Results.Ok(new KnowledgeFileListResponse
        {
            Files = shown
                .Where(f => access.MayOwn(reader, f.Audience, FieldAction.List))
                .Select(f => new KnowledgeFileEntryResponse
                {
                    Subject = KnowledgeSubjectResponse.Of(f.SubjectKind, f.SubjectId),
                    Audience = f.Audience,
                    Version = f.Version,
                    Size = f.Size,
                    UpdatedAt = f.UpdatedAt,
                    Cancelled = f.Cancelled ? true : null
                })
                .ToList(),
            NextCursor = rows.Count > FilesPerPage
                ? Cursors.Encode(FilesLetter, [(ulong)shown[^1].CreatedAt.UtcTicks], shown[^1].Id)
                : null
        });
    }

    private static async Task<IResult> GetFileAsync(
        HttpContext context, string kind, Guid? id, string audience, KnowledgeAccess access, CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var reader = KnowledgeReader.Of(caller);
        if (!KnowledgeAudience.IsKnown(audience)
            || await access.OwnSubjectAsync(reader, kind, id ?? reader.ParticipantId, cancellationToken) is not { } subject)
            return Results.NotFound();

        return AnswerOwn(access, reader, subject, audience, await access.OwnFileAsync(reader, subject, audience, cancellationToken));
    }

    /// <summary>
    /// The answer of one of the caller's own files. The rulebook judges the text by the owner on its
    /// row: a row of somebody else's, taken for the caller's by mistake, is 404 when it is private.
    /// </summary>
    internal static IResult AnswerOwn(KnowledgeAccess access, KnowledgeReader reader, OwnKnowledgeSubject subject, string audience, KnowledgeRead? read)
    {
        var may = read is null
            ? access.MayOwn(reader, audience, FieldAction.Read)
            : access.May(FieldPrincipal.User(reader.Sub), read);
        return may
            ? Results.Ok(KnowledgeFileResponse.Of(subject.Kind, subject.Id, audience, read?.File))
            : Results.NotFound();
    }

    /// <summary>
    /// The checks, in 3.4's order: sign-in (401); the audience (404); the two members (400, every
    /// fault listed); the subject's owner and the rulebook's Write and Read (404); the engine's own
    /// checks of the text (400); for a public one the version (409) and then the registered checks
    /// (400), with no transaction open: one may ask an outside service, and none is asked about a
    /// rewrite that is refused anyway (T61's task document 2.4). Then one transaction: the file
    /// written if its version is still the one named, its revision, the trim; otherwise 409 with the
    /// version stored, and nothing written.
    /// </summary>
    private static async Task<IResult> PutFileAsync(
        HttpContext context,
        string kind,
        Guid? id,
        string audience,
        RewriteServices services,
        CancellationToken cancellationToken)
    {
        var access = services.Access;
        var logger = services.Loggers.CreateLogger(LogCategory);
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        if (!KnowledgeAudience.IsKnown(audience))
            return Results.NotFound();

        var sent = await ReadWriteAsync(context.Request, cancellationToken);
        if (sent.Faults.Count > 0)
            return Invalid([.. sent.Faults]);

        var reader = KnowledgeReader.Of(caller);
        if (await access.OwnSubjectAsync(reader, kind, id ?? reader.ParticipantId, cancellationToken) is not { } subject
            || !access.MayOwn(reader, audience, FieldAction.Write)
            // The answer is the file as written, so it is asked before anything is.
            || !access.MayOwn(reader, audience, FieldAction.Read))
            return Results.NotFound();

        Task<uint> StoredVersionAsync()
            => services.Files.VersionAsync(reader.ParticipantId, subject.Kind, subject.Id, audience, cancellationToken);
        static IResult Changed(uint stored) => Results.Conflict(new { error = FileChanged, version = stored });

        // Text that cannot be read as text (half of a surrogate pair) never became a string.
        var refusal = sent.Body is null ? KnowledgeText.NotValidText : KnowledgeText.Refusal(sent.Body, audience);
        if (refusal is null && audience == KnowledgeAudience.Public)
        {
            var stored = await StoredVersionAsync();
            if (stored != sent.Version)
                return Changed(stored);
            refusal = (await services.Checks.CheckAsync(sent.Body!, cancellationToken)).Reason;
        }

        var (via, fullBot) = WaitingAcceptEndpoints.DecidedBy(caller);
        if (refusal is not null)
        {
            // A registered check's sentence is not logged: it may quote the text.
            logger.LogInformation(
                "Knowledge rewrite refused: {Subject} {Audience}, by {Via}: {Reason}",
                kind, audience, via, KnowledgeText.IsOwnRefusal(refusal) ? refusal : "a registered check of public text");
            return Invalid(refusal);
        }

        var now = StrategyRules.ToStoredInstant(services.Clock.GetUtcNow());
        var change = new KnowledgeChange(reader.ParticipantId, subject.Kind, subject.Id, audience, sent.Body!, sent.Version, now);
        KnowledgeFile? written = null;
        try
        {
            await services.UnitOfWork.ExecuteAsync(
                async ct =>
                {
                    written = await services.Files.WriteAsync(
                        change, file => KnowledgeRevision.ByOwner(file.Id, file.Version, file.Body, via, fullBot, now), ct);
                    return true;
                },
                cancellationToken);
        }
        catch (KnowledgeFileChangedException)
        {
            return Changed(await StoredVersionAsync());
        }

        logger.LogInformation(
            "Knowledge rewritten: {Subject} {Audience}, version {Version}, {Size} characters, by {Via}",
            kind, audience, written!.Version, written.Body.Length, via);
        return Results.Ok(KnowledgeFileResponse.Of(subject.Kind, subject.Id, audience, written));
    }

    private static async Task<IResult> GetHistoryAsync(
        HttpContext context, string kind, Guid? id, string audience, KnowledgeAccess access, KnowledgeRepository files, CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        if (!KnowledgeAudience.IsKnown(audience))
            return Results.NotFound();
        if (!TryReadCursor(context.Request, HistoryLetter, out var place))
            return Invalid(BadCursor);

        var reader = KnowledgeReader.Of(caller);
        if (await access.OwnSubjectAsync(reader, kind, id ?? reader.ParticipantId, cancellationToken) is not { } subject)
            return Results.NotFound();
        var read = await access.OwnFileAsync(reader, subject, audience, cancellationToken);
        if (!(read is null ? access.MayOwn(reader, audience, FieldAction.Read) : access.May(FieldPrincipal.User(reader.Sub), read)))
            return Results.NotFound();
        // A cursor names its file: one of another file, or of a file never written, is none of this route's.
        if (place is not null && place.Id != read?.File.Id)
            return Invalid(BadCursor);
        if (read is null)
            return Results.Ok(new KnowledgeHistoryResponse());

        var rows = await files.HistoryAsync(read.File.Id, (uint?)place?.Numbers[0], RevisionsPerPage + 1, cancellationToken);
        var shown = rows.Take(RevisionsPerPage).ToList();
        return Results.Ok(new KnowledgeHistoryResponse
        {
            Revisions = shown.Select(KnowledgeRevisionResponse.Of).ToList(),
            NextCursor = rows.Count > RevisionsPerPage
                ? Cursors.Encode(HistoryLetter, [shown[^1].Version], read.File.Id)
                : null
        });
    }

    private static async Task<IResult> GetOfListingAsync(HttpContext context, Guid id, KnowledgeAccess access, CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var reader = KnowledgeReader.Of(caller);
        if (await access.ListingAsync(reader, id, cancellationToken) is not { } listing || !MayRead(access, reader, listing.Read))
            return Results.NotFound();

        return Results.Ok(AnswerListing(listing));
    }

    /// <summary>A party's read; the end time is applied first, as on every read of a negotiation (T16).</summary>
    private static async Task<IResult> GetOfNegotiationAsync(
        HttpContext context,
        Guid id,
        KnowledgeAccess access,
        INegotiationRepository negotiations,
        DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var negotiation = await negotiations.GetByIdForPartyAsync(id, caller.Sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();
        negotiation = await ExpiryOnRead.ApplyOnReadAsync(
            negotiation, db, ct => negotiations.GetByIdForPartyAsync(id, caller.Sub, ct), cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        var reader = KnowledgeReader.Of(caller);
        var known = await access.InNegotiationAsync(reader, negotiation, cancellationToken);
        if (!known.OtherBots.Append(known.OtherParty).Append(known.Listing?.Read).All(read => MayRead(access, reader, read)))
            return Results.NotFound();

        return Results.Ok(new NegotiationKnowledgeResponse
        {
            Listing = known.Listing is { } listing ? AnswerListing(listing) : null,
            OtherParty = known.OtherParty is { } other ? new PublicKnowledgeResponse { Body = other.File.Body } : null,
            OtherBots = known.OtherBots.Select(b => new PublicKnowledgeResponse { Body = b.File.Body }).ToList()
        });
    }

    /// <summary>The text, and its version for its owner alone, so nobody else can watch how often it changes.</summary>
    private static PublicKnowledgeResponse AnswerListing(ListingKnowledge listing)
        => new()
        {
            Body = listing.Read?.File.Body ?? string.Empty,
            Version = listing.Own ? listing.Read?.File.Version ?? 0 : null
        };

    /// <summary>The rulebook on a file somebody may be shown; a file never written has nothing to judge.</summary>
    private static bool MayRead(KnowledgeAccess access, KnowledgeReader reader, KnowledgeRead? read)
        => read is null || access.May(FieldPrincipal.User(reader.Sub), read);

    internal static async Task<CheckedCaller?> CallerAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        return caller is null || string.IsNullOrWhiteSpace(caller.Sub) ? null : caller;
    }

    /// <summary>The cursor of the query, null when none is sent; false when it is not one of this list's.</summary>
    private static bool TryReadCursor(HttpRequest request, char order, out PageCursorPlace? place)
    {
        place = null;
        if (!request.Query.TryGetValue("cursor", out var sent) || string.IsNullOrWhiteSpace(sent))
            return true;
        return Cursors.TryDecode(sent.ToString(), out place) && place!.Order == order;
    }

    /// <summary>A rewrite as sent; <see cref="Body"/> is null for a text that cannot be read as text.</summary>
    private sealed record SentWrite(string? Body, uint Version, IReadOnlyList<string> Faults);

    /// <summary>
    /// Reads the two members by hand, so a value of the wrong kind is refused with the member's own
    /// sentence. Names are matched without regard to case and the last of two wins, as the engine's
    /// other bodies are read; what is not a JSON object has neither member.
    /// </summary>
    private static async Task<SentWrite> ReadWriteAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        JsonElement body = default, version = default;
        try
        {
            using var sent = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken);
            if (sent.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var member in sent.RootElement.EnumerateObject())
                {
                    if (IsNamed(member, "body"))
                        body = member.Value.Clone();
                    else if (IsNamed(member, "version"))
                        version = member.Value.Clone();
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: neither member was sent.
        }

        var faults = new List<string>();
        string? text = null;
        if (body.ValueKind != JsonValueKind.String)
        {
            faults.Add(BodyMustBeText);
        }
        else
        {
            try
            {
                text = body.GetString();
            }
            catch (InvalidOperationException)
            {
                // Half of a surrogate pair, or bytes that are not UTF-8: refused as text (3.3).
            }
        }

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetUInt32(out var read))
        {
            faults.Add(VersionMustBeWhole);
            read = 0;
        }

        return new SentWrite(text, read, faults);
    }

    private static bool IsNamed(JsonProperty member, string name)
    {
        try
        {
            return string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            // A name that cannot be read as text names no member.
            return false;
        }
    }

    internal static IResult Invalid(params string[] errors)
        => Results.ValidationProblem(new Dictionary<string, string[]> { ["errors"] = errors });
}
