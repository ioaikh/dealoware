using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dealoware.Api.Moves;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Reports;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T24 (A3, task document 3.8), T23 (A2, task document 3.10): the operator's removal of a listing with
/// a reason its owner reads, in two steps, for its two callers: a report about it
/// (<see cref="AdminReportEndpoints"/>) and the listing's own page
/// (<see cref="AdminListingRemovalEndpoints"/>). The intent says what the removal would end and gives a
/// confirm token bound to exactly those rows; the removal takes the token once, holds the rows in the
/// lock order (the listing, its negotiations, their offers, the reports last), and removes only when
/// they are still the ones the operator was shown. Every open report about the listing is settled.
/// <para>
/// Each caller has a kind of token of its own (<see cref="FromReport"/>, <see cref="FromListing"/>), so
/// one made for a report removes nothing from a listing's page, nor the other way round. The caller
/// checks who asks and the state in <c>If-Match</c>, before the transaction and again on the rows held.
/// </para>
/// </summary>
internal sealed partial class AdminListingRemoval
{
    /// <summary>The confirm token's kind for a removal from a report, in place of the delete's table names.</summary>
    public const string FromReport = "report-removal";

    /// <summary>The confirm token's kind for a removal from the listing's own page.</summary>
    public const string FromListing = "listing-removal";

    private readonly DealowareDbContext _db;
    private readonly IFieldPolicy _fieldPolicy;
    private readonly IAdminAuditUnitOfWork _unitOfWork;
    private readonly IAdminAuditRecorder _recorder;
    private readonly IAdminClock _clock;
    private readonly ListingRemoval _removal;
    private readonly ReportSettlement _settlement;

    public AdminListingRemoval(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        ListingRemoval removal,
        ReportSettlement settlement)
    {
        _db = db;
        _fieldPolicy = fieldPolicy;
        _unitOfWork = unitOfWork;
        _recorder = recorder;
        _clock = clock;
        _removal = removal;
        _settlement = settlement;
    }

    /// <summary>The listing to remove, as read.</summary>
    public sealed record Target(Guid Id, string OwnerSub, uint Version, DateTimeOffset? DeletedAt);

    /// <summary>What the caller's removal starts from: the kind of its token, and the ID in its address.</summary>
    public readonly record struct Origin(string TokenType, Guid Id);

    // ---- The intent ------------------------------------------------------------------------

    /// <summary>What a removal would do now, and the confirm token it needs. Nothing changes; no audit row.</summary>
    public async Task<IResult> IntentAsync(
        HttpContext context, AdminReportEndpoints.Act act, Origin origin, Target target, CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(origin, target, cancellationToken);
        var now = _clock.UtcNow;
        var raw = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var token = AdminDeleteConfirmToken.Create(HashToken(raw), act.SessionId, origin.TokenType, origin.Id, plan.Hash(), now);

        // One live token per record per session: a new intent replaces the earlier ones. Tokens that
        // have run out are let go of here too, as the console's other intents do.
        await _db.AdminDeleteConfirmTokens
            .Where(t => (t.SessionId == act.SessionId && t.EntityType == origin.TokenType && t.EntityId == origin.Id) || t.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        _db.AdminDeleteConfirmTokens.Add(token);
        await _db.SaveChangesAsync(cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new Dictionary<string, object?>
        {
            ["id"] = origin.Id,
            ["negotiationsEnded"] = plan.Negotiations.Count,
            ["offersCancelled"] = plan.Offers.Count,
            ["dealsKept"] = plan.DealsKept,
            ["confirmToken"] = raw,
            ["expiresAt"] = token.ExpiresAt
        });
    }

    // ---- The removal -----------------------------------------------------------------------

    /// <summary>What the removal's request brings beside its <c>If-Match</c>: the confirm token and the reason.</summary>
    public sealed record Confirmed(string RawToken, string Reason);

    /// <summary>
    /// The confirm token, which comes in its header only, as the console's delete takes it (428 without,
    /// 400 in another shape), and the reason (400 that names its fault).
    /// </summary>
    public static async Task<(Confirmed? Confirmed, IResult? Refusal)> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var presented = request.Headers[AdminDeleteEndpoints.ConfirmTokenHeader];
        if (presented.Count == 0 || presented.All(string.IsNullOrWhiteSpace))
            return (null, AdminDeny.PreconditionRequiredResult());
        var raw = presented.Count == 1 ? presented[0]!.Trim() : string.Empty;
        if (!TokenShape().IsMatch(raw))
            return (null, AdminDeny.BadRequestResult());

        var body = await AdminReportEndpoints.ReadTextsAsync(request, [AdminReportEndpoints.ReasonKey], cancellationToken);
        if (body is null)
            return (null, AdminDeny.BadRequestResult());
        return AdminReportEndpoints.TryReason(body, Artifact.RemovalReasonMax, out var reason, out var fault)
            ? (new Confirmed(raw, reason), null)
            : (null, fault);
    }

    /// <summary>
    /// Removes the listing, with its audit rows, in one transaction; null when it is done, otherwise the
    /// 409 with nothing written.
    /// </summary>
    /// <param name="holdAsync">
    /// Inside the transaction: holds the caller's rows, the listing's among them, and gives the listing as
    /// it is; throws <see cref="AdminReportEndpoints.StaleReportException"/> when anything is not as the
    /// <c>If-Match</c> names it.
    /// </param>
    /// <param name="requireSettled">What must be true of the reports settled; throws the same otherwise.</param>
    public async Task<IResult?> RemoveAsync(
        HttpContext context,
        AdminReportEndpoints.Act act,
        Origin origin,
        Guid listingId,
        Confirmed confirmed,
        Func<CancellationToken, Task<Target>> holdAsync,
        Action<IReadOnlyList<ReportSettlement.Settled>>? requireSettled,
        CancellationToken cancellationToken)
    {
        var asked = _clock.UtcNow;
        var tokenHash = HashToken(confirmed.RawToken);
        var token = await _db.AdminDeleteConfirmTokens.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
        if (token is null || !token.IsUsableBy(act.SessionId, origin.TokenType, origin.Id, asked))
            return AdminReportEndpoints.TokenInvalidResult();

        var now = AdminEditEndpoints.EditTime(_clock);
        var audits = new List<AdminAuditEntry>();
        IReadOnlyList<ReportSettlement.Settled> settled = [];
        var failed = await AdminReportEndpoints.WriteAsync(_db, _unitOfWork, audits, AdminReportCopy.RemovalChanged, async ct =>
        {
            // The token first: two confirms of one token remove once.
            var used = await _db.AdminDeleteConfirmTokens
                .Where(t => t.Id == token.Id && t.SessionId == act.SessionId && t.ConsumedAt == null && t.ExpiresAt > asked)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, asked), ct);
            if (used != 1)
                throw new AdminReportEndpoints.TokenUsedException();

            // Then every row the removal ends, held in the lock order and read again: the operator
            // was shown exactly these.
            var held = await holdAsync(ct);
            await LiveNegotiations(listingId).ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), ct);
            await OpenOffers(listingId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, o => o.Version), ct);
            var plan = await PlanAsync(origin, held, ct);
            if (!string.Equals(plan.Hash(), token.CascadeHash, StringComparison.Ordinal))
                throw new AdminReportEndpoints.StaleReportException();

            var listing = await _db.Artifacts.FirstOrDefaultAsync(a => a.Id == listingId && a.DeletedAt == null, ct)
                          ?? throw new AdminReportEndpoints.StaleReportException();
            var version = listing.Version;
            var outcome = await _removal.ByOperatorAsync(listing, confirmed.Reason, now, ct) ?? throw new AdminReportEndpoints.StaleReportException();
            if (outcome.Negotiations.Ended.Count != plan.Negotiations.Count || outcome.OffersCancelled != plan.Offers.Count)
                throw new AdminReportEndpoints.StaleReportException();

            settled = await _settlement.SettleTargetAsync(Report.KindListing, listingId.ToString("D"), Report.Removed, now, ct);
            requireSettled?.Invoke(settled);
            audits.AddRange(Audits(context, act, now, listing, version, plan, outcome, settled));
        }, cancellationToken);
        if (failed is null)
            _settlement.Committed(settled);
        return failed;
    }

    /// <summary>
    /// The listing, with the reason; each negotiation ended and each offer cancelled; each report
    /// settled: all tied by one correlation ID.
    /// </summary>
    private IEnumerable<AdminAuditEntry> Audits(
        HttpContext context,
        AdminReportEndpoints.Act act,
        DateTimeOffset now,
        Artifact listing,
        uint version,
        Plan plan,
        ListingRemoval.Outcome outcome,
        IReadOnlyList<ReportSettlement.Settled> settled)
    {
        var correlationId = Guid.NewGuid();
        AdminAuditEntry Row(
            string type, Guid rowId, Dictionary<FieldClass, object?> before, uint versionBefore,
            Dictionary<FieldClass, object?> after, uint versionAfter, string action = AdminAuditActions.EntityEdit)
            => AdminEditEndpoints.Audit(
                context, act.Principal, act.ActorEmail, _recorder, _fieldPolicy, type, rowId,
                before, versionBefore, after, versionAfter, correlationId, now, action);

        yield return Row(
            "Artifact", listing.Id,
            new() { [FieldClass.ListingRemovalReason] = null, [FieldClass.SoftDeletedAt] = null }, version,
            new() { [FieldClass.ListingRemovalReason] = listing.RemovalReason, [FieldClass.SoftDeletedAt] = listing.DeletedAt }, listing.Version,
            AdminAuditActions.EntityDelete);
        var expired = outcome.Negotiations.Expired.ToHashSet();
        foreach (var n in plan.Negotiations)
        {
            yield return Row(
                "Negotiation", n.Id,
                new() { [FieldClass.NegotiationStatus] = n.Status.ToString() }, n.Version,
                new() { [FieldClass.NegotiationStatus] = (expired.Contains(n.Id) ? NegotiationStatus.Expired : NegotiationStatus.Closed).ToString() },
                n.Version + 1);
        }

        foreach (var o in plan.Offers)
        {
            yield return Row(
                "Offer", o.Id,
                new() { [FieldClass.OfferStatus] = nameof(OfferStatus.Open) }, o.Version,
                new() { [FieldClass.OfferStatus] = nameof(OfferStatus.Cancelled) }, o.Version + 1);
        }

        foreach (var report in settled)
        {
            yield return AdminEditEndpoints.ReportAudit(
                context, act.Principal, act.ActorEmail, _recorder, _fieldPolicy, report, correlationId, now);
        }
    }

    // ---- What a removal ends -----------------------------------------------------------

    /// <summary>One live negotiation of the listing, as read.</summary>
    private sealed record NegotiationRow(Guid Id, uint Version, NegotiationStatus Status, DateTimeOffset? EndsAt, DateTimeOffset? UpdatedAt);

    /// <summary>One open offer about the listing, as read.</summary>
    private sealed record OfferRow(Guid Id, uint Version, DateTimeOffset? UpdatedAt);

    /// <summary>What the removal ends and cancels now, and how many deals stay.</summary>
    private sealed record Plan(Origin Origin, Target Listing, List<NegotiationRow> Negotiations, List<OfferRow> Offers, int DealsKept)
    {
        /// <summary>
        /// SHA-256 of the listing, its live negotiations and their open offers, with their versions
        /// and states: equal hashes mean the same rows in the same state.
        /// </summary>
        public string Hash()
        {
            var parts = new List<string>
            {
                Origin.TokenType,
                Origin.Id.ToString("N"),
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
    private IQueryable<Negotiation> LiveNegotiations(Guid listingId)
        => _db.Negotiations.Where(n => n.ArtifactId == listingId
                                       && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                                       && n.DeletedAt == null);

    /// <summary>The rows <see cref="IOfferRepository.CancelOpenOffersOfListingAsync"/> cancels.</summary>
    private IQueryable<Offer> OpenOffers(Guid listingId)
        => _db.Offers.Where(o => o.Status == OfferStatus.Open
                                 && o.DeletedAt == null
                                 && _db.Negotiations.Any(n => n.Id == o.NegotiationId && n.ArtifactId == listingId));

    private async Task<Plan> PlanAsync(Origin origin, Target listing, CancellationToken cancellationToken)
    {
        var negotiations = await LiveNegotiations(listing.Id).AsNoTracking()
            .Select(n => new NegotiationRow(n.Id, n.Version, n.Status, n.EndsAt, n.UpdatedAt))
            .ToListAsync(cancellationToken);
        var offers = await OpenOffers(listing.Id).AsNoTracking()
            .Select(o => new OfferRow(o.Id, o.Version, o.UpdatedAt))
            .ToListAsync(cancellationToken);
        var deals = await _db.Negotiations.AsNoTracking()
            .CountAsync(n => n.ArtifactId == listing.Id && n.Status == NegotiationStatus.Agreed && n.DeletedAt == null, cancellationToken);
        return new Plan(origin, listing, negotiations.OrderBy(n => n.Id).ToList(), offers.OrderBy(o => o.Id).ToList(), deals);
    }

    private static string HashToken(string raw)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(raw)));

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenShape();
}
