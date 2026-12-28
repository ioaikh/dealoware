using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Prohibited;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T23e (A5, E1.6, task document 3.2, 3.11): the operator's API for the prohibited list, under
/// <see cref="BasePath"/>: list, read, add, change (the members named) and the console's two-step
/// delete, for a category and for a word alike. Behind the signed-in Core owner's session and, as
/// every POST, PATCH and DELETE under /admin, the Origin gate and the anti-forgery token of
/// <see cref="AdminSessionMiddleware"/>. The page is <see cref="AdminProhibitedListPage"/>.
/// <para>
/// Built as the platform defaults' API (<see cref="AdminPlatformDefaultsEndpoints"/>): the read gives
/// the row's edit token as <c>ETag</c>; a change needs it in <c>If-Match</c> (428 without, 409 when
/// stale); an intent hands out a confirm token good for five minutes, once, in that session, for
/// that row as the intent saw it, and the <c>DELETE</c> carries it in
/// <see cref="AdminDeleteEndpoints.ConfirmTokenHeader"/>. The delete is soft, so a starting word the
/// operator deleted stays deleted. A broken rule (<see cref="ProhibitedListRules"/>) is a 400 with
/// the member named, or a 409 with a sentence where it is about no member: a full list, a category
/// that still has words, one the photo check uses.
/// </para>
/// <para>
/// Every write runs in <see cref="IAdminAuditUnitOfWork"/>'s transaction, first holds one fixed row
/// of the list, so that writes queue, and then checks the rules over the live rows: two adds at once
/// cannot pass the limit, and no word lands in a category that is being deleted. Each writes one
/// audit row in that transaction, record type <see cref="AuditEntityType"/>, with the row before and
/// after. The next create or edit of a listing reads the list from the database, so a change counts
/// from there on, and touches no listing here.
/// </para>
/// </summary>
public static partial class AdminProhibitedListEndpoints
{
    private const string ApiPrefix = "/admin/api";

    public const string BasePath = ApiPrefix + "/prohibited-list";

    /// <summary>The audit rows' record type, as the audit viewer offers it.</summary>
    public const string AuditEntityType = "ProhibitedEntry";

    /// <summary>The confirm token's entity type (at most 32 characters, as the token's column holds).</summary>
    public const string DeleteType = "prohibited-list";

    private static readonly FieldResourceContext Console = FieldResourceContext.ForSelfProfile(string.Empty);

    public static void MapAdminProhibitedList(this WebApplication app)
    {
        // Grouped on the API's prefix, so the list's and the add's pattern is BasePath itself, with no "/" after it.
        var api = app.MapGroup(ApiPrefix)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        const string own = "/prohibited-list";

        api.MapGet(own, ListAsync).WithName("AdminListProhibitedEntries");
        api.MapGet(own + "/{id:guid}", GetAsync).WithName("AdminGetProhibitedEntry");
        api.MapPost(own, AddAsync).WithName("AdminAddProhibitedEntry");
        api.MapPatch(own + "/{id:guid}", PatchAsync).WithName("AdminPatchProhibitedEntry");
        api.MapPost(own + "/{id:guid}/delete-intent", IntentAsync).WithName("AdminDeleteIntentProhibitedEntry");
        api.MapDelete(own + "/{id:guid}", DeleteAsync).WithName("AdminDeleteProhibitedEntry");
    }

    // ---- Reads -----------------------------------------------------------------------------------

    private static async Task<IResult> ListAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryReader(context, fieldPolicy, FieldAction.List, out var principal, out var deny))
            return deny!;

        var live = await LiveAsync(db, cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["total"] = live.Count,
            ["items"] = InOrder(live).Select(e => Project(e, CategoryOf(e, live), fieldPolicy, principal)).ToList()
        });
    }

    private static async Task<IResult> GetAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryReader(context, fieldPolicy, FieldAction.Read, out var principal, out var deny))
            return deny!;

        context.Response.Headers.CacheControl = "no-store";
        return AdminReadEndpoints.DetailResult(context, await ReadAsync(db, fieldPolicy, principal, id, cancellationToken));
    }

    /// <summary>Every row not deleted: at most <see cref="ProhibitedListRules.MaxLive"/> short rows.</summary>
    internal static Task<List<ProhibitedEntry>> LiveAsync(DealowareDbContext db, CancellationToken cancellationToken)
        => db.ProhibitedEntries.AsNoTracking().Where(e => e.DeletedAt == null).ToListAsync(cancellationToken);

    /// <summary>The categories in the order they were made (the starting ones as approved), each followed by its words by the alphabet; then the words without a category.</summary>
    internal static IEnumerable<ProhibitedEntry> InOrder(IReadOnlyCollection<ProhibitedEntry> live)
        => Categories(live).SelectMany(c => WordsIn(live, c.Id).Prepend(c)).Concat(WordsIn(live, categoryId: null));

    internal static IEnumerable<ProhibitedEntry> Categories(IEnumerable<ProhibitedEntry> live)
        => live.Where(e => e.Kind == ProhibitedEntry.KindCategory).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id);

    internal static IEnumerable<ProhibitedEntry> WordsIn(IEnumerable<ProhibitedEntry> live, Guid? categoryId)
        => live.Where(e => e.Kind == ProhibitedEntry.KindTerm && e.CategoryId == categoryId).OrderBy(e => e.Normalized, StringComparer.Ordinal);

    private static ProhibitedEntry? CategoryOf(ProhibitedEntry entry, IEnumerable<ProhibitedEntry> live)
        => entry.CategoryId is { } id ? live.FirstOrDefault(e => e.Id == id) : null;

    private static async Task<AdminReadEndpoints.Detail?> ReadAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        Guid id,
        CancellationToken cancellationToken)
    {
        var row = await db.ProhibitedEntries.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, cancellationToken);
        if (row is null)
            return null;
        var category = row.CategoryId is { } categoryId
            ? await db.ProhibitedEntries.AsNoTracking().FirstOrDefaultAsync(e => e.Id == categoryId, cancellationToken)
            : null;
        return new AdminReadEndpoints.Detail(
            Project(row, category, fieldPolicy, principal),
            AdminReadProjection.CanReadEditToken(fieldPolicy, principal) ? AdminEditToken.For(row) : null);
    }

    /// <summary>
    /// A row as the operator reads it. <c>outcome</c> is its own, null on a word that takes its
    /// category's; <c>effectiveOutcome</c> is what a match does; <c>photoCheck</c> says that the photo
    /// check uses the category, so that it cannot be deleted. The caller has asked the field policy
    /// for <c>ProhibitedEntry</c>.
    /// </summary>
    private static Dictionary<string, object?> Project(ProhibitedEntry row, ProhibitedEntry? category, IFieldPolicy fieldPolicy, FieldPrincipal principal)
    {
        var dto = new Dictionary<string, object?>
        {
            ["id"] = row.Id,
            ["kind"] = row.Kind,
            ["text"] = row.Text,
            ["categoryId"] = row.CategoryId,
            ["outcome"] = row.Outcome,
            ["effectiveOutcome"] = EffectiveOutcome(row, category),
            ["photoCheck"] = ProhibitedListStart.PhotoCheckCategories.Contains(row.Id)
        };
        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.EntityVersion, FieldAction.Read, Console))
            dto["version"] = row.Version;
        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.EntityCreatedAt, FieldAction.Read, Console))
        {
            dto["createdAt"] = row.CreatedAt;
            dto["updatedAt"] = row.UpdatedAt;
        }

        return dto;
    }

    internal static string EffectiveOutcome(ProhibitedEntry row, ProhibitedEntry? category)
        => row.Kind == ProhibitedEntry.KindCategory ? row.Outcome! : ProhibitedListRules.OutcomeOf(row, category);

    // ---- The body --------------------------------------------------------------------------------

    /// <summary>The members a body sent, each with whether it was sent.</summary>
    private sealed class Body
    {
        public bool HasKind { get; set; }
        public string? Kind { get; set; }
        public bool HasText { get; set; }
        public string? Text { get; set; }
        public bool HasCategoryId { get; set; }
        public Guid? CategoryId { get; set; }

        /// <summary>A category sent as something that names no row.</summary>
        public bool CategoryUnreadable { get; set; }
        public bool HasOutcome { get; set; }
        public string? Outcome { get; set; }

        public bool NamesAny => HasKind || HasText || HasCategoryId || HasOutcome;
    }

    /// <summary>The body, or null for the generic 400: no object, a member no rule names or named twice, a value that is neither text nor null.</summary>
    private static Body? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var body = new Body();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name) || property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return null;
            var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            switch (property.Name)
            {
                case "kind":
                    (body.HasKind, body.Kind) = (true, text);
                    break;
                case "text":
                    (body.HasText, body.Text) = (true, text);
                    break;
                case "categoryId":
                    var isId = Guid.TryParse(text, out var category);
                    (body.HasCategoryId, body.CategoryId, body.CategoryUnreadable) = (true, isId ? category : null, text is not null && !isId);
                    break;
                case "outcome":
                    (body.HasOutcome, body.Outcome) = (true, text);
                    break;
                default:
                    return null;
            }
        }

        return body;
    }

    /// <summary>What is wrong with the values by themselves, before the list is looked at; null when nothing is.</summary>
    private static IResult? ShapeRefusal(Body body, string? kind, string? text, Guid? categoryId, string? outcome)
    {
        if (body.CategoryUnreadable)
            return Refused(ProhibitedListProblem.UnknownCategory);
        // A control character shows as nothing, and PostgreSQL stores no NUL.
        if (text is not null && text.Trim().Any(char.IsControl))
            return AdminDeny.ValidationResult(new Dictionary<string, string> { ["text"] = AdminProhibitedListCopy.TextUnreadable });
        return ProhibitedListRules.ShapeProblem(kind, text, categoryId, outcome) is { } problem ? Refused(problem) : null;
    }

    // ---- Add -------------------------------------------------------------------------------------

    private static async Task<IResult> AddAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryWriter(context, fieldPolicy, needsToken: false, out var writer, out var deny))
            return deny!;
        using var document = await AdminEditEndpoints.ReadBodyAsync(context.Request, cancellationToken);
        if (document is null || Parse(document.RootElement) is not { } body)
            return AdminDeny.BadRequestResult();
        if (ShapeRefusal(body, body.Kind, body.Text, body.CategoryId, body.Outcome) is { } refused)
            return refused;

        var now = AdminEditEndpoints.EditTime(clock);
        var row = body.Kind == ProhibitedEntry.KindCategory
            ? ProhibitedEntry.Category(body.Text!, body.Outcome!, now)
            : ProhibitedEntry.Term(body.Text!, body.CategoryId, body.Outcome, now);
        var audit = recorder.Entity(
            AdminAuditActions.EntityCreate, writer.Email, ClientIp(context), AuditEntityType, row.Id,
            beforeSnapshot: null, Snapshot(fieldPolicy, writer.Principal, row), correlationId: null, now);

        db.ProhibitedEntries.Add(row);
        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    await HoldListAsync(db, ct);
                    Check(ProhibitedListRules.ProblemOfAdd(await LiveAsync(db, ct), row.Kind, row.Text, row.CategoryId, row.Outcome));
                },
                [audit],
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        var detail = (await ReadAsync(db, fieldPolicy, writer.Principal, row.Id, cancellationToken))!;
        if (detail.EditToken is not null)
            context.Response.Headers.ETag = AdminEditToken.ToHeader(detail.EditToken);
        context.Response.Headers.Location = BasePath + "/" + row.Id.ToString("D");
        return Results.Json(detail.Dto, statusCode: StatusCodes.Status201Created);
    }

    // ---- Change ----------------------------------------------------------------------------------

    private static async Task<IResult> PatchAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryWriter(context, fieldPolicy, needsToken: true, out var writer, out var deny))
            return deny!;
        using var document = await AdminEditEndpoints.ReadBodyAsync(context.Request, cancellationToken);
        if (document is null || Parse(document.RootElement) is not { } body)
            return AdminDeny.BadRequestResult();
        if (!body.NamesAny)
            return AdminEditEndpoints.NoChanges(db);
        if (body.HasKind)
            return AdminDeny.ValidationResult(new Dictionary<string, string> { ["kind"] = AdminProhibitedListCopy.KindFixed });

        var row = await db.ProhibitedEntries.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, cancellationToken);
        if (row is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(writer.IfMatch, AdminEditToken.For(row)))
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ConflictResult();
        }

        var text = body.HasText ? body.Text : row.Text;
        var categoryId = body.HasCategoryId ? body.CategoryId : row.CategoryId;
        var outcome = body.HasOutcome ? body.Outcome : row.Outcome;
        if (ShapeRefusal(body, row.Kind, text, categoryId, outcome) is { } refused)
        {
            db.ChangeTracker.Clear();
            return refused;
        }

        if (text!.Trim() == row.Text && categoryId == row.CategoryId && outcome == row.Outcome)
            return AdminEditEndpoints.NoChanges(db);

        var now = AdminEditEndpoints.EditTime(clock);
        var version = row.Version;
        var before = Snapshot(fieldPolicy, writer.Principal, row);
        row.Change(text, categoryId, outcome, now);
        var audit = recorder.Entity(
            AdminAuditActions.EntityEdit, writer.Email, ClientIp(context), AuditEntityType, id,
            before, Snapshot(fieldPolicy, writer.Principal, row), correlationId: null, now);

        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    await HoldListAsync(db, ct);
                    var live = await LiveAsync(db, ct);
                    var stored = live.FirstOrDefault(e => e.Id == id) ?? throw new GoneException();
                    if (stored.Version != version)
                        throw new StaleException();
                    Check(ProhibitedListRules.ProblemOfChange(live, row, row.Text, row.CategoryId, row.Outcome));
                },
                [audit],
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        return AdminReadEndpoints.DetailResult(context, await ReadAsync(db, fieldPolicy, writer.Principal, id, cancellationToken));
    }

    // ---- Delete ----------------------------------------------------------------------------------

    private static async Task<IResult> IntentAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryWriter(context, fieldPolicy, needsToken: false, out _, out var deny))
            return deny!;
        if (!TrySession(context, out var sessionId))
            return AdminDeny.UnauthorizedResult();
        if (context.Request.QueryString.HasValue)
            return AdminDeny.BadRequestResult();

        var live = await LiveAsync(db, cancellationToken);
        if (live.FirstOrDefault(e => e.Id == id) is not { } row)
            return AdminDeny.NotFoundResult();
        if (ProhibitedListRules.ProblemOfDelete(live, row) is { } problem)
            return Refused(problem);

        var now = clock.UtcNow;
        var raw = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var token = AdminDeleteConfirmToken.Create(Sha256(raw), sessionId, DeleteType, id, StateHash(row), now);

        // One live token per row per session: a new intent replaces the earlier ones. Tokens that
        // have run out are let go of here too, as the console's other intents do.
        await db.AdminDeleteConfirmTokens
            .Where(t => (t.SessionId == sessionId && t.EntityType == DeleteType && t.EntityId == id) || t.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        db.AdminDeleteConfirmTokens.Add(token);
        await db.SaveChangesAsync(cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["entityType"] = DeleteType,
            ["id"] = id,
            ["identity"] = new Dictionary<string, object?> { ["kind"] = row.Kind, ["text"] = row.Text },
            ["confirmToken"] = raw,
            ["expiresAt"] = token.ExpiresAt
        });
    }

    private static async Task<IResult> DeleteAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryWriter(context, fieldPolicy, needsToken: false, out var writer, out var deny))
            return deny!;
        if (!TrySession(context, out var sessionId))
            return AdminDeny.UnauthorizedResult();
        // No token in a URL.
        if (context.Request.QueryString.HasValue)
            return AdminDeny.BadRequestResult();

        var presented = context.Request.Headers[AdminDeleteEndpoints.ConfirmTokenHeader];
        if (presented.Count == 0 || presented.All(string.IsNullOrWhiteSpace))
            return AdminDeny.PreconditionRequiredResult();
        var raw = presented.Count == 1 ? presented[0]!.Trim() : string.Empty;
        if (!TokenShape().IsMatch(raw))
            return AdminDeny.BadRequestResult();

        var now = clock.UtcNow;
        var tokenHash = Sha256(raw);
        var token = await db.AdminDeleteConfirmTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
        if (token is null || !token.IsUsableBy(sessionId, DeleteType, id, now))
            return TokenInvalidResult();

        var row = await db.ProhibitedEntries.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, cancellationToken);
        if (row is null)
            return AdminDeny.NotFoundResult();
        if (!string.Equals(StateHash(row), token.CascadeHash, StringComparison.Ordinal))
        {
            db.ChangeTracker.Clear();
            return ChangedResult();
        }

        var at = AdminEditEndpoints.EditTime(clock);
        var version = row.Version;
        var before = Snapshot(fieldPolicy, writer.Principal, row, withDeleted: true);
        row.Delete(at);
        var audit = recorder.Entity(
            AdminAuditActions.EntityDelete, writer.Email, ClientIp(context), AuditEntityType, id,
            before, Snapshot(fieldPolicy, writer.Principal, row, withDeleted: true), correlationId: null, at);

        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    var used = await db.AdminDeleteConfirmTokens
                        .Where(t => t.Id == token.Id && t.SessionId == sessionId && t.ConsumedAt == null && t.ExpiresAt > now)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, now), ct);
                    if (used != 1)
                        throw new TokenUsedException();
                    await HoldListAsync(db, ct);
                    var live = await LiveAsync(db, ct);
                    if (live.FirstOrDefault(e => e.Id == id)?.Version != version)
                        throw new ChangedException();
                    Check(ProhibitedListRules.ProblemOfDelete(live, row));
                },
                [audit],
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex, ChangedResult) is { } refusal)
        {
            return refusal;
        }

        return Results.NoContent();
    }

    // ---- Inside a write's transaction ------------------------------------------------------------

    /// <summary>The row the write was prepared against changed.</summary>
    private sealed class StaleException : Exception;

    /// <summary>The row was deleted since: 404.</summary>
    private sealed class GoneException : Exception;

    /// <summary>A delete's row is no longer as the token was made for.</summary>
    private sealed class ChangedException : Exception;

    /// <summary>A delete's token was used meanwhile.</summary>
    private sealed class TokenUsedException : Exception;

    /// <summary>A rule of the list says no.</summary>
    private sealed class ProblemException(ProhibitedListProblem problem) : Exception
    {
        public ProhibitedListProblem Problem { get; } = problem;
    }

    private static void Check(ProhibitedListProblem? problem)
    {
        if (problem is { } found)
            throw new ProblemException(found);
    }

    /// <summary>
    /// Holds one fixed row until the transaction ends, with an update that changes nothing: so the
    /// writes of the list queue, and each reads what the one before it stored. The row is a category
    /// the photo check uses, which is never deleted. A read of the list never waits for it.
    /// </summary>
    private static async Task HoldListAsync(DealowareDbContext db, CancellationToken ct)
    {
        var held = await db.ProhibitedEntries
            .Where(e => e.Id == ProhibitedListStart.Weapons)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.UpdatedAt, e => e.UpdatedAt), ct);
        if (held != 1)
            throw new StaleException();
    }

    /// <summary>
    /// The answer to a write that did not go through, with nothing written; null for any other
    /// fault. <paramref name="stale"/> answers a row that changed meanwhile.
    /// </summary>
    private static IResult? Refusal(DealowareDbContext db, Exception ex, Func<IResult>? stale = null)
    {
        stale ??= AdminDeny.ConflictResult;
        IResult? result = ex switch
        {
            GoneException => AdminDeny.NotFoundResult(),
            TokenUsedException => TokenInvalidResult(),
            ChangedException => ChangedResult(),
            ProblemException refused => Refused(refused.Problem),
            StaleException or DbUpdateConcurrencyException => stale(),
            DbUpdateException when DatabaseErrors.IsUniqueViolation(ex) => Refused(ProhibitedListProblem.Repeated),
            _ when DatabaseErrors.IsTransactionCollision(ex) => stale(),
            _ => null
        };
        if (result is not null)
            db.ChangeTracker.Clear();
        return result;
    }

    // ---- Replies ---------------------------------------------------------------------------------

    /// <summary>A broken rule: 400 with its member and sentence, or 409 with the sentence where it is about no member.</summary>
    private static IResult Refused(ProhibitedListProblem problem)
    {
        var (member, sentence) = AdminProhibitedListCopy.Of(problem);
        return member is not null
            ? AdminDeny.ValidationResult(new Dictionary<string, string> { [member] = sentence })
            : Results.Json(new { error = AdminDeny.GenericConflict, message = sentence }, statusCode: StatusCodes.Status409Conflict);
    }

    private static IResult TokenInvalidResult()
        => Results.Json(
            new { error = AdminDeleteCopy.TokenInvalidError, message = AdminDeleteCopy.TokenInvalid },
            statusCode: StatusCodes.Status409Conflict);

    private static IResult ChangedResult()
        => Results.Json(
            new { error = AdminDeny.GenericConflict, message = AdminDeleteCopy.Changed },
            statusCode: StatusCodes.Status409Conflict);

    // ---- The caller ------------------------------------------------------------------------------

    private sealed record Writer(FieldPrincipal Principal, string Email, string IfMatch);

    private static bool TryReader(HttpContext context, IFieldPolicy fieldPolicy, FieldAction action, out FieldPrincipal principal, out IResult? deny)
    {
        principal = null!;
        if (!AdminReadEndpoints.TryCoreOwner(context, out deny))
            return false;
        principal = AdminReadProjection.CoreOwnerFrom(context);
        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.ProhibitedEntry, action, Console))
            return true;
        deny = AdminDeny.BadRequestResult();
        return false;
    }

    /// <summary>The owner, then the <c>If-Match</c> where the write needs one, then the field policy.</summary>
    private static bool TryWriter(HttpContext context, IFieldPolicy fieldPolicy, bool needsToken, out Writer writer, out IResult? deny)
    {
        writer = null!;
        if (!AdminReadEndpoints.TryCoreOwner(context, out deny))
            return false;

        var ifMatch = string.Empty;
        if (needsToken)
        {
            switch (AdminEditToken.Read(context.Request, out ifMatch))
            {
                case AdminEditToken.Presented.Missing:
                    deny = AdminDeny.PreconditionRequiredResult();
                    return false;
                case AdminEditToken.Presented.Malformed:
                    deny = AdminDeny.BadRequestResult();
                    return false;
            }
        }

        var principal = AdminReadProjection.CoreOwnerFrom(context);
        if (!AdminReadProjection.Can(fieldPolicy, principal, FieldClass.ProhibitedEntry, FieldAction.Write, Console))
        {
            deny = AdminDeny.BadRequestResult();
            return false;
        }

        var email = context.User.FindFirstValue(ClaimTypes.Email) ?? context.User.FindFirstValue(ClaimTypes.Name)!;
        writer = new Writer(principal, email, ifMatch);
        return true;
    }

    /// <summary>The session the gate let through (its cookie, already checked by the gate).</summary>
    private static bool TrySession(HttpContext context, out Guid sessionId)
        => Guid.TryParse(context.Request.Cookies[AdminSessionCookie.Name], out sessionId) && sessionId != Guid.Empty;

    private static string ClientIp(HttpContext context)
        => AdminAuthService.NormalizeIp(context.Connection.RemoteIpAddress?.ToString());

    // ---- Snapshots and hashes --------------------------------------------------------------------

    /// <summary>One audit snapshot of a row, through the field policy: its values, its version and, for a delete, its soft-delete mark.</summary>
    private static string Snapshot(IFieldPolicy fieldPolicy, FieldPrincipal principal, ProhibitedEntry row, bool withDeleted = false)
    {
        var fields = new Dictionary<FieldClass, object?>
        {
            [FieldClass.ProhibitedEntry] = new Dictionary<string, object?>
            {
                ["kind"] = row.Kind,
                ["text"] = row.Text,
                ["categoryId"] = row.CategoryId,
                ["outcome"] = row.Outcome
            },
            [FieldClass.EntityVersion] = row.Version
        };
        if (withDeleted)
            fields[FieldClass.SoftDeletedAt] = row.DeletedAt;
        return AdminAuditSnapshots.FromAllowedFields(fieldPolicy, principal, fields, Console);
    }

    /// <summary>The row as a delete-intent saw it: equal hashes mean the same row in the same state.</summary>
    private static string StateHash(ProhibitedEntry row) => Sha256(DeleteType + ";" + AdminEditToken.For(row));

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenShape();
}
