using System.Security.Claims;
using System.Text.Json;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T61 (E1.8, A6, task document 2.4, 2.7, 3.3): the operator's API for the field checks, under
/// <see cref="BasePath"/>: the six chains, the entries of the two term lists, and the queue of words
/// the AI model proposed. Behind the signed-in Core owner's session and, as every POST, PUT and
/// DELETE under /admin, the Origin gate and the anti-forgery token of
/// <see cref="AdminSessionMiddleware"/>. The page is <see cref="AdminFieldChecksPage"/>; the three
/// settings are the engine settings' (<see cref="AdminEngineSettingsEndpoints"/>), and the release
/// of a listing is <see cref="AdminListingHoldEndpoints"/>'.
/// <para>
/// A chain is replaced as a whole. Its token (<c>etag</c> in the read) goes in <c>If-Match</c>: 428
/// without, 409 when stale. A kind with no stored chain has the token of its starting setup at
/// version 0; the first change stores the row under the ID the code fixes for the kind. An approve
/// and a reject carry the proposal's token the same way. An entry is only added and deleted: a
/// second add of one word is a 409 by the unique index, a second delete a 404.
/// </para>
/// <para>
/// Every write stores its audit rows in its own transaction, record types
/// <see cref="ChainEntityType"/>, <see cref="TermEntityType"/> and <see cref="ProposalEntityType"/>.
/// The rows of an added, deleted or approved entry hold its kind, list and word; the row of a reject
/// does not hold the word, which is then nowhere but in the hash the queue keeps.
/// </para>
/// </summary>
public static class AdminFieldChecksEndpoints
{
    private const string ApiPrefix = "/admin/api";

    public const string BasePath = ApiPrefix + "/field-checks";
    public const string ChainsPath = BasePath + "/chains";
    public const string TermsPath = BasePath + "/terms";
    public const string ProposalsPath = BasePath + "/proposals";

    /// <summary>The audit rows' record types, as the audit viewer offers them.</summary>
    public const string ChainEntityType = "FieldCheckChain";

    /// <inheritdoc cref="ChainEntityType"/>
    public const string TermEntityType = "FieldCheckTerm";

    /// <inheritdoc cref="ChainEntityType"/>
    public const string ProposalEntityType = "FieldTermProposal";

    /// <summary>An outside service with its key given and its switch on: it is asked.</summary>
    public const string Ready = "ready";

    /// <summary>An outside service with its key given and its switch off.</summary>
    public const string Off = "off";

    /// <summary>An outside service whose key was not given to the engine; its switch cannot be turned on.</summary>
    public const string NoKey = "no-key";

    private static readonly FieldResourceContext Console = FieldResourceContext.ForSelfProfile(string.Empty);

    public static void MapAdminFieldChecks(this WebApplication app)
    {
        // Grouped on the API's prefix, so the first read's pattern is BasePath itself, with no "/" after it.
        var api = app.MapGroup(ApiPrefix)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        const string own = "/field-checks";

        api.MapGet(own, GetAsync).WithName("AdminGetFieldChecks");
        api.MapPut(own + "/chains/{kind}", PutChainAsync).WithName("AdminPutFieldCheckChain");
        api.MapGet(own + "/terms", ListTermsAsync).WithName("AdminListFieldCheckTerms");
        api.MapPost(own + "/terms", AddTermAsync).WithName("AdminAddFieldCheckTerm");
        api.MapDelete(own + "/terms/{id:guid}", DeleteTermAsync).WithName("AdminDeleteFieldCheckTerm");
        api.MapGet(own + "/proposals", ListProposalsAsync).WithName("AdminListFieldTermProposals");
        api.MapPost(own + "/proposals/{id:guid}/approve", ApproveAsync).WithName("AdminApproveFieldTermProposal");
        api.MapPost(own + "/proposals/{id:guid}/reject", RejectAsync).WithName("AdminRejectFieldTermProposal");
    }

    // ---- The setup in force ----------------------------------------------------------------------

    /// <summary>One kind's chain as the engine uses it.</summary>
    /// <param name="Row">The stored row, or the kind's starting setup at version 0.</param>
    /// <param name="Stored">False while the kind has no row.</param>
    /// <param name="Readable">
    /// False when the stored steps break the rules (only a hand edit of the database can do that);
    /// the engine then uses the starting setup, which <paramref name="Steps"/> and
    /// <paramref name="EndRule"/> show, until the chain is saved again.
    /// </param>
    internal sealed record ChainInForce(
        FieldCheckChain Row,
        bool Stored,
        bool Readable,
        IReadOnlyList<FieldCheckStep> Steps,
        string EndRule);

    /// <summary>The six chains, in the order of <see cref="FieldKinds.All"/>.</summary>
    internal static async Task<IReadOnlyList<ChainInForce>> ChainsAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        var stored = await db.FieldCheckChains.AsNoTracking().ToDictionaryAsync(c => c.Kind, StringComparer.Ordinal, cancellationToken);
        return FieldKinds.All.Select(kind => InForce(kind, stored.GetValueOrDefault(kind))).ToList();
    }

    private static ChainInForce InForce(string kind, FieldCheckChain? stored)
    {
        var row = stored ?? FieldCheckChain.Starting(kind);
        return row.ReadSteps() is { } steps
            ? new ChainInForce(row, stored is not null, Readable: true, steps, row.EndRule)
            : new ChainInForce(row, stored is not null, Readable: false, FieldCheckChain.StartingSteps, FieldCheckChain.StartingEndRule);
    }

    /// <summary>
    /// Each outside service's state: <see cref="NoKey"/> when the engine has no client for it, since
    /// one is made only with its key; otherwise its switch, as a write reads it.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Name, string State)>> OutsideAsync(
        DealowareDbContext db,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        string[] keys = [FieldCheckSetting.JevKey, FieldCheckSetting.ModelKey];
        var switches = await db.EngineSettings.AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return FieldCheckAdapters.Outside
            .Select(name => (name, !HasKey(services, name)
                ? NoKey
                : FieldCheckSetting.ServiceFrom(switches.GetValueOrDefault(SwitchOf(name))) ? Ready : Off))
            .ToList();
    }

    /// <summary>Whether the engine has a client for the service: it is registered only when its key was given.</summary>
    internal static bool HasKey(IServiceProvider services, string adapter)
        => services.GetServices<IOutsideFieldCheck>().Any(check => string.Equals(check.Name, adapter, StringComparison.Ordinal));

    /// <summary>The setting that turns the outside service on.</summary>
    internal static string SwitchOf(string adapter)
        => adapter == FieldCheckAdapters.Jev ? FieldCheckSetting.JevKey : FieldCheckSetting.ModelKey;

    /// <summary>Every entry, or those of one kind and one list, by word.</summary>
    internal static IQueryable<FieldCheckTerm> Terms(DealowareDbContext db, string? kind, string? list)
    {
        var rows = db.FieldCheckTerms.AsNoTracking();
        if (kind is not null)
            rows = rows.Where(t => t.Kind == kind);
        if (list is not null)
            rows = rows.Where(t => t.List == list);
        return rows.OrderBy(t => t.Term).ThenBy(t => t.Kind).ThenBy(t => t.Id);
    }

    /// <summary>The words that wait, the oldest first.</summary>
    internal static IQueryable<FieldTermProposal> Pending(DealowareDbContext db)
        => db.FieldTermProposals.AsNoTracking()
            .Where(p => p.State == FieldTermProposal.Pending)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id);

    // ---- Reads -----------------------------------------------------------------------------------

    private static async Task<IResult> GetAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryReader(context, fieldPolicy, FieldAction.Read, out var principal, out var deny))
            return deny!;

        var chains = await ChainsAsync(db, cancellationToken);
        var outside = await OutsideAsync(db, context.RequestServices, cancellationToken);
        var counts = await db.FieldCheckTerms.AsNoTracking()
            .GroupBy(t => t.List)
            .Select(g => new { List = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var waiting = await db.FieldTermProposals.CountAsync(p => p.State == FieldTermProposal.Pending, cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["chains"] = chains.Select(c => Project(c, fieldPolicy, principal)).ToList(),
            ["acceptedIntents"] = IntentComplement.GetAllIntents(),
            ["adapters"] = outside.Select(a => new Dictionary<string, object?> { ["name"] = a.Name, ["state"] = a.State }).ToList(),
            ["counts"] = new Dictionary<string, object?>
            {
                [FieldTermLists.Accept] = counts.FirstOrDefault(c => c.List == FieldTermLists.Accept)?.Count ?? 0,
                [FieldTermLists.Refuse] = counts.FirstOrDefault(c => c.List == FieldTermLists.Refuse)?.Count ?? 0,
                ["proposals"] = waiting
            }
        });
    }

    private static async Task<IResult> ListTermsAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryReader(context, fieldPolicy, FieldAction.List, out _, out var deny))
            return deny!;
        var query = context.Request.Query;
        if (!AdminListQuery.TryParsePage(query, out var offset, out var limit, out var error))
            return error!;
        if (!TryOneOf(query, "kind", FieldKinds.IsKindOrEvery, out var kind) || !TryOneOf(query, "list", FieldTermLists.IsList, out var list))
            return AdminDeny.BadRequestResult();

        var rows = Terms(db, kind, list);
        var total = await rows.CountAsync(cancellationToken);
        var page = limit == 0 ? [] : await rows.Skip(offset).Take(limit).ToListAsync(cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(AdminReadProjection.ListPage(offset, limit, total, page.Select(Project)));
    }

    private static async Task<IResult> ListProposalsAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!TryReader(context, fieldPolicy, FieldAction.List, out var principal, out var deny))
            return deny!;
        if (!AdminListQuery.TryParsePage(context.Request.Query, out var offset, out var limit, out var error))
            return error!;

        var rows = Pending(db);
        var total = await rows.CountAsync(cancellationToken);
        var page = limit == 0 ? [] : await rows.Skip(offset).Take(limit).ToListAsync(cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(AdminReadProjection.ListPage(offset, limit, total, page.Select(p => Project(p, fieldPolicy, principal))));
    }

    /// <summary>A filter left out, or one of its names, exactly; false for anything else: 400.</summary>
    private static bool TryOneOf(IQueryCollection query, string key, Func<string?, bool> isOne, out string? value)
    {
        value = query[key].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(value))
            value = null;
        return value is null || isOne(value);
    }

    private static Dictionary<string, object?> Project(ChainInForce chain, IFieldPolicy fieldPolicy, FieldPrincipal principal)
    {
        var dto = new Dictionary<string, object?>
        {
            ["id"] = chain.Row.Id,
            ["kind"] = chain.Row.Kind,
            ["steps"] = chain.Steps,
            ["endRule"] = chain.EndRule,
            ["stored"] = chain.Stored,
            ["readable"] = chain.Readable,
            ["updatedAt"] = chain.Stored ? chain.Row.UpdatedAt : null
        };
        if (AdminReadProjection.CanReadEditToken(fieldPolicy, principal))
        {
            dto["version"] = chain.Row.Version;
            dto["etag"] = AdminEditToken.ToHeader(AdminEditToken.For(chain.Row));
        }

        return dto;
    }

    private static Dictionary<string, object?> Project(FieldCheckTerm term) => new()
    {
        ["id"] = term.Id,
        ["kind"] = term.Kind,
        ["list"] = term.List,
        ["term"] = term.Term,
        ["createdAt"] = term.CreatedAt
    };

    private static Dictionary<string, object?> Project(FieldTermProposal proposal, IFieldPolicy fieldPolicy, FieldPrincipal principal)
    {
        var dto = new Dictionary<string, object?>
        {
            ["id"] = proposal.Id,
            ["kind"] = proposal.Kind,
            ["list"] = proposal.List,
            ["term"] = proposal.Term,
            ["adapter"] = proposal.Adapter,
            ["state"] = proposal.State,
            ["createdAt"] = proposal.CreatedAt,
            ["decidedAt"] = proposal.DecidedAt
        };
        if (AdminReadProjection.CanReadEditToken(fieldPolicy, principal))
        {
            dto["version"] = proposal.Version;
            dto["etag"] = AdminEditToken.ToHeader(AdminEditToken.For(proposal));
        }

        return dto;
    }

    // ---- A chain ---------------------------------------------------------------------------------

    private static async Task<IResult> PutChainAsync(
        HttpContext context,
        string kind,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        // The console edit's checks, in its order: the owner, the If-Match, a JSON object, its members.
        if (!TryWriter(context, fieldPolicy, needsToken: true, out var writer, out var deny))
            return deny!;
        using var document = await AdminEditEndpoints.ReadBodyAsync(context.Request, cancellationToken);
        if (document is null || !TryChain(document.RootElement, out var steps, out var endRule))
            return AdminDeny.BadRequestResult();
        if (!FieldKinds.IsKind(kind))
            return AdminDeny.NotFoundResult();

        var faults = new Dictionary<string, string>(StringComparer.Ordinal);
        var stepFaults = FieldCheckChain.Faults(steps, FieldCheckChain.StartingEndRule);
        if (stepFaults.Count > 0)
            faults["steps"] = string.Join(" ", stepFaults);
        if (!FieldCheckEndRules.IsEndRule(endRule))
            faults["endRule"] = string.Join(" ", FieldCheckChain.Faults(FieldCheckChain.StartingSteps, endRule));
        if (faults.Count > 0)
            return AdminDeny.ValidationResult(faults);

        var stored = await db.FieldCheckChains.FirstOrDefaultAsync(c => c.Kind == kind, cancellationToken);
        var chain = stored ?? FieldCheckChain.Starting(kind);
        if (!AdminEditToken.Matches(writer.IfMatch, AdminEditToken.For(chain)))
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ConflictResult();
        }

        var current = chain.ReadSteps();
        if (current is not null && current.SequenceEqual(steps!) && string.Equals(chain.EndRule, endRule, StringComparison.Ordinal))
            return AdminEditEndpoints.NoChanges(db);

        var id = chain.Id;
        var version = chain.Version;
        var before = Snapshot(fieldPolicy, writer.Principal, ChainFields(chain), version);
        var now = AdminEditEndpoints.EditTime(clock);
        chain.Edit(steps!, endRule!, now);
        if (stored is null)
            db.FieldCheckChains.Add(chain);
        var audit = recorder.Entity(
            AdminAuditActions.EntityEdit, writer.Email, ClientIp(context), ChainEntityType, id,
            before, Snapshot(fieldPolicy, writer.Principal, ChainFields(chain), chain.Version), correlationId: null, now);

        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    if (stored is not null)
                        await ClaimAsync(db.FieldCheckChains.Where(c => c.Id == id && c.Version == version)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Version, c => c.Version), ct));
                },
                [audit],
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex, AdminDeny.ConflictResult) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        var saved = InForce(kind, await db.FieldCheckChains.AsNoTracking().FirstOrDefaultAsync(c => c.Kind == kind, cancellationToken));
        if (AdminReadProjection.CanReadEditToken(fieldPolicy, writer.Principal))
            context.Response.Headers.ETag = AdminEditToken.ToHeader(AdminEditToken.For(saved.Row));
        return Results.Json(Project(saved, fieldPolicy, writer.Principal));
    }

    /// <summary>
    /// The body <c>{"steps": [...], "endRule": "..."}</c>, both named and nothing else; false for the
    /// generic 400. A step that leaves an answer out, and an end rule that is no text, are read as
    /// they are and refused with the chain's own sentence.
    /// </summary>
    private static bool TryChain(JsonElement root, out List<FieldCheckStep>? steps, out string? endRule)
    {
        steps = null;
        endRule = null;
        if (root.ValueKind != JsonValueKind.Object)
            return false;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return false;
            switch (property.Name)
            {
                case "steps" when property.Value.ValueKind == JsonValueKind.Array:
                    steps = [];
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        if (!TryStep(item, out var step))
                            return false;
                        steps.Add(step);
                    }

                    break;
                case "steps" when property.Value.ValueKind == JsonValueKind.Null:
                    break;
                case "endRule":
                    endRule = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private static bool TryStep(JsonElement item, out FieldCheckStep step)
    {
        step = new FieldCheckStep(string.Empty, string.Empty, string.Empty, string.Empty);
        if (item.ValueKind != JsonValueKind.Object)
            return false;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return false;
            var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()! : string.Empty;
            switch (property.Name)
            {
                case "adapter":
                    step = step with { Adapter = text };
                    break;
                case "onAllow":
                    step = step with { OnAllow = text };
                    break;
                case "onDeny":
                    step = step with { OnDeny = text };
                    break;
                case "onUnsure":
                    step = step with { OnUnsure = text };
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    // ---- The entries -----------------------------------------------------------------------------

    private static async Task<IResult> AddTermAsync(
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
        if (document is null || !TryTerm(document.RootElement, out var kind, out var list, out var text))
            return AdminDeny.BadRequestResult();

        var faults = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!FieldKinds.IsKindOrEvery(kind))
            faults["kind"] = AdminFieldChecksCopy.KindInvalid;
        if (!FieldTermLists.IsList(list))
            faults["list"] = AdminFieldChecksCopy.ListInvalid;
        if (!FieldCheckTerm.IsTerm(text))
            faults["term"] = AdminFieldChecksCopy.TermInvalid;
        if (faults.Count > 0)
            return AdminDeny.ValidationResult(faults);

        var now = AdminEditEndpoints.EditTime(clock);
        var term = FieldCheckTerm.Create(kind!, list!, text!, now);
        var audit = recorder.Entity(
            AdminAuditActions.EntityCreate, writer.Email, ClientIp(context), TermEntityType, term.Id,
            beforeSnapshot: null, Snapshot(fieldPolicy, writer.Principal, TermFields(term)), correlationId: null, now);

        db.FieldCheckTerms.Add(term);
        try
        {
            await unitOfWork.ExecutePairedAsync(ct => RoomForAsync(db, term, AdminFieldChecksCopy.TermExists, ct), [audit], cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex, () => Sentence(AdminFieldChecksCopy.TermExists)) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        return Results.Json(Project(term), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>The body <c>{"kind", "list", "term"}</c>; false for the generic 400. A member left out or no text is refused with its sentence.</summary>
    private static bool TryTerm(JsonElement root, out string? kind, out string? list, out string? term)
    {
        (kind, list, term) = (null, null, null);
        if (root.ValueKind != JsonValueKind.Object)
            return false;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return false;
            var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            switch (property.Name)
            {
                case "kind":
                    kind = text;
                    break;
                case "list":
                    list = text;
                    break;
                case "term":
                    term = text;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private static async Task<IResult> DeleteTermAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldCheckRepository repository,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!TryWriter(context, fieldPolicy, needsToken: false, out var writer, out var deny))
            return deny!;
        // An entry never changes, so what is read here is what is deleted.
        var term = await db.FieldCheckTerms.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (term is null)
            return AdminDeny.NotFoundResult();

        var audit = recorder.Entity(
            AdminAuditActions.EntityDelete, writer.Email, ClientIp(context), TermEntityType, id,
            Snapshot(fieldPolicy, writer.Principal, TermFields(term)), afterSnapshot: null, correlationId: null, AdminEditEndpoints.EditTime(clock));
        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    if (await repository.DeleteTermAsync(id, ct) != 1)
                        throw new GoneException();
                },
                [audit],
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex, AdminDeny.ConflictResult) is { } refusal)
        {
            return refusal;
        }

        return Results.NoContent();
    }

    // ---- The queue -------------------------------------------------------------------------------

    private static Task<IResult> ApproveAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
        => DecideAsync(approve: true, context, id, db, fieldPolicy, unitOfWork, recorder, clock, cancellationToken);

    private static Task<IResult> RejectAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
        => DecideAsync(approve: false, context, id, db, fieldPolicy, unitOfWork, recorder, clock, cancellationToken);

    /// <summary>
    /// The decision on a proposed word, once. An approve adds the entry in the same transaction,
    /// its two audit rows under one correlation ID; a word that is an entry by now, and full lists,
    /// are a 409 with a sentence, and the proposal still waits. A reject drops the word: the row
    /// keeps its hash, and the audit row says which kind and list, not the word.
    /// </summary>
    private static async Task<IResult> DecideAsync(
        bool approve,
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
        var proposal = await db.FieldTermProposals.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (proposal is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(writer.IfMatch, AdminEditToken.For(proposal)))
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ConflictResult();
        }

        var version = proposal.Version;
        var word = proposal.Term;
        var before = Snapshot(fieldPolicy, writer.Principal, ProposalFields(proposal, approve ? word : null), version);
        var now = AdminEditEndpoints.EditTime(clock);
        if (!(approve ? proposal.Approve(now) : proposal.Reject(now)))
        {
            db.ChangeTracker.Clear();
            return Sentence(AdminFieldChecksCopy.AlreadyDecided);
        }

        FieldCheckTerm? entry = null;
        var correlationId = approve ? Guid.NewGuid() : (Guid?)null;
        var audits = new List<AdminAuditEntry>
        {
            recorder.Entity(
                AdminAuditActions.EntityEdit, writer.Email, ClientIp(context), ProposalEntityType, id,
                before, Snapshot(fieldPolicy, writer.Principal, ProposalFields(proposal, approve ? word : null), proposal.Version), correlationId, now)
        };
        if (approve)
        {
            entry = FieldCheckTerm.Create(proposal.Kind, proposal.List, word!, now);
            db.FieldCheckTerms.Add(entry);
            audits.Add(recorder.Entity(
                AdminAuditActions.EntityCreate, writer.Email, ClientIp(context), TermEntityType, entry.Id,
                beforeSnapshot: null, Snapshot(fieldPolicy, writer.Principal, TermFields(entry)), correlationId, now));
        }

        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    await ClaimAsync(db.FieldTermProposals
                        .Where(p => p.Id == id && p.Version == version && p.State == FieldTermProposal.Pending)
                        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version), ct));
                    if (entry is not null)
                        await RoomForAsync(db, entry, AdminFieldChecksCopy.ProposalIsEntry, ct);
                },
                audits,
                cancellationToken);
        }
        catch (Exception ex) when (Refusal(db, ex, () => Sentence(AdminFieldChecksCopy.ProposalIsEntry)) is { } refusal)
        {
            return refusal;
        }

        db.ChangeTracker.Clear();
        var decided = Project(
            await db.FieldTermProposals.AsNoTracking().SingleAsync(p => p.Id == id, cancellationToken), fieldPolicy, writer.Principal);
        if (entry is not null)
            decided["entry"] = Project(entry);
        return Results.Json(decided);
    }

    // ---- Inside a write's transaction ------------------------------------------------------------

    /// <summary>The row the write was prepared against changed.</summary>
    private sealed class StaleException : Exception;

    /// <summary>The row was deleted since: 404.</summary>
    private sealed class GoneException : Exception;

    /// <summary>A 409 with its sentence.</summary>
    private sealed class RefusedException(string sentence) : Exception(sentence);

    /// <summary>Holds the row while it is as it was read, as <see cref="AdminEditEndpoints.ClaimAsync"/> does.</summary>
    private static async Task ClaimAsync(Task<int> rowStillAsRead)
    {
        if (await rowStillAsRead != 1)
            throw new StaleException();
    }

    /// <summary>
    /// The entry is new for its kind, and the lists hold fewer than 1,000. The unique index decides
    /// two adds of one word at once; two adds of different words at once may pass the limit by one.
    /// </summary>
    private static async Task RoomForAsync(DealowareDbContext db, FieldCheckTerm term, string exists, CancellationToken cancellationToken)
    {
        var (kind, word) = (term.Kind, term.Term);
        if (await db.FieldCheckTerms.AnyAsync(t => t.Kind == kind && t.Term == word, cancellationToken))
            throw new RefusedException(exists);
        if (await db.FieldCheckTerms.CountAsync(cancellationToken) >= FieldCheckTerm.MaxEntries)
            throw new RefusedException(AdminFieldChecksCopy.TooManyTerms);
    }

    /// <summary>
    /// The answer to a write that did not go through, with nothing written; null for any other
    /// fault. <paramref name="stored"/> answers a row stored meanwhile (the unique indexes).
    /// </summary>
    private static IResult? Refusal(DealowareDbContext db, Exception ex, Func<IResult> stored)
    {
        IResult? result = ex switch
        {
            GoneException => AdminDeny.NotFoundResult(),
            RefusedException refused => Sentence(refused.Message),
            StaleException or DbUpdateConcurrencyException => AdminDeny.ConflictResult(),
            DbUpdateException when DatabaseErrors.IsUniqueViolation(ex) => stored(),
            _ when DatabaseErrors.IsTransactionCollision(ex) => AdminDeny.ConflictResult(),
            _ => null
        };
        if (result is not null)
            db.ChangeTracker.Clear();
        return result;
    }

    /// <summary>A 409 in the console's shape, whose message says which rule.</summary>
    private static IResult Sentence(string message)
        => Results.Json(new { error = AdminDeny.GenericConflict, message }, statusCode: StatusCodes.Status409Conflict);

    // ---- The caller ------------------------------------------------------------------------------

    private sealed record Writer(FieldPrincipal Principal, string Email, string IfMatch);

    private static bool TryReader(HttpContext context, IFieldPolicy fieldPolicy, FieldAction action, out FieldPrincipal principal, out IResult? deny)
    {
        principal = null!;
        if (!AdminReadEndpoints.TryCoreOwner(context, out deny))
            return false;
        principal = AdminReadProjection.CoreOwnerFrom(context);
        if (AdminReadProjection.Can(fieldPolicy, principal, FieldClass.FieldCheckSetup, action, Console))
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
        if (!AdminReadProjection.Can(fieldPolicy, principal, FieldClass.FieldCheckSetup, FieldAction.Write, Console))
        {
            deny = AdminDeny.BadRequestResult();
            return false;
        }

        var email = context.User.FindFirstValue(ClaimTypes.Email) ?? context.User.FindFirstValue(ClaimTypes.Name)!;
        writer = new Writer(principal, email, ifMatch);
        return true;
    }

    private static string ClientIp(HttpContext context)
        => AdminAuthService.NormalizeIp(context.Connection.RemoteIpAddress?.ToString());

    // ---- Audit snapshots -------------------------------------------------------------------------

    private static string Snapshot(IFieldPolicy fieldPolicy, FieldPrincipal principal, Dictionary<string, object?> fields, uint? version = null)
    {
        var values = new Dictionary<FieldClass, object?> { [FieldClass.FieldCheckSetup] = fields };
        if (version is not null)
            values[FieldClass.EntityVersion] = version;
        return AdminAuditSnapshots.FromAllowedFields(fieldPolicy, principal, values, Console);
    }

    /// <summary>A chain's steps and end rule; <c>steps</c> is null for stored ones that cannot be read.</summary>
    private static Dictionary<string, object?> ChainFields(FieldCheckChain chain) => new()
    {
        ["kind"] = chain.Kind,
        ["steps"] = chain.ReadSteps(),
        ["endRule"] = chain.EndRule
    };

    private static Dictionary<string, object?> TermFields(FieldCheckTerm term) => new()
    {
        ["kind"] = term.Kind,
        ["list"] = term.List,
        ["term"] = term.Term
    };

    /// <summary>A proposal's fields; with no word (a reject) the row does not name one.</summary>
    private static Dictionary<string, object?> ProposalFields(FieldTermProposal proposal, string? word)
    {
        var fields = new Dictionary<string, object?>
        {
            ["kind"] = proposal.Kind,
            ["list"] = proposal.List,
            ["state"] = proposal.State
        };
        if (word is not null)
            fields["term"] = word;
        return fields;
    }
}
