using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Moves;
using Dealoware.Domain;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T24 (A3, ADM-4, task document 3.8): the operator's queue of reports, under
/// <c>/admin/api/reports</c>: the list, one report with its <c>ETag</c>, and what the operator does
/// about it: dismiss it, suspend the person it is about, or remove the listing it is about, in two
/// steps with a confirm token. Behind the signed-in session and, as every POST under /admin, behind
/// the Origin gate and the anti-forgery token of <see cref="AdminSessionMiddleware"/>.
/// <para>
/// Every action names, in <c>If-Match</c>, the state the operator read: the report, the listing it
/// is about, and the person who would be suspended (<see cref="AdminEditToken.For(Report, AdminEditToken.ReportedListing?, AdminEditToken.ReportedPerson?)"/>).
/// It is checked before the transaction and again on the rows held inside it, in the lock order of
/// 3.5: the participant, the listing, its negotiations, their offers, and the reports last. Any
/// difference, a collision with another write included, is 409 with nothing written.
/// </para>
/// <para>
/// Each action writes its audit rows in its own transaction: one for every report settled, with its
/// status before and after, and one for the participant or the listing, with the reason; a removal
/// also one per negotiation it ends and per offer it cancels. More than one: all tied by one
/// correlation ID. No row and no log line holds a report's text or who reported.
/// </para>
/// </summary>
public static partial class AdminReportEndpoints
{
    private const string ApiPrefix = "/admin/api";
    private const string Route = "/reports";
    public const string BasePath = ApiPrefix + Route;

    /// <summary>The confirm token's kind for a removal from a report, in place of the delete's table names.</summary>
    public const string RemovalType = "report-removal";

    private const string ReasonKey = "reason";
    private const string ParticipantIdKey = "participantId";

    /// <summary>The queue's statuses, in the order the list spells them. The default is the open ones.</summary>
    public static readonly IReadOnlyList<string> Statuses = [Report.Open, Report.Dismissed, Report.Removed, Report.Suspended];

    public static void MapAdminReportEndpoints(this WebApplication app)
    {
        var group = app.MapGroup(ApiPrefix)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);

        group.MapGet(Route, ListAsync).WithName("AdminListReports");
        group.MapGet(Route + "/{id:guid}", GetAsync).WithName("AdminGetReport");
        group.MapPost(Route + "/{id:guid}/dismiss", DismissAsync).WithName("AdminDismissReport");
        group.MapPost(Route + "/{id:guid}/suspend", SuspendAsync).WithName("AdminSuspendFromReport");
        group.MapPost(Route + "/{id:guid}/removal-intent", RemovalIntentAsync).WithName("AdminReportRemovalIntent");
        group.MapPost(Route + "/{id:guid}/remove", RemoveAsync).WithName("AdminRemoveFromReport");
    }

    // ---- The reads ----------------------------------------------------------------

    /// <summary>One page of the queue: open first, oldest first; the open ones only unless <c>status</c> names others.</summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!AdminReadEndpoints.TryCoreOwner(context, out var deny))
            return deny!;
        var query = context.Request.Query;
        if (!AdminListQuery.TryParseNonNegativeInt(query, "offset", optionalDefault: 0, out var offset, out var error)
            || !AdminListQuery.TryParseLimit(query, out var limit, out error))
        {
            return error!;
        }

        if (!AdminListQuery.TrySplitStatuses(query["status"].FirstOrDefault(), Statuses, out var statuses))
            return AdminDeny.BadRequestResult();

        var page = await QueueAsync(
            db, fieldPolicy, AdminReadProjection.CoreOwnerFrom(context), statuses, offset, limit, cancellationToken);
        return Results.Json(AdminReadProjection.ListPage(offset, limit, page.Total, page.Items.Select(i => i.Dto).ToList()));
    }

    /// <summary>One page of the queue: how many reports there are, and the page's, each with its edit token.</summary>
    internal sealed record QueuePage(int Total, IReadOnlyList<AdminReadEndpoints.Detail> Items);

    /// <summary>
    /// The queue's one query, for the JSON route and for the console's page. An item's token is made
    /// from the very values the item shows, so an action from the page names what the operator saw; it
    /// is null where the policy does not let the reader see the version.
    /// </summary>
    internal static async Task<QueuePage> QueueAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        IReadOnlyList<string> statuses,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        var wanted = statuses.Count == 0 ? [Report.Open] : statuses.ToList();
        var rows = db.Reports.AsNoTracking().Where(r => wanted.Contains(r.Status));
        var total = await rows.CountAsync(cancellationToken);

        // One status: the queue's own index (status, time, ID) gives the order.
        var ordered = wanted.Count == 1
            ? rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            : rows.OrderBy(r => r.Status == Report.Open ? 0 : 1).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id);
        var page = await ordered.Skip(offset).Take(limit).ToListAsync(cancellationToken);

        var related = await RelatedAsync(db, page, cancellationToken);
        var mayVersion = AdminReadProjection.CanReadEditToken(fieldPolicy, principal);
        return new QueuePage(
            total,
            page.Select(r => new AdminReadEndpoints.Detail(
                Project(r, related, fieldPolicy, principal, FieldAction.List),
                mayVersion ? OpenedOf(r, related.Listings, related.People).Token : null)).ToList());
    }

    private static async Task<IResult> GetAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        if (!AdminReadEndpoints.TryCoreOwner(context, out var deny))
            return deny!;
        return AdminReadEndpoints.DetailResult(
            context, await ReadAsync(db, fieldPolicy, AdminReadProjection.CoreOwnerFrom(context), id, cancellationToken));
    }

    /// <summary>One report as its detail gives it, with its token; null when there is none.</summary>
    internal static async Task<AdminReadEndpoints.Detail?> ReadAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        Guid id,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(db, id, cancellationToken) is not { } opened)
            return null;
        var dto = Project(
            opened.Report, await RelatedAsync(db, [opened.Report], cancellationToken), fieldPolicy, principal, FieldAction.Read);
        var mayVersion = AdminReadProjection.CanReadEditToken(fieldPolicy, principal);
        if (mayVersion)
            dto["version"] = opened.Report.Version;
        return new AdminReadEndpoints.Detail(dto, mayVersion ? opened.Token : null);
    }

    // ---- Dismiss --------------------------------------------------------------------

    private static async Task<IResult> DismissAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        ReportSettlement settlement,
        CancellationToken cancellationToken)
    {
        var (act, refusal) = Begin(context, fieldPolicy, FieldClass.ReportStatus);
        if (act is null)
            return refusal!;
        var (opened, notNow) = await CheckAsync(db, id, act.IfMatch, cancellationToken);
        if (opened is null)
            return notNow!;

        var now = AdminEditEndpoints.EditTime(clock);
        var audits = new List<AdminAuditEntry>(1);
        ReportSettlement.Settled? settled = null;
        var failed = await WriteAsync(db, unitOfWork, audits, AdminReportCopy.Changed, async ct =>
        {
            await HoldAsync(db, opened, act.IfMatch, ct);
            settled = await settlement.SettleOneAsync(id, opened.Report.Version, Report.Dismissed, now, ct)
                      ?? throw new StaleReportException();
            audits.Add(AdminEditEndpoints.ReportAudit(
                context, act.Principal, act.ActorEmail, recorder, fieldPolicy, settled, correlationId: null, now));
        }, cancellationToken);
        if (failed is not null)
            return failed;

        settlement.Committed([settled!]);
        return await AnswerAsync(context, db, fieldPolicy, act.Principal, id, cancellationToken);
    }

    // ---- Suspend --------------------------------------------------------------------

    /// <summary>
    /// Suspends the reported participant, or the reported listing's owner, through the one service
    /// of 3.1. <c>participantId</c> is the person the operator was shown: another one, before the
    /// transaction or on the rows held, is 409.
    /// </summary>
    private static async Task<IResult> SuspendAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        ParticipantSuspension suspension,
        CancellationToken cancellationToken)
    {
        var (act, refusal) = Begin(
            context, fieldPolicy, FieldClass.ReportStatus, FieldClass.ParticipantActive, FieldClass.ParticipantSuspensionReason);
        if (act is null)
            return refusal!;
        var body = await ReadTextsAsync(context.Request, [ReasonKey, ParticipantIdKey], cancellationToken);
        if (body is null || string.IsNullOrWhiteSpace(body.GetValueOrDefault(ParticipantIdKey)))
            return AdminDeny.BadRequestResult();
        var participantId = body[ParticipantIdKey]!;
        if (!TryReason(body, Participant.SuspensionReasonMax, out var reason, out var fault))
            return fault!;

        var (opened, notNow) = await CheckAsync(db, id, act.IfMatch, cancellationToken);
        if (opened is null)
            return notNow!;
        if (opened.Person is not { } person)
            return ConflictResult(AdminReportCopy.ParticipantRemoved);
        if (!string.Equals(person.Sub, participantId, StringComparison.Ordinal))
            return ConflictResult(AdminReportCopy.Changed);
        if (person.DeletedAt is not null)
            return ConflictResult(AdminReportCopy.ParticipantRemoved);
        if (!person.IsActive)
            return ConflictResult(AdminReportCopy.ParticipantSuspended);

        var now = AdminEditEndpoints.EditTime(clock);
        var audits = new List<AdminAuditEntry>();
        Participant? participant = null;
        ParticipantSuspension.Change? change = null;
        var failed = await WriteAsync(db, unitOfWork, audits, AdminReportCopy.Changed, async ct =>
        {
            var held = await HoldAsync(db, opened, act.IfMatch, ct);
            if (!string.Equals(held.Person?.Sub, participantId, StringComparison.Ordinal))
                throw new StaleReportException();

            participant = await db.Participants.FirstOrDefaultAsync(p => p.Id == person.Id && p.DeletedAt == null, ct)
                          ?? throw new StaleReportException();
            change = await suspension.SuspendAsync(participant, reason, now, ct, reportedListing: opened.Listing?.Id)
                     ?? throw new StaleReportException();
            RequireSettled(change.Reports, opened.Report);

            var correlationId = Guid.NewGuid();
            audits.Add(AdminEditEndpoints.Audit(
                context, act.Principal, act.ActorEmail, recorder, fieldPolicy, "Participant", participant.Id,
                change.Before, change.VersionBefore, change.After, change.VersionAfter, correlationId, now));
            foreach (var report in change.Reports)
            {
                audits.Add(AdminEditEndpoints.ReportAudit(
                    context, act.Principal, act.ActorEmail, recorder, fieldPolicy, report, correlationId, now));
            }
        }, cancellationToken);
        if (failed is not null)
            return failed;

        // T18 (E6.6): the person's kept credential checks stop on this copy at once.
        context.RequestServices.GetRequiredService<Dealoware.Api.Auth.CallerCheck>().DropParticipant(participant!.Id);
        suspension.Committed(participant, change!);
        return await AnswerAsync(context, db, fieldPolicy, act.Principal, id, cancellationToken);
    }

    // ---- Remove the listing: the intent, then the removal -----------------------------

    /// <summary>What a removal would do now, and the confirm token it needs. Nothing changes; no audit row.</summary>
    private static async Task<IResult> RemovalIntentAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        var (act, refusal) = Begin(context, fieldPolicy, FieldClass.ReportStatus, FieldClass.ListingRemovalReason);
        if (act is null)
            return refusal!;
        var (opened, notNow) = await CheckRemovalAsync(db, id, act.IfMatch, cancellationToken);
        if (opened is null)
            return notNow!;

        var plan = await PlanAsync(db, opened, cancellationToken);
        var now = clock.UtcNow;
        var raw = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var token = AdminDeleteConfirmToken.Create(HashToken(raw), act.SessionId, RemovalType, id, plan.Hash(), now);

        // One live token per report per session: a new intent replaces the earlier ones. Tokens that
        // have run out are let go of here too, as the console's other intents do.
        await db.AdminDeleteConfirmTokens
            .Where(t => (t.SessionId == act.SessionId && t.EntityType == RemovalType && t.EntityId == id) || t.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        db.AdminDeleteConfirmTokens.Add(token);
        await db.SaveChangesAsync(cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["negotiationsEnded"] = plan.Negotiations.Count,
            ["offersCancelled"] = plan.Offers.Count,
            ["dealsKept"] = plan.DealsKept,
            ["confirmToken"] = raw,
            ["expiresAt"] = token.ExpiresAt
        });
    }

    private static async Task<IResult> RemoveAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        ListingRemoval removal,
        ReportSettlement settlement,
        CancellationToken cancellationToken)
    {
        var (act, refusal) = Begin(
            context, fieldPolicy,
            FieldClass.ReportStatus, FieldClass.ListingRemovalReason, FieldClass.NegotiationStatus, FieldClass.OfferStatus);
        if (act is null)
            return refusal!;

        // The confirm token comes in its header only, as the console's delete takes it.
        var presented = context.Request.Headers[AdminDeleteEndpoints.ConfirmTokenHeader];
        if (presented.Count == 0 || presented.All(string.IsNullOrWhiteSpace))
            return AdminDeny.PreconditionRequiredResult();
        var raw = presented.Count == 1 ? presented[0]!.Trim() : string.Empty;
        if (!TokenShape().IsMatch(raw))
            return AdminDeny.BadRequestResult();

        var body = await ReadTextsAsync(context.Request, [ReasonKey], cancellationToken);
        if (body is null)
            return AdminDeny.BadRequestResult();
        if (!TryReason(body, Artifact.RemovalReasonMax, out var reason, out var fault))
            return fault!;

        var (opened, notNow) = await CheckRemovalAsync(db, id, act.IfMatch, cancellationToken);
        if (opened is null)
            return notNow!;

        var asked = clock.UtcNow;
        var tokenHash = HashToken(raw);
        var token = await db.AdminDeleteConfirmTokens.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
        if (token is null || !token.IsUsableBy(act.SessionId, RemovalType, id, asked))
            return TokenInvalidResult();

        var now = AdminEditEndpoints.EditTime(clock);
        var listingId = opened.Listing!.Id;
        var audits = new List<AdminAuditEntry>();
        IReadOnlyList<ReportSettlement.Settled> settled = [];
        var failed = await WriteAsync(db, unitOfWork, audits, AdminReportCopy.RemovalChanged, async ct =>
        {
            // The token first: two confirms of one token remove once.
            var used = await db.AdminDeleteConfirmTokens
                .Where(t => t.Id == token.Id && t.SessionId == act.SessionId && t.ConsumedAt == null && t.ExpiresAt > asked)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, asked), ct);
            if (used != 1)
                throw new TokenUsedException();

            // Then every row the removal ends, held in the lock order and read again: the operator
            // was shown exactly these.
            var held = await HoldAsync(db, opened, act.IfMatch, ct);
            await LiveNegotiations(db, listingId).ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), ct);
            await OpenOffers(db, listingId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, o => o.Version), ct);
            var plan = await PlanAsync(db, held, ct);
            if (!string.Equals(plan.Hash(), token.CascadeHash, StringComparison.Ordinal))
                throw new StaleReportException();

            var listing = await db.Artifacts.FirstOrDefaultAsync(a => a.Id == listingId && a.DeletedAt == null, ct)
                          ?? throw new StaleReportException();
            var version = listing.Version;
            var outcome = await removal.ByOperatorAsync(listing, reason, now, ct) ?? throw new StaleReportException();
            if (outcome.Negotiations.Ended.Count != plan.Negotiations.Count || outcome.OffersCancelled != plan.Offers.Count)
                throw new StaleReportException();

            settled = await settlement.SettleTargetAsync(Report.KindListing, opened.Report.SubjectId, Report.Removed, now, ct);
            RequireSettled(settled, opened.Report);
            Audit(listing, version, plan, outcome);
        }, cancellationToken);
        if (failed is not null)
            return failed;

        settlement.Committed(settled);
        return await AnswerAsync(context, db, fieldPolicy, act.Principal, id, cancellationToken);

        // The listing, with the reason; each negotiation ended and each offer cancelled; each report
        // settled: all tied by one correlation ID.
        void Audit(Artifact listing, uint version, RemovalPlan plan, ListingRemoval.Outcome outcome)
        {
            var correlationId = Guid.NewGuid();
            void Row(
                string type, Guid rowId, Dictionary<FieldClass, object?> before, uint versionBefore,
                Dictionary<FieldClass, object?> after, uint versionAfter, string action = AdminAuditActions.EntityEdit)
                => audits.Add(AdminEditEndpoints.Audit(
                    context, act.Principal, act.ActorEmail, recorder, fieldPolicy, type, rowId,
                    before, versionBefore, after, versionAfter, correlationId, now, action));

            Row(
                "Artifact", listing.Id,
                new() { [FieldClass.ListingRemovalReason] = null, [FieldClass.SoftDeletedAt] = null }, version,
                new() { [FieldClass.ListingRemovalReason] = listing.RemovalReason, [FieldClass.SoftDeletedAt] = listing.DeletedAt }, listing.Version,
                AdminAuditActions.EntityDelete);
            var expired = outcome.Negotiations.Expired.ToHashSet();
            foreach (var n in plan.Negotiations)
            {
                Row(
                    "Negotiation", n.Id,
                    new() { [FieldClass.NegotiationStatus] = n.Status.ToString() }, n.Version,
                    new() { [FieldClass.NegotiationStatus] = (expired.Contains(n.Id) ? NegotiationStatus.Expired : NegotiationStatus.Closed).ToString() },
                    n.Version + 1);
            }

            foreach (var o in plan.Offers)
            {
                Row(
                    "Offer", o.Id,
                    new() { [FieldClass.OfferStatus] = nameof(OfferStatus.Open) }, o.Version,
                    new() { [FieldClass.OfferStatus] = nameof(OfferStatus.Cancelled) }, o.Version + 1);
            }

            foreach (var report in settled)
            {
                audits.Add(AdminEditEndpoints.ReportAudit(
                    context, act.Principal, act.ActorEmail, recorder, fieldPolicy, report, correlationId, now));
            }
        }
    }

    // ---- What a removal ends -----------------------------------------------------------

    /// <summary>One live negotiation of the listing, as read.</summary>
    private sealed record NegotiationRow(Guid Id, uint Version, NegotiationStatus Status, DateTimeOffset? EndsAt, DateTimeOffset? UpdatedAt);

    /// <summary>One open offer about the listing, as read.</summary>
    private sealed record OfferRow(Guid Id, uint Version, DateTimeOffset? UpdatedAt);

    /// <summary>What the removal ends and cancels now, and how many deals stay.</summary>
    private sealed record RemovalPlan(
        Guid ReportId, ReportedListing Listing, List<NegotiationRow> Negotiations, List<OfferRow> Offers, int DealsKept)
    {
        /// <summary>
        /// SHA-256 of the listing, its live negotiations and their open offers, with their versions
        /// and states: equal hashes mean the same rows in the same state.
        /// </summary>
        public string Hash()
        {
            var parts = new List<string>
            {
                RemovalType,
                ReportId.ToString("N"),
                Listing.Id.ToString("N"),
                Number(Listing.Version),
                Listing.OwnerSub,
                Instant(Listing.DeletedAt),
                Number(DealsKept),
                Number(Negotiations.Count)
            };
            foreach (var n in Negotiations)
                parts.AddRange([n.Id.ToString("N"), Number(n.Version), Number((int)n.Status), Instant(n.EndsAt), Instant(n.UpdatedAt)]);
            foreach (var o in Offers)
                parts.AddRange([o.Id.ToString("N"), Number(o.Version), Instant(o.UpdatedAt)]);
            var text = string.Concat(parts.Select(p => $"{Number(p.Length)}:{p};"));
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }

        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>To the microsecond, what PostgreSQL keeps of a time.</summary>
        private static string Instant(DateTimeOffset? at) => at is { } time ? Number(time.UtcTicks / 10) : "-";
    }

    /// <summary>The rows <see cref="INegotiationRepository.EndLiveNegotiationsOfListingAsync"/> ends.</summary>
    private static IQueryable<Negotiation> LiveNegotiations(DealowareDbContext db, Guid listingId)
        => db.Negotiations.Where(n => n.ArtifactId == listingId
                                      && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                                      && n.DeletedAt == null);

    /// <summary>The rows <see cref="IOfferRepository.CancelOpenOffersOfListingAsync"/> cancels.</summary>
    private static IQueryable<Offer> OpenOffers(DealowareDbContext db, Guid listingId)
        => db.Offers.Where(o => o.Status == OfferStatus.Open
                                && o.DeletedAt == null
                                && db.Negotiations.Any(n => n.Id == o.NegotiationId && n.ArtifactId == listingId));

    private static async Task<RemovalPlan> PlanAsync(DealowareDbContext db, Opened opened, CancellationToken cancellationToken)
    {
        var listing = opened.Listing!;
        var negotiations = await LiveNegotiations(db, listing.Id).AsNoTracking()
            .Select(n => new NegotiationRow(n.Id, n.Version, n.Status, n.EndsAt, n.UpdatedAt))
            .ToListAsync(cancellationToken);
        var offers = await OpenOffers(db, listing.Id).AsNoTracking()
            .Select(o => new OfferRow(o.Id, o.Version, o.UpdatedAt))
            .ToListAsync(cancellationToken);
        var deals = await db.Negotiations.AsNoTracking()
            .CountAsync(n => n.ArtifactId == listing.Id && n.Status == NegotiationStatus.Agreed && n.DeletedAt == null, cancellationToken);
        return new RemovalPlan(
            opened.Report.Id, listing, negotiations.OrderBy(n => n.Id).ToList(), offers.OrderBy(o => o.Id).ToList(), deals);
    }

    // ---- The report with what its actions act on ----------------------------------------

    private sealed record ReportedListing(
        Guid Id, string OwnerSub, uint Version, ListingStatus StoredStatus, DateTimeOffset? DeletedAt, string? Name);

    private sealed record Person(
        Guid Id, string Sub, string? DisplayName, bool IsActive, uint Version, DateTimeOffset? DeletedAt);

    /// <summary>
    /// A report as stored, the listing it is about (null for a participant's), and the person a
    /// suspension from it would suspend: the reported participant, or the listing's owner now.
    /// </summary>
    private sealed record Opened(Report Report, ReportedListing? Listing, Person? Person)
    {
        public string Token => AdminEditToken.For(
            Report,
            Listing is { } l ? new AdminEditToken.ReportedListing(l.Id, l.Version, l.DeletedAt, l.OwnerSub) : null,
            Person is { } p ? new AdminEditToken.ReportedPerson(p.Id, p.Version, p.IsActive, p.DeletedAt) : null);
    }

    private static async Task<Opened?> OpenAsync(DealowareDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var report = await db.Reports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (report is null)
            return null;
        var listings = ListingIdOf(report) is { } listingId ? await ListingsAsync(db, [listingId], cancellationToken) : [];
        var sub = SuspendableOf(report, listings.Values.FirstOrDefault());
        return OpenedOf(report, listings, sub is null ? [] : await PeopleAsync(db, [sub], cancellationToken));
    }

    /// <summary>The person a suspension from this report would suspend: the reported participant, or the listing's owner now.</summary>
    private static string? SuspendableOf(Report report, ReportedListing? listing)
        => report.SubjectKind == Report.KindParticipant ? report.SubjectId : listing?.OwnerSub;

    /// <summary>A report with what its actions act on, from rows already read.</summary>
    private static Opened OpenedOf(
        Report report, Dictionary<Guid, ReportedListing> listings, Dictionary<string, Person> people)
    {
        var listing = ListingIdOf(report) is { } listingId ? listings.GetValueOrDefault(listingId) : null;
        return new Opened(report, listing, SuspendableOf(report, listing) is { } sub ? people.GetValueOrDefault(sub) : null);
    }

    /// <summary>The ID of the listing a report is about; null for a participant's report.</summary>
    private static Guid? ListingIdOf(Report report)
        => report.SubjectKind == Report.KindListing && Guid.TryParseExact(report.SubjectId, "D", out var id) ? id : null;

    private static async Task<Dictionary<Guid, ReportedListing>> ListingsAsync(
        DealowareDbContext db, List<Guid> ids, CancellationToken cancellationToken)
        => ids.Count == 0
            ? []
            : await db.Artifacts.AsNoTracking()
                .Where(a => ids.Contains(a.Id))
                .Select(a => new ReportedListing(
                    a.Id, a.OwnerParticipantId, a.Version, a.StoredStatus, a.DeletedAt,
                    a.Entities.OrderBy(e => e.Id).Select(e => e.Name).FirstOrDefault()))
                .ToDictionaryAsync(l => l.Id, cancellationToken);

    private static async Task<Dictionary<string, Person>> PeopleAsync(
        DealowareDbContext db, List<string> subs, CancellationToken cancellationToken)
        => subs.Count == 0
            ? []
            : await db.Participants.AsNoTracking()
                .Where(p => subs.Contains(p.Sub))
                .Select(p => new Person(p.Id, p.Sub, p.DisplayName, p.IsActive, p.Version, p.DeletedAt))
                .ToDictionaryAsync(p => p.Sub, StringComparer.Ordinal, cancellationToken);

    /// <summary>What the page's reports name, read once for the page: listings, people, and each target's open reports.</summary>
    private sealed record Related(
        Dictionary<Guid, ReportedListing> Listings,
        Dictionary<string, Person> People,
        Dictionary<(string Kind, string Subject), int> OpenReports);

    private static async Task<Related> RelatedAsync(DealowareDbContext db, List<Report> page, CancellationToken cancellationToken)
    {
        var listings = await ListingsAsync(
            db, page.Select(ListingIdOf).OfType<Guid>().Distinct().ToList(), cancellationToken);
        var people = await PeopleAsync(
            db,
            page.SelectMany(r => new[] { r.ReporterSub, r.SubjectOwnerSub, r.SubjectKind == Report.KindParticipant ? r.SubjectId : null })
                .Concat(listings.Values.Select(l => l.OwnerSub))
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList(),
            cancellationToken);
        var subjects = page.Select(r => r.SubjectId).Distinct(StringComparer.Ordinal).ToList();
        var counts = subjects.Count == 0
            ? []
            : await db.Reports.AsNoTracking()
                .Where(r => r.Status == Report.Open && subjects.Contains(r.SubjectId))
                .GroupBy(r => new { r.SubjectKind, r.SubjectId })
                .Select(g => new { g.Key.SubjectKind, g.Key.SubjectId, Count = g.Count() })
                .ToListAsync(cancellationToken);
        return new Related(listings, people, counts.ToDictionary(c => (c.SubjectKind, c.SubjectId), c => c.Count));
    }

    // ---- The projection: each value through the field policy -------------------------------

    private static Dictionary<string, object?> Project(
        Report report, Related related, IFieldPolicy policy, FieldPrincipal principal, FieldAction action)
    {
        bool Can(FieldClass field)
            => AdminReadProjection.Can(policy, principal, field, action, FieldResourceContext.ForSelfProfile(string.Empty));

        // A person as the queue shows them: the record's ID (for its page), the sub, the name, and
        // the state now. A row that is not there reads as removed.
        Dictionary<string, object?> PersonOf(string sub)
        {
            var person = related.People.GetValueOrDefault(sub);
            var dto = new Dictionary<string, object?> { ["id"] = person?.Id, ["participantId"] = sub };
            if (Can(FieldClass.DisplayName))
                dto["name"] = person?.DisplayName;
            if (Can(FieldClass.ParticipantActive) && Can(FieldClass.SoftDeletedAt))
                dto["state"] = person is null || person.DeletedAt is not null ? "Removed" : person.IsActive ? "Active" : "Suspended";
            return dto;
        }

        var item = new Dictionary<string, object?> { ["id"] = report.Id, ["kind"] = report.SubjectKind };
        if (Can(FieldClass.ReportStatus))
            item["status"] = report.Status;
        if (Can(FieldClass.EntityCreatedAt))
        {
            item["createdAt"] = report.CreatedAt;
            item["decidedAt"] = report.DecidedAt;
        }

        if (report.SubjectKind == Report.KindParticipant)
        {
            item["target"] = PersonOf(report.SubjectId);
        }
        else
        {
            var listing = ListingIdOf(report) is { } listingId ? related.Listings.GetValueOrDefault(listingId) : null;
            var target = new Dictionary<string, object?> { ["id"] = report.SubjectId };
            if (Can(FieldClass.ArtifactName))
                target["name"] = listing?.Name;
            if (Can(FieldClass.SoftDeletedAt))
                target["state"] = (listing is null || listing.DeletedAt is not null ? ListingStatus.Removed : listing.StoredStatus).ToString();
            item["target"] = target;
            if (Can(FieldClass.ArtifactOwnerParticipantId))
            {
                var owner = listing?.OwnerSub ?? report.SubjectOwnerSub;
                item["owner"] = owner is null ? null : PersonOf(owner);
                // Both, when the listing changed hands since the report.
                if (report.SubjectOwnerSub is { } atReport && !string.Equals(atReport, owner, StringComparison.Ordinal))
                    item["ownerAtReport"] = PersonOf(atReport);
            }
        }

        if (Can(FieldClass.ReportReason))
            item["reason"] = report.Reason;
        if (Can(FieldClass.ReportReporter))
            item["reporter"] = PersonOf(report.ReporterSub);
        if (Can(FieldClass.ReportStatus))
            item["openReports"] = related.OpenReports.GetValueOrDefault((report.SubjectKind, report.SubjectId));
        return item;
    }

    // ---- What every action starts and ends with -------------------------------------------

    /// <summary>Who acts, and on which state.</summary>
    private sealed record Act(FieldPrincipal Principal, string ActorEmail, Guid SessionId, string IfMatch);

    /// <summary>
    /// The checks every action starts with, before the body and the database: the Core owner and
    /// their session (401); no query string, so no token and no text in an address (400); the
    /// <c>If-Match</c> (428, 400); the policy's Write on each class the action writes (400).
    /// </summary>
    private static (Act? Act, IResult? Refusal) Begin(HttpContext context, IFieldPolicy fieldPolicy, params FieldClass[] writes)
    {
        var email = context.User.FindFirstValue(ClaimTypes.Email)
                    ?? context.User.FindFirstValue(ClaimTypes.Name)
                    ?? string.Empty;
        if (string.IsNullOrEmpty(email)
            || !context.User.IsInRole(AdminSessionMiddleware.CoreOwnerRole)
            || !Guid.TryParse(context.Request.Cookies[AdminSessionCookie.Name], out var sessionId)
            || sessionId == Guid.Empty)
        {
            return (null, AdminDeny.UnauthorizedResult());
        }

        if (context.Request.QueryString.HasValue)
            return (null, AdminDeny.BadRequestResult());
        switch (AdminEditToken.Read(context.Request, out var ifMatch))
        {
            case AdminEditToken.Presented.Missing:
                return (null, AdminDeny.PreconditionRequiredResult());
            case AdminEditToken.Presented.Malformed:
                return (null, AdminDeny.BadRequestResult());
        }

        var principal = AdminReadProjection.CoreOwnerFrom(context);
        var resource = FieldResourceContext.ForSelfProfile(string.Empty);
        return writes.All(field => fieldPolicy.Evaluate(principal, field, FieldAction.Write, resource))
            ? (new Act(principal, email, sessionId, ifMatch), null)
            : (null, AdminDeny.BadRequestResult());
    }

    /// <summary>
    /// The body's members, each named once, one of <paramref name="allowed"/>, and a text or null;
    /// null when it is anything else: the generic 400.
    /// </summary>
    private static async Task<Dictionary<string, string?>?> ReadTextsAsync(
        HttpRequest request, IReadOnlyCollection<string> allowed, CancellationToken cancellationToken)
    {
        using var body = await AdminEditEndpoints.ReadBodyAsync(request, cancellationToken);
        if (body is null || body.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var texts = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var property in body.RootElement.EnumerateObject())
        {
            if (!allowed.Contains(property.Name)
                || property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                || !texts.TryAdd(property.Name, property.Value.GetString()))
            {
                return null;
            }
        }

        return texts;
    }

    /// <summary>The operator's reason, trimmed, its line breaks kept; or the 400 that names its fault.</summary>
    private static bool TryReason(Dictionary<string, string?> body, int max, out string reason, out IResult? fault)
    {
        reason = body.GetValueOrDefault(ReasonKey)?.Trim() ?? string.Empty;
        // Both reasons are at most 500 characters, as the participant edit's sentence says.
        var message = reason.Length == 0 ? AdminEditCopy.ReasonRequired
            : reason.Length > max ? AdminEditCopy.ReasonTooLong
            : StoredText.HasNul(reason) ? AdminEditCopy.ReasonHasNul
            : null;
        fault = message is null
            ? null
            : AdminDeny.ValidationResult(new Dictionary<string, string> { [ReasonKey] = message });
        return fault is null;
    }

    /// <summary>The report, open and as the operator read it: 404, or 409 when decided or changed since.</summary>
    private static async Task<(Opened? Opened, IResult? Refusal)> CheckAsync(
        DealowareDbContext db, Guid id, string ifMatch, CancellationToken cancellationToken)
    {
        if (await OpenAsync(db, id, cancellationToken) is not { } opened)
            return (null, AdminDeny.NotFoundResult());
        if (opened.Report.Status != Report.Open)
            return (null, ConflictResult(AdminReportCopy.Decided));
        return AdminEditToken.Matches(ifMatch, opened.Token)
            ? (opened, null)
            : (null, ConflictResult(AdminReportCopy.Changed));
    }

    /// <summary><see cref="CheckAsync"/> for a removal: of a listing's report only (400), its listing not removed (409).</summary>
    private static async Task<(Opened? Opened, IResult? Refusal)> CheckRemovalAsync(
        DealowareDbContext db, Guid id, string ifMatch, CancellationToken cancellationToken)
    {
        var (opened, refusal) = await CheckAsync(db, id, ifMatch, cancellationToken);
        if (opened is null)
            return (null, refusal);
        if (opened.Report.SubjectKind != Report.KindListing)
            return (null, AdminDeny.BadRequestResult());
        return opened.Listing is { DeletedAt: null }
            ? (opened, null)
            : (null, ConflictResult(AdminReportCopy.ListingRemoved));
    }

    /// <summary>
    /// Inside the transaction: holds the participant's row, then the listing's (each its version set
    /// to itself), then reads everything again; anything but the state the <c>If-Match</c> names
    /// stops the action. The report's own row is held last, by its settling, which takes it only
    /// while open and at the version read.
    /// </summary>
    private static async Task<Opened> HoldAsync(DealowareDbContext db, Opened opened, string ifMatch, CancellationToken ct)
    {
        if (opened.Person is { } person)
        {
            var personId = person.Id;
            await db.Participants.Where(p => p.Id == personId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version), ct);
        }

        if (opened.Listing is { } listing)
        {
            var listingId = listing.Id;
            await db.Artifacts.Where(a => a.Id == listingId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), ct);
        }

        return await OpenAsync(db, opened.Report.Id, ct) is { } held && AdminEditToken.Matches(ifMatch, held.Token)
            ? held
            : throw new StaleReportException();
    }

    /// <summary>The report acted on is among those settled, from the version read; otherwise it was decided first.</summary>
    private static void RequireSettled(IReadOnlyList<ReportSettlement.Settled> settled, Report report)
    {
        if (!settled.Any(s => s.ReportId == report.Id && s.VersionBefore == report.Version))
            throw new StaleReportException();
    }

    /// <summary>A row is no longer as the operator read it: another write landed first.</summary>
    private sealed class StaleReportException : Exception;

    /// <summary>The confirm token was used meanwhile, or ran out.</summary>
    private sealed class TokenUsedException : Exception;

    /// <summary>
    /// The action and its audit rows in one transaction. Null when it committed; otherwise the 409,
    /// with nothing written: a row changed, the token was used, or PostgreSQL stopped the
    /// transaction because it collided with another.
    /// </summary>
    private static async Task<IResult?> WriteAsync(
        DealowareDbContext db,
        IAdminAuditUnitOfWork unitOfWork,
        IReadOnlyList<AdminAuditEntry> audits,
        string changed,
        Func<CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.ExecutePairedAsync(writeAsync, audits, cancellationToken);
            return null;
        }
        catch (TokenUsedException)
        {
            db.ChangeTracker.Clear();
            return TokenInvalidResult();
        }
        catch (Exception ex) when (ex is StaleReportException or DbUpdateConcurrencyException
                                   || DatabaseErrors.IsTransactionCollision(ex))
        {
            db.ChangeTracker.Clear();
            return ConflictResult(changed);
        }
    }

    /// <summary>After an action: the report as its detail gives it now, with its new token.</summary>
    private static async Task<IResult> AnswerAsync(
        HttpContext context, DealowareDbContext db, IFieldPolicy fieldPolicy, FieldPrincipal principal, Guid id, CancellationToken cancellationToken)
        => AdminReadEndpoints.DetailResult(context, await ReadAsync(db, fieldPolicy, principal, id, cancellationToken));

    private static IResult ConflictResult(string message)
        => Results.Json(new { error = AdminDeny.GenericConflict, message }, statusCode: StatusCodes.Status409Conflict);

    private static IResult TokenInvalidResult()
        => Results.Json(
            new { error = AdminDeleteCopy.TokenInvalidError, message = AdminReportCopy.TokenInvalid },
            statusCode: StatusCodes.Status409Conflict);

    private static string HashToken(string raw)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(raw)));

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenShape();
}
