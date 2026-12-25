using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T63c (E5.9, A8, PRD decision 128, task document 2.5, 2.15, 3.1 to 3.4): the operator's API for
/// the platform default strategies, under <see cref="BasePath"/>: list, read, create, change (the
/// members named, or the choice of the row in use for its type), and the console's two-step
/// delete. Behind the signed-in Core owner's session and, as every POST, PATCH and DELETE under
/// /admin, the Origin gate and the anti-forgery token of <see cref="AdminSessionMiddleware"/>. The
/// page is <see cref="AdminPlatformDefaultsPage"/>.
/// <para>
/// Built as the engine settings' edit (<see cref="AdminEngineSettingsEndpoints"/>): the read gives
/// the row's edit token as <c>ETag</c>; a change needs it in <c>If-Match</c> (428 without, 409
/// when stale); the generic 400, and 400 with a <c>fields</c> map, one sentence per member whose
/// value breaks a rule (<see cref="PlatformDefaultRules"/>). And as the console's delete
/// (<see cref="AdminDeleteEndpoints"/>): an intent hands out a confirm token good for five minutes,
/// once, in that session, for that row as the intent saw it; the <c>DELETE</c> carries it in
/// <see cref="AdminDeleteEndpoints.ConfirmTokenHeader"/>. The delete is soft. The row in use is
/// never deleted (409, nothing deleted), so a type always keeps one.
/// </para>
/// <para>
/// Every write runs in <see cref="IAdminAuditUnitOfWork"/>'s transaction and first holds its
/// type's built-in row (<c>SET "Version" = "Version"</c> on the type's fixed ID, whatever its use
/// or deletion; task document 2.15): a create holds <c>other</c>'s first, then its own type's, so
/// creates are counted one at a time against <see cref="PlatformDefaultStrategy.MaxLive"/>, and an
/// in-use choice reads the row it clears only after the hold, so the second of two choices of one
/// type sees the first's result. A missing built-in row fails the write (409). Each create, change and delete writes one audit row
/// in the change's transaction, record type <see cref="AuditEntityType"/>: <c>entity_create</c>,
/// <c>entity_edit</c>, <c>entity_delete</c>; an in-use choice writes two <c>entity_edit</c> rows,
/// the row it sets and the row it clears, under one correlation id. Before and after pass through
/// the field policy; the guidance is kept as its length and SHA-256 only.
/// </para>
/// </summary>
public static partial class AdminPlatformDefaultsEndpoints
{
    private const string ApiPrefix = "/admin/api";

    public const string BasePath = ApiPrefix + "/platform-defaults";

    /// <summary>The audit rows' record type, as the audit viewer offers it.</summary>
    public const string AuditEntityType = "PlatformDefaultStrategy";

    /// <summary>The confirm token's entity type (at most 32 characters, as the token's column holds).</summary>
    public const string DeleteType = "platform-defaults";

    /// <summary>
    /// The largest body read: a name of 500 characters, a guidance of 10,000 and 20 accepted
    /// terms of 2,000, each character up to four bytes, with room for the JSON around them.
    /// </summary>
    public const int MaxBodyBytes = 256 * 1024;

    private static readonly FieldResourceContext Console = FieldResourceContext.ForSelfProfile(string.Empty);

    public static void MapAdminPlatformDefaults(this WebApplication app)
    {
        // Grouped on the API's prefix, so the list's and the create's pattern is BasePath itself, with no "/" after it.
        var api = app.MapGroup(ApiPrefix)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        const string own = "/platform-defaults";

        api.MapGet(own, ListAsync).WithName("AdminListPlatformDefaults");
        api.MapGet(own + "/{id:guid}", GetAsync).WithName("AdminGetPlatformDefault");
        api.MapPost(own, CreateAsync).WithName("AdminCreatePlatformDefault");
        api.MapPatch(own + "/{id:guid}", PatchAsync).WithName("AdminPatchPlatformDefault");
        api.MapPost(own + "/{id:guid}/delete-intent", IntentAsync).WithName("AdminDeleteIntentPlatformDefault");
        api.MapDelete(own + "/{id:guid}", DeleteAsync).WithName("AdminDeletePlatformDefault");
    }

    // ---- Reads ---------------------------------------------------------------------------

    private static async Task<IResult> ListAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryOwner(context, out _))
            return AdminDeny.UnauthorizedResult();

        var rows = await LiveRowsAsync(db, cancellationToken);
        var principal = AdminReadProjection.CoreOwnerFrom(context);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["total"] = rows.Count,
            ["items"] = rows.Select(r => Project(r, fieldPolicy, principal, FieldAction.List)).ToList()
        });
    }

    private static async Task<IResult> GetAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryOwner(context, out _))
            return AdminDeny.UnauthorizedResult();

        return AdminReadEndpoints.DetailResult(
            context, await ReadAsync(db, fieldPolicy, AdminReadProjection.CoreOwnerFrom(context), id, cancellationToken));
    }

    /// <summary>
    /// Every row not deleted, by type in the order of <see cref="NegotiationTypes.All"/>, the one in
    /// use first, then by the time it was made. At most 100, so it is sorted here.
    /// </summary>
    internal static async Task<List<PlatformDefaultStrategy>> LiveRowsAsync(DealowareDbContext db, CancellationToken cancellationToken)
        => (await db.PlatformDefaultStrategies.AsNoTracking()
                .Where(p => p.DeletedAt == null)
                .ToListAsync(cancellationToken))
            .OrderBy(p => TypeOrder(p.NegotiationType))
            .ThenByDescending(p => p.InUse)
            .ThenBy(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .ToList();

    private static int TypeOrder(string type)
    {
        for (var i = 0; i < NegotiationTypes.All.Count; i++)
        {
            if (string.Equals(NegotiationTypes.All[i], type, StringComparison.Ordinal))
                return i;
        }

        return NegotiationTypes.All.Count;
    }

    /// <summary>One row not deleted, as the read gives it, with its edit token; null when there is none.</summary>
    internal static async Task<AdminReadEndpoints.Detail?> ReadAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        Guid id,
        CancellationToken cancellationToken)
    {
        var row = await db.PlatformDefaultStrategies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, cancellationToken);
        return row is null ? null : Detail(row, fieldPolicy, principal);
    }

    internal static AdminReadEndpoints.Detail Detail(PlatformDefaultStrategy row, IFieldPolicy fieldPolicy, FieldPrincipal principal)
        => new(
            Project(row, fieldPolicy, principal, FieldAction.Read),
            AdminReadProjection.CanReadEditToken(fieldPolicy, principal) ? AdminEditToken.For(row) : null);

    /// <summary>
    /// A row as the operator reads it (task document 3.2), each member through the field policy:
    /// <c>PlatformDefaultStrategy</c> for its type, name, use and guardrails;
    /// <c>PlatformDefaultGuidance</c> for <c>strategyBody</c>. A platform default never holds a
    /// price or a currency; its copies' accepts always wait, so <c>acceptNeedsOwner</c> is always true.
    /// </summary>
    internal static Dictionary<string, object?> Project(
        PlatformDefaultStrategy row,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        FieldAction action)
    {
        var strategy = AdminReadProjection.Can(fieldPolicy, principal, FieldClass.PlatformDefaultStrategy, action, Console);
        var dto = new Dictionary<string, object?> { ["id"] = row.Id };
        if (strategy)
        {
            dto["type"] = row.NegotiationType;
            dto["name"] = row.Name;
        }

        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.PlatformDefaultGuidance, action, Console))
            dto["strategyBody"] = row.StrategyBody;

        if (strategy)
        {
            dto["inUse"] = row.InUse;
            dto["builtIn"] = row.IsBuiltIn;
            dto["guardrails"] = new Dictionary<string, object?>
            {
                ["maxRounds"] = row.MaxRounds,
                ["endsAfterMinutes"] = row.EndsAfterMinutes,
                ["acceptNeedsOwner"] = PlatformDefaultBuiltIns.AcceptNeedsOwner,
                ["acceptedTerms"] = AcceptedTerms.FromStored(row.AcceptedTermsJson).Entries,
                ["stricterAfterDeal"] = row.StricterAfterDeal
            };
        }

        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.EntityVersion, action, Console))
            dto["version"] = row.Version;
        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.EntityCreatedAt, action, Console))
        {
            dto["createdAt"] = row.CreatedAt;
            dto["updatedAt"] = row.UpdatedAt;
        }

        return dto;
    }

    // ---- The body ----------------------------------------------------------------------------

    /// <summary>
    /// The members a body sent, each with whether it was sent. A guardrails member sent outside
    /// <c>guardrails</c>, a member no rule names, and a value of the wrong JSON kind make the
    /// generic 400; a value that breaks a rule is a sentence in <see cref="Faults"/>.
    /// </summary>
    private sealed class Body
    {
        public bool HasType { get; set; }
        public string? Type { get; set; }
        public bool HasName { get; set; }
        public string? Name { get; set; }
        public bool HasStrategyBody { get; set; }
        public string? StrategyBody { get; set; }
        public bool HasMaxRounds { get; set; }
        public long? MaxRounds { get; set; }
        public bool HasEndsAfterMinutes { get; set; }
        public long? EndsAfterMinutes { get; set; }
        public bool HasAcceptedTerms { get; set; }
        public List<string?>? AcceptedTerms { get; set; }
        public bool HasStricterAfterDeal { get; set; }
        public bool StricterAfterDeal { get; set; }
        public bool HasInUse { get; set; }
        public bool InUse { get; set; }

        public Dictionary<string, string> Faults { get; } = new(StringComparer.Ordinal);

        public bool NamesAny => HasType || HasName || HasStrategyBody || HasMaxRounds || HasEndsAfterMinutes
                                || HasAcceptedTerms || HasStricterAfterDeal || HasInUse;

        public void Fault(string member, string sentence)
            => Faults[member] = Faults.TryGetValue(member, out var earlier) ? earlier + " " + sentence : sentence;

        public void Fault(string member, IEnumerable<string> sentences)
        {
            foreach (var sentence in sentences)
                Fault(member, sentence);
        }
    }

    /// <summary>The body, or null for the generic 400. <paramref name="change"/>: a <c>PATCH</c>, which takes <c>inUse</c>.</summary>
    private static Body? Parse(JsonElement root, bool change)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var body = new Body();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return null;
            var value = property.Value;
            switch (property.Name)
            {
                case "type":
                    body.HasType = true;
                    body.Type = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    break;
                case "name":
                    if (!TryText(value, out var name))
                        return null;
                    (body.HasName, body.Name) = (true, name);
                    break;
                case "strategyBody":
                    if (!TryText(value, out var text))
                        return null;
                    (body.HasStrategyBody, body.StrategyBody) = (true, text);
                    break;
                case "guardrails":
                    if (value.ValueKind != JsonValueKind.Object || !ParseGuardrails(value, body))
                        return null;
                    break;
                case "inUse" when change:
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return null;
                    (body.HasInUse, body.InUse) = (true, value.GetBoolean());
                    break;
                default:
                    return null;
            }
        }

        return body;
    }

    private static bool ParseGuardrails(JsonElement guardrails, Body body)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in guardrails.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return false;
            var value = property.Value;
            switch (property.Name)
            {
                case "maxRounds":
                    body.HasMaxRounds = true;
                    if (value.ValueKind == JsonValueKind.Null)
                        body.MaxRounds = null;
                    else if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var rounds))
                        body.MaxRounds = rounds;
                    else
                        body.Fault("maxRounds", StrategyRules.MaxRoundsOutOfRange);
                    break;
                case "endsAfterMinutes":
                    body.HasEndsAfterMinutes = true;
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var minutes) && PlatformDefaultRules.IsEndsAfterMinutes(minutes))
                        body.EndsAfterMinutes = minutes;
                    else
                        body.Fault("endsAfterMinutes", PlatformDefaultRules.MustEnd);
                    break;
                case "noLimit":
                    body.Fault("noLimit", PlatformDefaultRules.MustEnd);
                    break;
                case "acceptedTerms":
                    body.HasAcceptedTerms = true;
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        body.AcceptedTerms = null;
                        break;
                    }

                    if (value.ValueKind != JsonValueKind.Array)
                        return false;
                    var terms = new List<string?>();
                    foreach (var item in value.EnumerateArray())
                    {
                        if (!TryText(item, out var term))
                            return false;
                        terms.Add(term);
                    }

                    body.AcceptedTerms = terms;
                    break;
                case "stricterAfterDeal":
                    if (value.ValueKind == JsonValueKind.Null)
                        (body.HasStricterAfterDeal, body.StricterAfterDeal) = (true, false);
                    else if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        (body.HasStricterAfterDeal, body.StricterAfterDeal) = (true, value.GetBoolean());
                    else
                        return false;
                    break;
                default:
                    if (!PlatformDefaultRules.PriceMembers.Contains(property.Name, StringComparer.Ordinal))
                        return false;
                    body.Fault(property.Name, PlatformDefaultRules.NoPrice);
                    break;
            }
        }

        return true;
    }

    private static bool TryText(JsonElement value, out string? text)
    {
        text = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.String)
            return false;
        text = value.GetString();
        return true;
    }

    /// <summary>The values of a row as they are to be stored, checked; the faults go to <paramref name="body"/>.</summary>
    private sealed record Values(string? Name, string? StrategyBody, int? MaxRounds, string? AcceptedTermsJson, bool StricterAfterDeal, int EndsAfterMinutes);

    /// <summary>
    /// The values after this body: each member sent, else <paramref name="current"/>'s (a create
    /// has none: a member left out takes its default, and the end time must be given).
    /// </summary>
    private static Values? Check(Body body, PlatformDefaultStrategy? current)
    {
        var name = body.HasName ? body.Name : current?.Name;
        if (body.HasName)
            body.Fault("name", PlatformDefaultRules.NameFaults(name));

        var text = body.HasStrategyBody ? body.StrategyBody : current?.StrategyBody;
        if (body.HasStrategyBody)
            body.Fault("strategyBody", PlatformDefaultRules.BodyFaults(text));

        var rounds = current?.MaxRounds;
        if (body.HasMaxRounds && !body.Faults.ContainsKey("maxRounds"))
        {
            var (checkedRounds, _, faults) = PlatformDefaultRules.CheckRoundsAndTerms(body.MaxRounds, null);
            body.Fault("maxRounds", faults);
            rounds = checkedRounds;
        }

        var terms = current?.AcceptedTermsJson;
        if (body.HasAcceptedTerms)
        {
            var (_, checkedTerms, faults) = PlatformDefaultRules.CheckRoundsAndTerms(null, body.AcceptedTerms);
            body.Fault("acceptedTerms", faults);
            terms = checkedTerms;
        }

        var minutes = current?.EndsAfterMinutes;
        if (body.HasEndsAfterMinutes)
            minutes = body.EndsAfterMinutes is { } sent ? (int)sent : null;
        if (minutes is null && !body.Faults.ContainsKey("endsAfterMinutes"))
            body.Fault("endsAfterMinutes", PlatformDefaultRules.MustEnd);

        var stricter = body.HasStricterAfterDeal ? body.StricterAfterDeal : current?.StricterAfterDeal ?? PlatformDefaultBuiltIns.StricterAfterDeal;

        return body.Faults.Count > 0 || minutes is null
            ? null
            : new Values(name, text, rounds, terms, stricter, minutes.Value);
    }

    // ---- Create ------------------------------------------------------------------------------

    private static async Task<IResult> CreateAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryOwner(context, out var actorEmail))
            return AdminDeny.UnauthorizedResult();
        var principal = AdminReadProjection.CoreOwnerFrom(context);
        if (!CanWrite(fieldPolicy, principal))
            return AdminDeny.BadRequestResult();

        using var document = await AdminEditEndpoints.ReadBodyAsync(context.Request, cancellationToken, MaxBodyBytes);
        if (document is null || Parse(document.RootElement, change: false) is not { } body)
            return AdminDeny.BadRequestResult();

        var type = body.Type;
        if (type is null || !NegotiationTypes.All.Contains(type, StringComparer.Ordinal))
            body.Fault("type", PlatformDefaultRules.TypeNotKnown);
        var values = Check(body, current: null);
        if (values is null || body.Faults.Count > 0)
            return AdminDeny.ValidationResult(body.Faults);

        var now = AdminEditEndpoints.EditTime(clock);
        var row = PlatformDefaultStrategy.Create(
            Guid.NewGuid(), type!, values.Name, values.StrategyBody, values.MaxRounds, values.AcceptedTermsJson,
            values.StricterAfterDeal, values.EndsAfterMinutes, now);
        var audit = recorder.Entity(
            AdminAuditActions.EntityCreate,
            actorEmail,
            ClientIp(context),
            AuditEntityType,
            row.Id,
            beforeSnapshot: null,
            Snapshot(fieldPolicy, principal, row, row.Version, deletedAt: null),
            correlationId: null,
            now);

        db.PlatformDefaultStrategies.Add(row);
        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    await HoldBuiltInAsync(db, NegotiationTypes.Other, ct);
                    if (type != NegotiationTypes.Other)
                        await HoldBuiltInAsync(db, type!, ct);
                    if (await db.PlatformDefaultStrategies.CountAsync(p => p.DeletedAt == null, ct) >= PlatformDefaultStrategy.MaxLive)
                        throw new RefusedException(PlatformDefaultRules.TooMany);
                },
                [audit],
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        var detail = (await ReadAsync(db, fieldPolicy, principal, row.Id, cancellationToken))!;
        if (detail.EditToken is not null)
            context.Response.Headers.ETag = AdminEditToken.ToHeader(detail.EditToken);
        context.Response.Headers.Location = BasePath + "/" + row.Id.ToString("D");
        return Results.Json(detail.Dto, statusCode: StatusCodes.Status201Created);
    }

    // ---- Change ------------------------------------------------------------------------------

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
        // The edit's checks, in its order: the owner, the If-Match, a JSON object, its members.
        if (!TryOwner(context, out var actorEmail))
            return AdminDeny.UnauthorizedResult();
        switch (AdminEditToken.Read(context.Request, out var ifMatch))
        {
            case AdminEditToken.Presented.Missing:
                return AdminDeny.PreconditionRequiredResult();
            case AdminEditToken.Presented.Malformed:
                return AdminDeny.BadRequestResult();
        }

        var principal = AdminReadProjection.CoreOwnerFrom(context);
        if (!CanWrite(fieldPolicy, principal))
            return AdminDeny.BadRequestResult();
        using var document = await AdminEditEndpoints.ReadBodyAsync(context.Request, cancellationToken, MaxBodyBytes);
        if (document is null || Parse(document.RootElement, change: true) is not { } body)
            return AdminDeny.BadRequestResult();
        if (!body.NamesAny && body.Faults.Count == 0)
            return AdminEditEndpoints.NoChanges(db);
        if (body.HasType)
            body.Fault("type", PlatformDefaultRules.TypeFixed);
        if (body.HasInUse && !body.InUse)
            body.Fault("inUse", PlatformDefaultRules.ChooseAnother);

        var row = await db.PlatformDefaultStrategies
            .FirstOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, cancellationToken);
        if (row is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(ifMatch, AdminEditToken.For(row)))
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ConflictResult();
        }

        var values = Check(body, row);
        if (values is null || body.Faults.Count > 0)
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ValidationResult(body.Faults);
        }

        var choose = body.HasInUse && body.InUse && !row.InUse;
        var same = values == new Values(row.Name, row.StrategyBody, row.MaxRounds, row.AcceptedTermsJson, row.StricterAfterDeal, row.EndsAfterMinutes);
        if (same && !choose)
            return AdminEditEndpoints.NoChanges(db);

        var type = row.NegotiationType;
        var now = AdminEditEndpoints.EditTime(clock);
        var version = row.Version;
        var before = Snapshot(fieldPolicy, principal, row, version, deletedAt: null);
        row.Change(values.Name, values.StrategyBody, values.MaxRounds, values.AcceptedTermsJson, values.StricterAfterDeal, values.EndsAfterMinutes, choose, now);
        // An in-use choice and the clear of the row it replaces share one correlation ID.
        var correlationId = choose ? Guid.NewGuid() : (Guid?)null;
        var ip = ClientIp(context);
        var audits = new List<AdminAuditEntry>
        {
            recorder.Entity(AdminAuditActions.EntityEdit, actorEmail, ip, AuditEntityType, id,
                before, Snapshot(fieldPolicy, principal, row, row.Version, deletedAt: null), correlationId, now)
        };

        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    await HoldBuiltInAsync(db, type, ct);
                    var state = await db.PlatformDefaultStrategies.AsNoTracking()
                        .Where(p => p.Id == id)
                        .Select(p => new { p.Version, p.DeletedAt })
                        .SingleAsync(ct);
                    if (state.DeletedAt is not null)
                        throw new GoneException();
                    if (state.Version != version)
                        throw new StaleException();
                    if (!choose)
                        return;

                    // The row it replaces, read under the hold (2.15): a choice of the same type
                    // that went first has committed, so this one sees its result and clears it.
                    var replaced = await db.PlatformDefaultStrategies.AsNoTracking()
                        .FirstOrDefaultAsync(p => p.NegotiationType == type && p.InUse && p.DeletedAt == null && p.Id != id, ct);
                    if (replaced is null)
                        return;
                    var (oldId, oldVersion) = (replaced.Id, replaced.Version);
                    var clearedRows = await db.PlatformDefaultStrategies
                        .Where(p => p.Id == oldId && p.Version == oldVersion && p.InUse && p.DeletedAt == null)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(p => p.InUse, false)
                            .SetProperty(p => p.Version, p => p.Version + 1)
                            .SetProperty(p => p.UpdatedAt, now), ct);
                    if (clearedRows != 1)
                        throw new StaleException();
                    // Saved with the choice's own row: the unit of work walks the list after this step.
                    audits.Add(recorder.Entity(AdminAuditActions.EntityEdit, actorEmail, ip, AuditEntityType, oldId,
                        Snapshot(fieldPolicy, principal, replaced, oldVersion, deletedAt: null),
                        Snapshot(fieldPolicy, principal, replaced, oldVersion + 1, deletedAt: null, inUse: false),
                        correlationId, now));
                },
                audits,
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        return AdminReadEndpoints.DetailResult(context, await ReadAsync(db, fieldPolicy, principal, id, cancellationToken));
    }

    // ---- Delete --------------------------------------------------------------------------------

    private static async Task<IResult> IntentAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryOwner(context, out _, out var sessionId))
            return AdminDeny.UnauthorizedResult();
        if (context.Request.QueryString.HasValue)
            return AdminDeny.BadRequestResult();

        var row = await db.PlatformDefaultStrategies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, cancellationToken);
        if (row is null)
            return AdminDeny.NotFoundResult();
        if (row.InUse)
            return InUseResult();

        var now = clock.UtcNow;
        var raw = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var token = AdminDeleteConfirmToken.Create(HashToken(raw), sessionId, DeleteType, id, StateHash(row), now);

        // One live token per row per session: a new intent replaces the earlier ones. Tokens that
        // have run out are let go of here too, as the console's other intents do.
        await db.AdminDeleteConfirmTokens
            .Where(t => (t.SessionId == sessionId && t.EntityType == DeleteType && t.EntityId == id) || t.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        db.AdminDeleteConfirmTokens.Add(token);
        await db.SaveChangesAsync(cancellationToken);

        var principal = AdminReadProjection.CoreOwnerFrom(context);
        var strategy = AdminReadProjection.Can(fieldPolicy, principal, FieldClass.PlatformDefaultStrategy, FieldAction.Read, Console);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["entityType"] = DeleteType,
            ["id"] = id,
            ["identity"] = new Dictionary<string, object?>
            {
                ["name"] = strategy ? row.Name : null,
                ["type"] = strategy ? row.NegotiationType : null
            },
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
        if (!TryOwner(context, out var actorEmail, out var sessionId))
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
        var tokenHash = HashToken(raw);
        var token = await db.AdminDeleteConfirmTokens.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
        if (token is null || !token.IsUsableBy(sessionId, DeleteType, id, now))
            return TokenInvalidResult();

        var row = await db.PlatformDefaultStrategies
            .FirstOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, cancellationToken);
        if (row is null)
            return AdminDeny.NotFoundResult();
        if (row.InUse)
        {
            db.ChangeTracker.Clear();
            return InUseResult();
        }

        if (!string.Equals(StateHash(row), token.CascadeHash, StringComparison.Ordinal))
        {
            db.ChangeTracker.Clear();
            return ChangedResult();
        }

        var at = AdminEditEndpoints.EditTime(clock);
        var principal = AdminReadProjection.CoreOwnerFrom(context);
        var version = row.Version;
        var type = row.NegotiationType;
        var before = Snapshot(fieldPolicy, principal, row, version, deletedAt: null, withDeleted: true);
        if (!row.SoftDelete(at))
        {
            db.ChangeTracker.Clear();
            return ChangedResult();
        }

        var audit = recorder.Entity(
            AdminAuditActions.EntityDelete,
            actorEmail,
            ClientIp(context),
            AuditEntityType,
            id,
            before,
            Snapshot(fieldPolicy, principal, row, row.Version, deletedAt: at, withDeleted: true),
            Guid.NewGuid(),
            at);

        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    var used = await db.AdminDeleteConfirmTokens
                        .Where(t => t.Id == token.Id && t.SessionId == sessionId && t.ConsumedAt == null && t.ExpiresAt > now)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, now), ct);
                    if (used != 1)
                        throw new RefusedException(null);
                    await HoldBuiltInAsync(db, type, ct);
                    var state = await db.PlatformDefaultStrategies.AsNoTracking()
                        .Where(p => p.Id == id)
                        .Select(p => new { p.Version, p.DeletedAt, p.InUse })
                        .SingleAsync(ct);
                    // In use first: every way a row comes into use moves its version (2.15, 3.4).
                    if (state.DeletedAt is null && state.InUse)
                        throw new RefusedException(PlatformDefaultRules.InUseCannotBeDeleted);
                    if (state.DeletedAt is not null || state.Version != version)
                        throw new ChangedException();
                },
                [audit],
                cancellationToken);
        }
        catch (RefusedException used) when (used.Sentence is null)
        {
            db.ChangeTracker.Clear();
            return TokenInvalidResult();
        }
        catch (ChangedException)
        {
            db.ChangeTracker.Clear();
            return ChangedResult();
        }
        catch (Exception ex) when (ex is StaleException or DbUpdateConcurrencyException || DatabaseErrors.IsTransactionCollision(ex))
        {
            db.ChangeTracker.Clear();
            return ChangedResult();
        }
        catch (Exception ex) when (Refusal(db, ex) is { } refusal)
        {
            return refusal;
        }

        return Results.NoContent();
    }

    // ---- Inside the write's transaction ----------------------------------------------------------

    /// <summary>The row the write was prepared against changed, or the type's built-in row is missing.</summary>
    private sealed class StaleException : Exception;

    /// <summary>The row was deleted since: 404.</summary>
    private sealed class GoneException : Exception;

    /// <summary>A delete's row is no longer as the token was made for.</summary>
    private sealed class ChangedException : Exception;

    /// <summary>A 409 with its sentence (null: the delete's token was used meanwhile).</summary>
    private sealed class RefusedException(string? sentence) : Exception(sentence)
    {
        public string? Sentence { get; } = sentence;
    }

    /// <summary>
    /// Holds the type's built-in row until the transaction ends (task document 2.5, 2.15): an
    /// update that changes nothing, on the fixed ID, whatever the row's use or deletion. So two
    /// writes of one type queue on the same row, whichever row is in use. A missing row: the write
    /// changes nothing and fails.
    /// </summary>
    private static async Task HoldBuiltInAsync(DealowareDbContext db, string type, CancellationToken ct)
    {
        var builtIn = PlatformDefaultBuiltIns.All.Single(b => string.Equals(b.NegotiationType, type, StringComparison.Ordinal)).Id;
        var held = await db.PlatformDefaultStrategies
            .Where(p => p.Id == builtIn)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version), ct);
        if (held != 1)
            throw new StaleException();
    }

    /// <summary>The answer to a write that did not go through, with nothing written; null for any other fault.</summary>
    private static IResult? Refusal(DealowareDbContext db, Exception ex)
    {
        IResult? result = ex switch
        {
            GoneException => AdminDeny.NotFoundResult(),
            RefusedException { Sentence: { } sentence } => SentenceConflict(sentence),
            StaleException or DbUpdateConcurrencyException => AdminDeny.ConflictResult(),
            DbUpdateException when DatabaseErrors.IsUniqueViolation(ex) => AdminDeny.ConflictResult(),
            _ when DatabaseErrors.IsTransactionCollision(ex) => AdminDeny.ConflictResult(),
            _ => null
        };
        if (result is not null)
            db.ChangeTracker.Clear();
        return result;
    }

    // ---- Replies ---------------------------------------------------------------------------------

    /// <summary>A 409 whose body is the rule's sentence (task document 3.4).</summary>
    private static IResult SentenceConflict(string sentence)
        => Results.Json(new Dictionary<string, string> { ["error"] = sentence }, statusCode: StatusCodes.Status409Conflict);

    private static IResult InUseResult() => SentenceConflict(PlatformDefaultRules.InUseCannotBeDeleted);

    private static IResult TokenInvalidResult() =>
        Results.Json(
            new { error = AdminDeleteCopy.TokenInvalidError, message = AdminDeleteCopy.TokenInvalid },
            statusCode: StatusCodes.Status409Conflict);

    private static IResult ChangedResult() =>
        Results.Json(
            new { error = AdminDeny.GenericConflict, message = AdminDeleteCopy.Changed },
            statusCode: StatusCodes.Status409Conflict);

    // ---- The caller --------------------------------------------------------------------------------

    private static bool TryOwner(HttpContext context, out string email)
    {
        email = context.User.FindFirstValue(ClaimTypes.Email)
                ?? context.User.FindFirstValue(ClaimTypes.Name)
                ?? string.Empty;
        return !string.IsNullOrEmpty(email) && context.User.IsInRole(AdminSessionMiddleware.CoreOwnerRole);
    }

    /// <summary>The owner and the session the gate let through (its cookie, already checked by the gate).</summary>
    private static bool TryOwner(HttpContext context, out string email, out Guid sessionId)
    {
        sessionId = Guid.Empty;
        return TryOwner(context, out email)
               && Guid.TryParse(context.Request.Cookies[AdminSessionCookie.Name], out sessionId)
               && sessionId != Guid.Empty;
    }

    /// <summary>The console writes the two classes only where the policy lets the owner write them.</summary>
    private static bool CanWrite(IFieldPolicy fieldPolicy, FieldPrincipal principal)
        => AdminReadProjection.Can(fieldPolicy, principal, FieldClass.PlatformDefaultStrategy, FieldAction.Write, Console)
           && AdminReadProjection.Can(fieldPolicy, principal, FieldClass.PlatformDefaultGuidance, FieldAction.Write, Console);

    private static string ClientIp(HttpContext context)
        => AdminAuthService.NormalizeIp(context.Connection.RemoteIpAddress?.ToString());

    // ---- Snapshots and hashes ------------------------------------------------------------------------

    /// <summary>
    /// One audit snapshot of a row, through the field policy (a class the owner may not read is
    /// left out): its type, name, use and fixed guardrails under <c>PlatformDefaultStrategy</c>; its
    /// guidance as its length and SHA-256 only, under <c>PlatformDefaultGuidance</c>; its version;
    /// and, for a delete, its soft-delete mark. Long texts are kept as their beginning, length and
    /// SHA-256 (<see cref="AdminEditEndpoints.Clip"/>).
    /// </summary>
    private static string Snapshot(
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        PlatformDefaultStrategy row,
        uint version,
        DateTimeOffset? deletedAt,
        bool withDeleted = false,
        bool? inUse = null)
    {
        var fields = new Dictionary<FieldClass, object?>
        {
            [FieldClass.PlatformDefaultStrategy] = new Dictionary<string, object?>
            {
                ["type"] = row.NegotiationType,
                ["name"] = row.Name is null ? null : AdminEditEndpoints.Clip(row.Name),
                ["inUse"] = inUse ?? row.InUse,
                ["builtIn"] = row.IsBuiltIn,
                ["maxRounds"] = row.MaxRounds,
                ["endsAfterMinutes"] = row.EndsAfterMinutes,
                ["acceptedTerms"] = AcceptedTerms.FromStored(row.AcceptedTermsJson).Entries.Count == 0
                    ? Array.Empty<string>()
                    : AdminEditEndpoints.Clip(row.AcceptedTermsJson!),
                ["stricterAfterDeal"] = row.StricterAfterDeal
            },
            [FieldClass.PlatformDefaultGuidance] = row.StrategyBody is null
                ? null
                : new Dictionary<string, object?>
                {
                    ["length"] = StrategyRules.CharacterCount(row.StrategyBody),
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.StrategyBody)))
                },
            [FieldClass.EntityVersion] = version
        };
        if (withDeleted)
            fields[FieldClass.SoftDeletedAt] = deletedAt;
        return AdminAuditSnapshots.FromAllowedFields(fieldPolicy, principal, fields, Console);
    }

    /// <summary>
    /// SHA-256 of the row as a delete-intent saw it: its id, version, time of last change and use.
    /// Equal hashes mean the same row in the same state.
    /// </summary>
    private static string StateHash(PlatformDefaultStrategy row)
    {
        var text = string.Join(
            ";",
            DeleteType,
            row.Id.ToString("N"),
            row.Version.ToString(CultureInfo.InvariantCulture),
            (row.UpdatedAt.UtcTicks / 10).ToString(CultureInfo.InvariantCulture),
            row.InUse ? "1" : "0");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string HashToken(string raw)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(raw)));

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenShape();
}
