using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Endpoints;
using Dealoware.Application.FieldChecks;
using Dealoware.Application.Prohibited;
using Dealoware.Domain;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// The Core owner's edit API (A7 Step 9): <c>PATCH /admin/api/{type}/{id}</c>
/// for participants, artifacts, negotiations and offers. Behind the signed-in
/// session, and, as every PATCH under /admin, behind the Origin gate and the
/// anti-forgery token of <see cref="AdminSessionMiddleware"/>. The edit page
/// is a later piece.
/// <para>
/// What can be written is what the field policy lets the Core owner write
/// (no second list of permissions) and this API has a path for: a
/// participant's display name and active flag (E1, E2), the flag with the
/// <c>reason</c> of the suspension or the reinstatement (T24), and own listing
/// limit (T10, spec §8.4); an artifact's
/// subject name and description and its owner (E3 to E5); a negotiation's
/// end time, and Open to Closed or Expired (E6 to E8); an offer's Open to
/// Cancelled (E12). An offer's amount, currency and terms are never written:
/// what a party sent stays as sent. Accepted, Declined, Withdrawn and
/// Superseded are never set here.
/// </para>
/// <para>
/// Replies: 200 with the record as the detail read gives it and its new
/// <c>ETag</c>; 428 without <c>If-Match</c>; 409 when the record is not as
/// the <c>If-Match</c> says (<see cref="AdminEditToken"/>); 404 for no record
/// or a soft-deleted one; the generic 400 for everything else that is
/// refused (a field that is not editable, a change that is not allowed, a
/// request that cannot be read, a value of the wrong JSON type), always the
/// same body, with no word about the record's state; the same 400 with a
/// <c>fields</c> map when a value breaks a rule (<see cref="AdminEditCopy"/>).
/// One exception to "a value of the wrong JSON type": a listing limit, the
/// participant's <c>listingLimitOverride</c> here and the setting's
/// <c>value</c> (<see cref="AdminEngineSettingsEndpoints"/>), gets its rule's
/// sentence for any value that is not one, text and true included (T10 spec
/// §8.3, §8.4; tests T10-25, T10-26).
/// </para>
/// <para>
/// Expired is final even before the status says so: a negotiation whose end
/// time has passed is not given a new end time and is not closed, though its
/// stored status is still Open; it can only be expired.
/// </para>
/// <para>
/// A write never saves over a change it did not see. The engine's party
/// actions (accept, decline, counter, withdraw, close, a profile update)
/// leave <c>Version</c> alone, so <c>Version</c> is not enough. Each write is
/// therefore checked twice against the state it was prepared for: the
/// <c>If-Match</c> token covers that state, and inside the write's
/// transaction every row about to be written is first claimed with an update
/// that matches only if the row is still exactly as it was read
/// (<see cref="ClaimAsync"/>). A party action that lands in between makes
/// the claim match nothing: 409, nothing written, no audit row.
/// </para>
/// <para>
/// Every write moves <c>Version</c> on each row it changes, and is paired
/// with its audit rows in one transaction
/// (<see cref="IAdminAuditUnitOfWork"/>): action <c>entity_edit</c>, before
/// and after of the fields the request named plus the version, through the
/// field policy. Closing or expiring a negotiation cancels its open offers
/// in that transaction (not its soft-deleted ones, which no admin write
/// touches); each cancelled offer has its own audit row, tied to the
/// negotiation's by a correlation id.
/// </para>
/// <para>
/// A PostgreSQL deadlock or serialization failure in the write's transaction
/// is answered like any other collision: 409, nothing written.
/// </para>
/// </summary>
public static partial class AdminEditEndpoints
{
    /// <summary>Largest request body read. The longest legal body is two texts of 4096 characters.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public const int MaxDisplayNameLength = 256;

    /// <summary>
    /// Names the artifact's subject entity that <c>name</c> and
    /// <c>description</c> are for. Needed when the artifact has more than one.
    /// It addresses a row; it is not a field.
    /// </summary>
    public const string EntityIdKey = "entityId";

    /// <summary>T24 (task document 3.8): a report's entity type in the audit log.</summary>
    public const string ReportEntityType = "Report";

    /// <summary>
    /// A body key: the field class the policy is asked about, and whether this
    /// API has a path that writes it. A key outside the table, a key with no
    /// path and a key the policy refuses all get the same reply.
    /// </summary>
    internal sealed record Key(FieldClass Field, bool HasEditPath = false);

    private static Dictionary<string, Key> Keys(params (string Name, Key Key)[] own)
    {
        var keys = new Dictionary<string, Key>(StringComparer.Ordinal)
        {
            ["createdAt"] = new(FieldClass.EntityCreatedAt),
            ["updatedAt"] = new(FieldClass.EntityCreatedAt),
            ["deletedAt"] = new(FieldClass.SoftDeletedAt),
            ["version"] = new(FieldClass.EntityVersion)
        };
        foreach (var (name, key) in own)
            keys[name] = key;
        return keys;
    }

    private static readonly Dictionary<string, Key> ParticipantKeys = Keys(
        ("displayName", new(FieldClass.DisplayName, HasEditPath: true)),
        ("isActive", new(FieldClass.ParticipantActive, HasEditPath: true)),
        ("reason", new(FieldClass.ParticipantSuspensionReason, HasEditPath: true)),
        ("listingLimitOverride", new(FieldClass.ParticipantListingLimit, HasEditPath: true)),
        ("loginEmail", new(FieldClass.LoginEmail)),
        ("contactEmail", new(FieldClass.ContactEmail)));

    private static readonly Dictionary<string, Key> ArtifactKeys = Keys(
        ("name", new(FieldClass.ArtifactName, HasEditPath: true)),
        ("description", new(FieldClass.ArtifactDescription, HasEditPath: true)),
        ("ownerParticipantId", new(FieldClass.ArtifactOwnerParticipantId, HasEditPath: true)));

    private static readonly Dictionary<string, Key> NegotiationKeys = Keys(
        ("status", new(FieldClass.NegotiationStatus, HasEditPath: true)),
        ("endsAt", new(FieldClass.NegotiationEndsAt, HasEditPath: true)),
        ("partyAParticipantId", new(FieldClass.NegotiationPartyA)),
        ("partyBParticipantId", new(FieldClass.NegotiationPartyB)),
        ("artifactId", new(FieldClass.NegotiationArtifactId)));

    private static readonly Dictionary<string, Key> OfferKeys = Keys(
        ("status", new(FieldClass.OfferStatus, HasEditPath: true)),
        ("amount", new(FieldClass.OfferAmount)),
        ("currency", new(FieldClass.OfferCurrency)),
        ("terms", new(FieldClass.OfferTerms)),
        ("negotiationId", new(FieldClass.OfferNegotiationId)));

    public static void MapAdminEditEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/admin/api")
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);

        api.MapPatch("/participants/{id:guid}", PatchParticipant).WithName("AdminPatchParticipant");
        api.MapPatch("/artifacts/{id:guid}", PatchArtifact).WithName("AdminPatchArtifact");
        api.MapPatch("/negotiations/{id:guid}", PatchNegotiation).WithName("AdminPatchNegotiation");
        api.MapPatch("/offers/{id:guid}", PatchOffer).WithName("AdminPatchOffer");
    }

    // ---- Participant: E1 isActive, E2 displayName, T10 listingLimitOverride ---

    private static async Task<IResult> PatchParticipant(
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
        var (request, refusal) = await ReadRequestAsync(context, fieldPolicy, ParticipantKeys, cancellationToken);
        if (request is null)
            return refusal!;

        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        string? displayName = null;
        if (request.Fields.TryGetValue("displayName", out var displayNameValue))
        {
            if (!TryOptionalText(displayNameValue, out displayName))
                return AdminDeny.BadRequestResult();
            if (displayName is { Length: > MaxDisplayNameLength })
                errors["displayName"] = AdminEditCopy.DisplayNameTooLong;
            else if (StoredText.HasNul(displayName))
                errors["displayName"] = AdminEditCopy.DisplayNameHasNul;
            else if (string.IsNullOrWhiteSpace(displayName))
                displayName = null;
        }

        bool? isActive = null;
        if (request.Fields.TryGetValue("isActive", out var isActiveValue))
        {
            switch (isActiveValue.ValueKind)
            {
                case JsonValueKind.True or JsonValueKind.False:
                    isActive = isActiveValue.GetBoolean();
                    break;
                case JsonValueKind.Null:
                    errors["isActive"] = AdminEditCopy.ActiveNotChosen;
                    break;
                default:
                    return AdminDeny.BadRequestResult();
            }
        }

        // T24 (task document 3.1): the reason of a suspension or a reinstatement, trimmed, its line
        // breaks kept. Whether one is needed is known once the participant is read.
        string? reason = null;
        if (request.Fields.TryGetValue("reason", out var reasonValue))
        {
            if (!TryOptionalText(reasonValue, out reason))
                return AdminDeny.BadRequestResult();
            reason = reason?.Trim();
            if (reason is { Length: > Domain.Participants.Participant.SuspensionReasonMax })
                errors["reason"] = AdminEditCopy.ReasonTooLong;
            else if (StoredText.HasNul(reason))
                errors["reason"] = AdminEditCopy.ReasonHasNul;
        }

        // T10 (spec §8.4): null, or a whole number from 1 to 10,000. Any other value gets the
        // rule's sentence: 0 is not a stop for one participant (that is suspension).
        int? listingLimit = null;
        if (request.Fields.TryGetValue("listingLimitOverride", out var listingLimitValue)
            && !TryListingLimitOverride(listingLimitValue, out listingLimit))
        {
            errors["listingLimitOverride"] = AdminEditCopy.ListingLimitOverrideInvalid;
        }

        if (errors.Count > 0)
            return AdminDeny.ValidationResult(errors);

        var participant = await db.Participants
            .FirstOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, cancellationToken);
        if (participant is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(participant)))
            return AdminDeny.ConflictResult();

        // T24 (task document 4.1): a reason is required when the state changes, and refused when it
        // does not.
        var stateChanges = isActive is { } chosen && chosen != participant.IsActive;
        if (stateChanges ? string.IsNullOrEmpty(reason) : request.Has("reason"))
        {
            return AdminDeny.ValidationResult(new Dictionary<string, string>
            {
                ["reason"] = stateChanges ? AdminEditCopy.ReasonRequired : AdminEditCopy.ReasonWithoutChange
            });
        }

        // The row as this write was prepared against it.
        var version = participant.Version;
        var wasActive = participant.IsActive;
        var hadDisplayName = participant.DisplayName;
        var wasUpdatedAt = participant.UpdatedAt;

        // The participant's claim and token do not cover the override: only an admin write
        // changes it, and every admin write moves the version they cover (spec §8.4). T24: a
        // change of the state has an audit row of its own, so it is not among these.
        Dictionary<FieldClass, object?> Values()
        {
            var values = Named(
                request,
                ("displayName", FieldClass.DisplayName, participant.DisplayName),
                ("isActive", FieldClass.ParticipantActive, participant.IsActive),
                ("listingLimitOverride", FieldClass.ParticipantListingLimit, participant.ListingLimitOverride));
            if (stateChanges)
                values.Remove(FieldClass.ParticipantActive);
            return values;
        }

        var before = Values();
        if (request.Has("displayName"))
            participant.UpdateDisplayName(displayName);
        if (request.Has("listingLimitOverride"))
            participant.SetListingLimitOverride(listingLimit);

        var after = Values();
        var othersChange = !Same(before, after);
        if (!stateChanges && !othersChange)
            return NoChanges(db);

        var now = EditTime(clock);
        if (!stateChanges)
            participant.MarkEdited(now);

        // T24 (task document 3.1): the suspension or the reinstatement runs inside the transaction,
        // after the claim, and writes the first row; the other fields changed by the same save go in
        // a second one. A suspension settles the open reports about the participant (3.8), each with
        // a row of its own. More than one row: all tied by one correlation ID.
        var audits = new List<AdminAuditEntry>(2);
        ParticipantSuspension.Change? change = null;
        var written = false;
        var saved = await SaveAsync(
            context,
            db,
            unitOfWork,
            audits,
            async ct =>
            {
                await ClaimAsync(
                    db.Participants
                        .Where(p => p.Id == id
                                    && p.DeletedAt == null
                                    && p.Version == version
                                    && p.IsActive == wasActive
                                    && p.DisplayName == hadDisplayName
                                    && p.UpdatedAt == wasUpdatedAt)
                        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version), ct));

                if (stateChanges)
                {
                    change = (isActive == true
                                 ? suspension.Reinstate(participant, reason!, now)
                                 : await suspension.SuspendAsync(participant, reason!, now, ct))
                             ?? throw new StaleEditException();
                }

                var correlationId = change is not null && (othersChange || change.Reports.Count > 0) ? Guid.NewGuid() : (Guid?)null;
                if (change is not null)
                {
                    audits.Add(Audit(
                        context, request, recorder, fieldPolicy, "Participant", participant.Id,
                        change.Before, change.VersionBefore, change.After, change.VersionAfter, correlationId, now));
                }

                if (othersChange)
                {
                    audits.Add(Audit(
                        context, request, recorder, fieldPolicy, "Participant", participant.Id,
                        before, version, after, participant.Version, correlationId, now));
                }

                foreach (var report in change?.Reports ?? [])
                    audits.Add(ReportAudit(context, request.Principal, request.ActorEmail, recorder, fieldPolicy, report, correlationId, now));
            },
            () =>
            {
                written = true;
                return AdminReadEndpoints.ReadParticipantAsync(
                    db, fieldPolicy, request.Principal, id, includeDeleted: false, cancellationToken);
            },
            cancellationToken);

        // T18 (E6.6, task document §2.8): a suspended participant's kept credential checks stop
        // on this copy at once, after the write (other copies within 50 seconds). A drop after a
        // write that failed only costs a full check.
        if (isActive == false && wasActive)
            context.RequestServices.GetRequiredService<Dealoware.Api.Auth.CallerCheck>().DropParticipant(participant.Id);
        if (change is not null && written)
            suspension.Committed(participant, change);

        return saved;
    }

    // ---- Artifact: E3 name, E4 description, E5 owner ------------------------

    private static async Task<IResult> PatchArtifact(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        IStrategyCopyRepository strategyCopies,
        ProhibitedListCheck prohibitedList,
        FieldCheckRunner fieldCheck,
        FieldTermIntake proposals,
        TimeProvider engineClock,
        CancellationToken cancellationToken)
    {
        var (request, refusal) = await ReadRequestAsync(
            context, fieldPolicy, ArtifactKeys, cancellationToken, addressKey: EntityIdKey);
        if (request is null)
            return refusal!;

        var editsSubject = request.Has("name") || request.Has("description");
        Guid? entityId = null;
        if (request.Address is { } address)
        {
            // An address with nothing to write there, or one that is not an id.
            if (!editsSubject
                || address.ValueKind != JsonValueKind.String
                || !Guid.TryParse(address.GetString(), out var parsedEntityId))
            {
                return AdminDeny.BadRequestResult();
            }

            entityId = parsedEntityId;
        }

        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        string? name = null;
        if (request.Fields.TryGetValue("name", out var nameValue))
        {
            if (!TryOptionalText(nameValue, out name))
                return AdminDeny.BadRequestResult();
            name = name?.Trim();
            if (string.IsNullOrEmpty(name))
                errors["name"] = AdminEditCopy.NameRequired;
            else if (name.Length > SubjectEntity.MaxTextLength)
                errors["name"] = AdminEditCopy.NameTooLong;
            else if (StoredText.HasNul(name))
                errors["name"] = AdminEditCopy.NameHasNul;
        }

        string? description = null;
        if (request.Fields.TryGetValue("description", out var descriptionValue))
        {
            if (!TryOptionalText(descriptionValue, out description))
                return AdminDeny.BadRequestResult();
            if (description is { Length: > SubjectEntity.MaxTextLength })
                errors["description"] = AdminEditCopy.DescriptionTooLong;
            else if (StoredText.HasNul(description))
                errors["description"] = AdminEditCopy.DescriptionHasNul;
        }

        string? ownerText = null;
        if (request.Fields.TryGetValue("ownerParticipantId", out var ownerValue))
        {
            if (!TryOptionalText(ownerValue, out ownerText))
                return AdminDeny.BadRequestResult();
            ownerText = ownerText?.Trim();
            if (string.IsNullOrEmpty(ownerText))
                errors["ownerParticipantId"] = AdminEditCopy.OwnerNotChosen;
        }

        if (errors.Count > 0)
            return AdminDeny.ValidationResult(errors);

        var artifact = await db.Artifacts
            .Include(a => a.Entities)
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);
        if (artifact is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(artifact)))
            return AdminDeny.ConflictResult();

        // Which subject entity: the one named, or the only one. Never a guess.
        SubjectEntity? subject = null;
        if (editsSubject)
        {
            subject = entityId is { } wanted
                ? artifact.Entities.FirstOrDefault(e => e.Id == wanted)
                : artifact.Entities.Count == 1 ? artifact.Entities[0] : null;
            if (subject is null)
                return AdminDeny.BadRequestResult();
        }

        // E5: an existing participant that is not soft-deleted, by Sub or by id.
        string? newOwnerSub = null;
        // A text holding U+0000 names no participant (and PostgreSQL could not look it up): the
        // answer is the one for any participant that does not exist.
        if (StoredText.HasNul(ownerText))
            return AdminDeny.BadRequestResult();
        if (ownerText is not null)
        {
            var owners = db.Participants.AsNoTracking().Where(p => p.DeletedAt == null);
            owners = Guid.TryParse(ownerText, out var ownerId)
                ? owners.Where(p => p.Sub == ownerText || p.Id == ownerId)
                : owners.Where(p => p.Sub == ownerText);
            newOwnerSub = await owners.Select(p => p.Sub).FirstOrDefaultAsync(cancellationToken);
            if (newOwnerSub is null)
                return AdminDeny.BadRequestResult();
        }

        // T61 (task document 2.5): the field check of the new texts, before the transaction, each
        // only when it differs from the stored one. A doubt passes: a hold waits for the operator,
        // whose edit this is.
        var newTexts = new List<CheckedText>();
        if (request.Has("name") && name != subject!.Name)
            newTexts.Add(new CheckedText(FieldKinds.Subject, "name", name!));
        if (request.Has("description") && !string.IsNullOrWhiteSpace(description) && description != subject!.Description)
            newTexts.Add(new CheckedText(FieldKinds.Description, "description", description));
        // T23 (task document 3.7): the prohibited list just before it, on the same texts; a word that
        // only holds passes too.
        var listed = await prohibitedList.CheckAsync(newTexts, cancellationToken);
        if (listed.IsRefused)
        {
            prohibitedList.Log(ArtifactEndpoints.ListingName(id), listed);
            db.ChangeTracker.Clear();
            return AdminDeny.ValidationResult(
                listed.Refusals.DistinctBy(r => r.Field).ToDictionary(r => r.Field, _ => AdminEditCopy.TextHasProhibitedWord));
        }

        var check = await fieldCheck.CheckAsync(new FieldCheckRequest(newTexts), cancellationToken);
        if (check.IsRefused)
        {
            db.ChangeTracker.Clear();
            await proposals.KeepAsync(check);
            return AdminDeny.ValidationResult(check.Refusals.ToDictionary(r => r.Field, FieldCheckRefusal));
        }

        var version = artifact.Version;
        var hadOwner = artifact.OwnerParticipantId;
        var wasUpdatedAt = artifact.UpdatedAt;
        var subjectId = subject?.Id;
        var hadName = subject?.Name;
        var hadDescription = subject?.Description;

        Dictionary<FieldClass, object?> Values() => Named(
            request,
            ("name", FieldClass.ArtifactName, subject?.Name),
            ("description", FieldClass.ArtifactDescription, subject?.Description),
            ("ownerParticipantId", FieldClass.ArtifactOwnerParticipantId, artifact.OwnerParticipantId));

        var before = Values();
        if (request.Has("name") && !subject!.UpdateName(name!))
            return Refuse(db);
        if (request.Has("description") && !subject!.UpdateDescription(description))
            return Refuse(db);
        if (newOwnerSub is not null)
            artifact.ReassignOwner(newOwnerSub);

        var after = Values();
        if (Same(before, after))
            return NoChanges(db);

        var now = EditTime(clock);
        // T18: a name or a description changed leaves the stored sizes for the refill pass.
        artifact.MarkEdited(now, contentChanged: request.Has("name") || request.Has("description"));
        var audit = Audit(
            context, request, recorder, fieldPolicy, "Artifact", artifact.Id,
            before, version, after, artifact.Version, correlationId: null, now);

        var saved = await SaveAsync(
            context,
            db,
            unitOfWork,
            [audit],
            async ct =>
            {
                await ClaimAsync(
                    db.Artifacts
                        .Where(a => a.Id == id
                                    && a.DeletedAt == null
                                    && a.Version == version
                                    && a.OwnerParticipantId == hadOwner
                                    && a.UpdatedAt == wasUpdatedAt)
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), ct));

                // T13 (spec §11.3, decision 91): after the claim on the listing row, which every
                // start, accept and removal also takes, so neither can change what is read here
                // before the commit. A Reserved listing, or one with stored negotiations that
                // are Open or Paused and not soft-deleted (a lapsed Open one counts until
                // something expires it), is refused: nothing written, no audit row. Only a move
                // to another owner: naming the current owner moves nothing and is not refused.
                if (newOwnerSub is not null && !string.Equals(newOwnerSub, hadOwner, StringComparison.Ordinal))
                {
                    if (artifact.Status == ListingStatus.Reserved)
                        throw new OwnerMoveRefusedException(AdminEditCopy.OwnerMoveReserved);
                    var live = await db.Negotiations.CountAsync(
                        n => n.ArtifactId == id
                             && n.DeletedAt == null
                             && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused),
                        ct);
                    if (live > 0)
                        throw new OwnerMoveRefusedException(AdminEditCopy.OwnerMoveLive(live));
                }

                if (subjectId is { } entity)
                {
                    await ClaimAsync(
                        db.SubjectEntities
                            .Where(e => e.Id == entity && e.Name == hadName && e.Description == hadDescription)
                            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Name, e => e.Name), ct));

                    // T11 (spec §9.3): the names and the descriptions texts, made again from
                    // all of the listing's entities, in this transaction. Their row is attached
                    // as the listing's own, unread, and only those two are set on it: the
                    // properties text, whose properties are not loaded here, is never written.
                    var searchText = ArtifactSearchText.ForListing(artifact.Id);
                    db.Attach(searchText);
                    searchText.SetNamesAndDescriptions(artifact.Entities);
                }

                // The new owner is still there as the write lands.
                if (newOwnerSub is not null
                    && !await db.Participants.AnyAsync(p => p.Sub == newOwnerSub && p.DeletedAt == null, ct))
                {
                    throw new StaleEditException();
                }

                // T21c (task document 2.4, 2.8): a move to another owner detaches the old owner's
                // live copy of a strategy on the listing (owner-moved), last, after the listing's
                // claim, so an attach or a copy edit on the listing queues on that row: one that
                // committed first is detached here, one that waited finds the listing no longer
                // its caller's. The copy's time is read from the engine's clock every copy time
                // comes from, once the listing is held, cut to the microsecond. Nothing else of
                // the move changes: its answer and its audit row are as built. The privacy policy
                // is not asked, on purpose: the operator (CoreOwner) may not write
                // StrategyAttachment, and 2.7's table gives this detach to the move itself, not to
                // the operator (task document 2.7, 5.4).
                if (newOwnerSub is not null && !string.Equals(newOwnerSub, hadOwner, StringComparison.Ordinal))
                {
                    await strategyCopies.DetachLiveAsync(
                        hadOwner,
                        StrategyTargetKind.Listing,
                        id,
                        AttachedStrategy.ReasonOwnerMoved,
                        StrategyRules.ToStoredInstant(engineClock.GetUtcNow()),
                        ct);
                }
            },
            () => AdminReadEndpoints.ReadArtifactAsync(
                db, fieldPolicy, request.Principal, id, includeDeleted: false, cancellationToken),
            cancellationToken);
        // T61 (2.7): a word the AI model proposed waits for the operator, whatever became of the edit.
        await proposals.KeepAsync(check);
        return saved;
    }

    /// <summary>T61: the fixed sentence of a refused text; the text and the word are not repeated (Spec §5).</summary>
    private static string FieldCheckRefusal(FieldRefusal refusal) => refusal.Reason switch
    {
        FieldCheckReasons.ContactDetails => AdminEditCopy.TextHasContactDetails,
        FieldCheckReasons.RefusedWord => AdminEditCopy.TextHasRefusedWord,
        _ => AdminEditCopy.TextNotAccepted
    };

    // ---- Negotiation: E6 endsAt, E7 Open or Paused to Closed, E8 Open to Expired ------

    private static async Task<IResult> PatchNegotiation(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        var (request, refusal) = await ReadRequestAsync(context, fieldPolicy, NegotiationKeys, cancellationToken);
        if (request is null)
            return refusal!;

        // The only statuses the owner sets: Closed and Expired. Asked for
        // anything else (Open again, an offer's status, a made-up one): refused.
        NegotiationStatus? wantedStatus = null;
        if (request.Fields.TryGetValue("status", out var statusValue))
        {
            wantedStatus = Text(statusValue) switch
            {
                nameof(NegotiationStatus.Closed) => NegotiationStatus.Closed,
                nameof(NegotiationStatus.Expired) => NegotiationStatus.Expired,
                _ => null
            };
            if (wantedStatus is null)
                return AdminDeny.BadRequestResult();
        }

        DateTimeOffset? endsAt = null;
        if (request.Fields.TryGetValue("endsAt", out var endsAtValue))
        {
            if (endsAtValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return AdminDeny.BadRequestResult();
            if (!TryInstant(endsAtValue, out endsAt))
            {
                return AdminDeny.ValidationResult(new Dictionary<string, string>
                {
                    ["endsAt"] = AdminEditCopy.EndsAtInvalid
                });
            }
        }

        // Its open offers come with it: closing or expiring cancels them, and
        // the token covers them. Soft-deleted offers are left out: no admin
        // write touches a soft-deleted row.
        var negotiation = await db.Negotiations
            .Include(n => n.Offers.Where(o => o.Status == OfferStatus.Open && o.DeletedAt == null))
            .FirstOrDefaultAsync(n => n.Id == id && n.DeletedAt == null, cancellationToken);
        if (negotiation is null)
            return AdminDeny.NotFoundResult();

        // By id: one fixed order for claiming the rows, so that two writers
        // after the same offers are less likely to end up waiting on each other.
        var openOffers = negotiation.Offers
            .Where(o => o.Status == OfferStatus.Open && o.DeletedAt == null)
            .OrderBy(o => o.Id)
            .ToList();
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(negotiation, openOffers)))
            return AdminDeny.ConflictResult();

        // Its end time has passed, so it has expired, though the stored status
        // still says Open (the engine writes Expired when a party next touches
        // it; this is the engine's clock, as that check uses). Expired is
        // final: no new end time, and not Closed. It can only be expired.
        if (negotiation.HasLapsed(DateTimeOffset.UtcNow)
            && (request.Has("endsAt") || wantedStatus == NegotiationStatus.Closed))
        {
            return Refuse(db);
        }

        var version = negotiation.Version;
        var wasStatus = negotiation.Status;
        var hadEndsAt = negotiation.EndsAt;
        var wasUpdatedAt = negotiation.UpdatedAt;
        var openAsRead = openOffers.Select(o => (o.Id, o.Version, o.UpdatedAt)).ToList();

        Dictionary<FieldClass, object?> Values() => Named(
            request,
            ("status", FieldClass.NegotiationStatus, negotiation.Status.ToString()),
            ("endsAt", FieldClass.NegotiationEndsAt, negotiation.EndsAt));

        var before = Values();
        if (request.Has("endsAt"))
        {
            // Not open: refused like any change that is not allowed, with no word about why.
            if (negotiation.Status != NegotiationStatus.Open)
                return Refuse(db);
            if (endsAt is { } end && negotiation.StartsAt is { } start && end <= start)
            {
                db.ChangeTracker.Clear();
                return AdminDeny.ValidationResult(new Dictionary<string, string>
                {
                    ["endsAt"] = AdminEditCopy.EndsAtNotAfterStart
                });
            }

            if (!negotiation.UpdateEndsAt(endsAt))
                return Refuse(db);
        }

        if (wantedStatus is { } wanted)
        {
            // Closing or expiring writes each open offer's status too, so the
            // policy must allow the owner that write as well.
            if (openOffers.Count > 0
                && !fieldPolicy.Evaluate(
                    request.Principal,
                    FieldClass.OfferStatus,
                    FieldAction.Write,
                    FieldResourceContext.ForNegotiation(negotiation.PartyAParticipantId, negotiation.PartyBParticipantId)))
            {
                return Refuse(db);
            }

            // T13 (spec §11.2): the operator closes an Open or a Paused negotiation, not lapsed
            // (refused above), and expires an Open one only. Agreed is refused as Closed and
            // Expired are. A Paused one's close cancels its frozen offers, loaded above with
            // the open ones, and keeps its PausedAt; the claim below holds its status as read.
            var allowed = wanted == NegotiationStatus.Closed
                ? negotiation.Status is NegotiationStatus.Open or NegotiationStatus.Paused
                : negotiation.Status == NegotiationStatus.Open;
            if (!allowed)
                return Refuse(db);

            // Both cancel the open offers loaded above. Closed and Expired are final.
            var done = wanted == NegotiationStatus.Closed ? negotiation.Close() : negotiation.Expire();
            if (!done || negotiation.Status != wanted)
                return Refuse(db);
        }

        var after = Values();
        if (Same(before, after))
            return NoChanges(db);

        var now = EditTime(clock);
        negotiation.MarkEdited(now);

        // One audit row for the negotiation and one for each offer the close
        // or expire cancelled, tied together.
        var cancelled = openOffers.Where(o => o.Status == OfferStatus.Cancelled).ToList();
        Guid? correlationId = wantedStatus is null ? null : Guid.NewGuid();
        var audits = new List<AdminAuditEntry>
        {
            Audit(
                context, request, recorder, fieldPolicy, "Negotiation", negotiation.Id,
                before, version, after, negotiation.Version, correlationId, now)
        };
        foreach (var offer in cancelled)
        {
            var offerVersion = offer.Version;
            offer.MarkEdited(now);
            audits.Add(Audit(
                context, request, recorder, fieldPolicy, "Offer", offer.Id,
                OfferStatusValues(OfferStatus.Open), offerVersion,
                OfferStatusValues(offer.Status), offer.Version, correlationId, now));

            // T16 (E3.7): the operator's close or expiry cancels it: a history entry, saved with
            // the audit rows in the same transaction.
            db.OfferHistory.Add(OfferHistoryEntry.Of(offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.OperatorActor, now));
        }

        return await SaveAsync(
            context,
            db,
            unitOfWork,
            audits,
            async ct =>
            {
                await ClaimAsync(
                    db.Negotiations
                        .Where(n => n.Id == id
                                    && n.DeletedAt == null
                                    && n.Version == version
                                    && n.Status == wasStatus
                                    && n.EndsAt == hadEndsAt
                                    && n.UpdatedAt == wasUpdatedAt)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), ct));
                if (wantedStatus is null)
                    return;

                // Each offer about to be cancelled is still open and untouched,
                // and no other open offer has appeared since they were read.
                foreach (var (offerId, offerVersion, offerUpdatedAt) in openAsRead)
                {
                    await ClaimAsync(
                        db.Offers
                            .Where(o => o.Id == offerId
                                        && o.Version == offerVersion
                                        && o.Status == OfferStatus.Open
                                        && o.UpdatedAt == offerUpdatedAt)
                            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, o => o.Version), ct));
                }

                var claimed = openAsRead.Select(o => o.Id).ToList();
                if (await db.Offers.AnyAsync(
                        o => o.NegotiationId == id
                             && o.Status == OfferStatus.Open
                             && o.DeletedAt == null
                             && !claimed.Contains(o.Id),
                        ct))
                {
                    throw new StaleEditException();
                }

                // T17 (E7.1): the events, staged once every row is claimed, so none is numbered
                // before its row is taken; saved with the change and the audit rows. A change of
                // the end time alone writes none.
                db.EngineEvents.Add(wantedStatus == NegotiationStatus.Closed
                    ? EngineEvent.Record(
                        EngineEvent.NegotiationClosed, now, EngineEvent.ActorOperator, negotiationId: id,
                        reason: EngineEvent.ReasonOperator)
                    : EngineEvent.Record(EngineEvent.NegotiationExpired, now, EngineEvent.ActorOperator, negotiationId: id));
                foreach (var offer in cancelled)
                {
                    db.EngineEvents.Add(EngineEvent.Record(
                        EngineEvent.OfferCancelled, now, EngineEvent.ActorOperator, negotiationId: id, offerId: offer.Id,
                        reason: EngineEvent.ReasonOperator, amount: offer.Amount, currency: offer.Currency));
                }
            },
            () => AdminReadEndpoints.ReadNegotiationAsync(
                db, fieldPolicy, request.Principal, id, includeDeleted: false, cancellationToken),
            cancellationToken);
    }

    // ---- Offer: E12 Open to Cancelled, and nothing else ---------------------

    private static async Task<IResult> PatchOffer(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        // Amount, currency and terms never get past this: the policy refuses the write.
        var (request, refusal) = await ReadRequestAsync(context, fieldPolicy, OfferKeys, cancellationToken);
        if (request is null)
            return refusal!;

        // The owner's one offer change. Accepted, Declined, Withdrawn and
        // Superseded are the parties' to set, never the owner's.
        if (!request.Fields.TryGetValue("status", out var statusValue)
            || Text(statusValue) != nameof(OfferStatus.Cancelled))
        {
            return AdminDeny.BadRequestResult();
        }

        var offer = await db.Offers.FirstOrDefaultAsync(o => o.Id == id && o.DeletedAt == null, cancellationToken);
        if (offer is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(offer)))
            return AdminDeny.ConflictResult();

        var version = offer.Version;
        var wasStatus = offer.Status;
        var wasUpdatedAt = offer.UpdatedAt;

        // T13 (spec §11.2): a frozen offer, in a Paused negotiation, is not cancelled one by
        // one: the negotiation's close cancels it, or a reopen thaws it.
        var negotiationId = offer.NegotiationId;
        var negotiationStatus = await db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId)
            .Select(n => (NegotiationStatus?)n.Status)
            .FirstOrDefaultAsync(cancellationToken);
        if (negotiationStatus == NegotiationStatus.Paused)
            return Refuse(db);

        // Only from Open. Every other status is final.
        if (!offer.Cancel())
            return Refuse(db);

        var now = EditTime(clock);
        offer.MarkEdited(now);

        // T16 (E3.7): the operator's correction, a history entry with the offer's values as sent,
        // saved with the audit row in the same transaction.
        db.OfferHistory.Add(OfferHistoryEntry.Of(offer, OfferHistoryEntry.OperatorCorrection, OfferHistoryEntry.OperatorActor, now));
        var audit = Audit(
            context, request, recorder, fieldPolicy, "Offer", offer.Id,
            OfferStatusValues(wasStatus), version, OfferStatusValues(offer.Status), offer.Version,
            correlationId: null, now);

        return await SaveAsync(
            context,
            db,
            unitOfWork,
            [audit],
            async ct =>
            {
                // T13 (spec §11.2): its negotiation first, while Open and not soft-deleted (spec
                // §2), then the offer (R6), so a pause or a soft delete that lands between the read
                // and this write makes the cancel lose (409).
                await ClaimAsync(
                    db.Negotiations
                        .Where(n => n.Id == negotiationId && n.Status == NegotiationStatus.Open && n.DeletedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), ct));
                await ClaimAsync(
                    db.Offers
                        .Where(o => o.Id == id
                                    && o.DeletedAt == null
                                    && o.Version == version
                                    && o.Status == wasStatus
                                    && o.UpdatedAt == wasUpdatedAt)
                        .ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, o => o.Version), ct));

                // T15 (E3.8): the cancelled offer gives back its maker's open-offer slot, in the
                // same transaction, so the maker can place a new offer in the negotiation.
                await db.OfferOpenSlots
                    .Where(s => s.ReleasedAt == null && s.OfferId == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(slot => slot.ReleasedAt, now), ct);

                // T17 (E7.1): the operator's cancel, staged after both claims.
                db.EngineEvents.Add(EngineEvent.Record(
                    EngineEvent.OfferCancelled, now, EngineEvent.ActorOperator, negotiationId: negotiationId, offerId: id,
                    reason: EngineEvent.ReasonOperator, amount: offer.Amount, currency: offer.Currency));
            },
            () => AdminReadEndpoints.ReadOfferAsync(
                db, fieldPolicy, request.Principal, id, includeDeleted: false, cancellationToken),
            cancellationToken);
    }

    // ---- The request ---------------------------------------------------------

    internal sealed record EditRequest(
        FieldPrincipal Principal,
        string ActorEmail,
        string IfMatch,
        IReadOnlyDictionary<string, JsonElement> Fields,
        JsonElement? Address)
    {
        public bool Has(string key) => Fields.ContainsKey(key);
    }

    /// <summary>
    /// The checks every edit starts with, in this order: the Core owner; the
    /// <c>If-Match</c>; a JSON object; then each key, which must be in the
    /// table, be writable by the policy, and have an edit path. Nothing is
    /// read from the database before these pass.
    /// </summary>
    internal static async Task<(EditRequest? Request, IResult? Refusal)> ReadRequestAsync(
        HttpContext context,
        IFieldPolicy fieldPolicy,
        IReadOnlyDictionary<string, Key> keys,
        CancellationToken cancellationToken,
        string? addressKey = null)
    {
        var email = context.User.FindFirstValue(ClaimTypes.Email)
                    ?? context.User.FindFirstValue(ClaimTypes.Name)
                    ?? string.Empty;
        if (string.IsNullOrEmpty(email) || !context.User.IsInRole(AdminSessionMiddleware.CoreOwnerRole))
            return (null, AdminDeny.UnauthorizedResult());

        switch (AdminEditToken.Read(context.Request, out var ifMatch))
        {
            case AdminEditToken.Presented.Missing:
                return (null, AdminDeny.PreconditionRequiredResult());
            case AdminEditToken.Presented.Malformed:
                return (null, AdminDeny.BadRequestResult());
        }

        using var body = await ReadBodyAsync(context.Request, cancellationToken);
        if (body is null || body.RootElement.ValueKind != JsonValueKind.Object)
            return (null, AdminDeny.BadRequestResult());

        var principal = AdminReadProjection.CoreOwnerFrom(context);
        var resource = FieldResourceContext.ForSelfProfile(string.Empty);
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        JsonElement? address = null;
        foreach (var property in body.RootElement.EnumerateObject())
        {
            if (addressKey is not null && property.NameEquals(addressKey))
            {
                if (address is not null)
                    return (null, AdminDeny.BadRequestResult());
                address = property.Value.Clone();
                continue;
            }

            // The policy is asked about every key it has a class for, path or no path.
            if (fields.ContainsKey(property.Name)
                || !keys.TryGetValue(property.Name, out var key)
                || !fieldPolicy.Evaluate(principal, key.Field, FieldAction.Write, resource)
                || !key.HasEditPath)
            {
                return (null, AdminDeny.BadRequestResult());
            }

            fields[property.Name] = property.Value.Clone();
        }

        if (fields.Count == 0 && address is null)
        {
            return (null, AdminDeny.ValidationResult(new Dictionary<string, string>
            {
                [AdminEditCopy.FormKey] = AdminEditCopy.NoChanges
            }));
        }

        return (new EditRequest(principal, email, ifMatch, fields, address), null);
    }

    /// <summary>
    /// The body as one JSON document, or null when it is over <paramref name="maxBytes"/> (by
    /// default <see cref="MaxBodyBytes"/>), not JSON, deeper than four levels, or holds a text that
    /// cannot be read. T63c: the platform defaults' API reads its larger bodies through it too.
    /// </summary>
    internal static async Task<JsonDocument?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken, int maxBytes = MaxBodyBytes)
    {
        if (request.ContentLength is { } length && length > maxBytes)
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
                new JsonDocumentOptions { MaxDepth = 4 });
        }
        catch (JsonException)
        {
            return null;
        }

        if (!EveryTextReadable(document.RootElement))
        {
            document.Dispose();
            return null;
        }

        return document;
    }

    /// <summary>
    /// False when a name or text in the body cannot be read as a .NET string: a lone surrogate
    /// (<c>"\ud800"</c>) parses, but reading it throws. Refused as a body that is not JSON, as
    /// the engine's other routes refuse it when they bind their bodies, not a 500.
    /// </summary>
    private static bool EveryTextReadable(JsonElement element)
    {
        try
        {
            Read(element);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        static void Read(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        _ = property.Name;
                        Read(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        Read(item);
                    break;
                case JsonValueKind.String:
                    _ = element.GetString();
                    break;
            }
        }
    }

    private static string? Text(JsonElement value)
        => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A text or null. False for any other kind of value.</summary>
    private static bool TryOptionalText(JsonElement value, out string? text)
    {
        text = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.String)
            return false;
        text = value.GetString();
        return true;
    }

    /// <summary>
    /// A time or null, from a JSON text or null. The time is ISO 8601 with its offset (<c>Z</c> or
    /// <c>+hh:mm</c>), so it is one instant whatever the server's own zone; in
    /// the years 1900 to 2999, as the list filters keep dates; cut to the
    /// millisecond, which every store keeps whole.
    /// </summary>
    private static bool TryInstant(JsonElement value, out DateTimeOffset? at)
    {
        at = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (!WithOffset().IsMatch(value.GetString()!)
            || !value.TryGetDateTimeOffset(out var parsed)
            || parsed.Year is < 1900 or > 2999)
        {
            return false;
        }

        at = ToMillisecond(parsed);
        return true;
    }

    [GeneratedRegex("(Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex WithOffset();

    private static DateTimeOffset ToMillisecond(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    /// <summary>The time of this edit, for the rows and their audit rows alike.</summary>
    internal static DateTimeOffset EditTime(IAdminClock clock) => ToMillisecond(clock.UtcNow);

    /// <summary>
    /// A listing limit as the API takes it (T10 spec §8.2, §8.4): a JSON whole
    /// number from 1 to 10,000. Text, a fraction, true or false, and a number
    /// out of range are not one.
    /// </summary>
    internal static bool TryListingLimit(JsonElement value, out int limit)
    {
        limit = 0;
        return value.ValueKind == JsonValueKind.Number
               && value.TryGetInt32(out limit)
               && Domain.Settings.EngineSetting.IsListingLimit(limit);
    }

    /// <summary>T13 (spec §11.4): the pause limit, a whole number of days from 1 to 90, sent as a JSON number.</summary>
    internal static bool TryPauseLimit(JsonElement value, out int days)
    {
        days = 0;
        return value.ValueKind == JsonValueKind.Number
               && value.TryGetInt32(out days)
               && Domain.Settings.EngineSetting.IsPauseLimit(days);
    }

    /// <summary>A participant's override: null (the setting applies), or a listing limit.</summary>
    private static bool TryListingLimitOverride(JsonElement value, out int? limit)
    {
        limit = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (!TryListingLimit(value, out var given))
            return false;
        limit = given;
        return true;
    }

    // ---- Refusals -------------------------------------------------------------

    /// <summary>
    /// The generic 400 after the rows were touched in memory: they are let go
    /// of first, so nothing later in the request can save them.
    /// </summary>
    private static IResult Refuse(DealowareDbContext db)
    {
        db.ChangeTracker.Clear();
        return AdminDeny.BadRequestResult();
    }

    internal static IResult NoChanges(DealowareDbContext db)
    {
        db.ChangeTracker.Clear();
        return AdminDeny.ValidationResult(new Dictionary<string, string>
        {
            [AdminEditCopy.FormKey] = AdminEditCopy.NoChanges
        });
    }

    // ---- Before and after -----------------------------------------------------

    /// <summary>The current values of the fields this request names, by field class.</summary>
    private static Dictionary<FieldClass, object?> Named(
        EditRequest request,
        params (string Key, FieldClass Field, object? Value)[] fields)
    {
        var values = new Dictionary<FieldClass, object?>();
        foreach (var (key, field, value) in fields)
        {
            if (request.Has(key))
                values[field] = value;
        }

        return values;
    }

    private static Dictionary<FieldClass, object?> OfferStatusValues(OfferStatus status)
        => new() { [FieldClass.OfferStatus] = status.ToString() };

    private static bool Same(Dictionary<FieldClass, object?> before, Dictionary<FieldClass, object?> after)
        => before.All(kv => Equals(kv.Value, after[kv.Key]));

    /// <summary>
    /// One <c>entity_edit</c> audit row. Before and after hold the named
    /// fields and the version, and pass through the field policy
    /// (<see cref="AdminAuditSnapshots.FromAllowedFields"/>): a class the
    /// owner may not read is left out. The client address is stored only as
    /// its keyed hash; with no address, the hash is of the same stand-in the
    /// session gate uses (<see cref="AdminAuthService.NormalizeIp"/>).
    /// </summary>
    internal static AdminAuditEntry Audit(
        HttpContext context,
        EditRequest request,
        IAdminAuditRecorder recorder,
        IFieldPolicy fieldPolicy,
        string entityType,
        Guid entityId,
        Dictionary<FieldClass, object?> before,
        uint versionBefore,
        Dictionary<FieldClass, object?> after,
        uint versionAfter,
        Guid? correlationId,
        DateTimeOffset now)
        => Audit(
            context, request.Principal, request.ActorEmail, recorder, fieldPolicy, entityType, entityId,
            before, versionBefore, after, versionAfter, correlationId, now);

    /// <summary>T24: the same row, for a write whose request is not an <see cref="EditRequest"/> (the reports queue).</summary>
    internal static AdminAuditEntry Audit(
        HttpContext context,
        FieldPrincipal principal,
        string actorEmail,
        IAdminAuditRecorder recorder,
        IFieldPolicy fieldPolicy,
        string entityType,
        Guid entityId,
        Dictionary<FieldClass, object?> before,
        uint versionBefore,
        Dictionary<FieldClass, object?> after,
        uint versionAfter,
        Guid? correlationId,
        DateTimeOffset now,
        string action = AdminAuditActions.EntityEdit)
    {
        return recorder.Entity(
            action,
            actorEmail,
            AdminAuthService.NormalizeIp(context.Connection.RemoteIpAddress?.ToString()),
            entityType,
            entityId,
            Snapshot(fieldPolicy, principal, before, versionBefore),
            Snapshot(fieldPolicy, principal, after, versionAfter),
            correlationId,
            now);
    }

    /// <summary>
    /// T24 (task document 3.8): the row of one report settled: its status and version before and
    /// after. Never its text, nor who reported.
    /// </summary>
    internal static AdminAuditEntry ReportAudit(
        HttpContext context,
        FieldPrincipal principal,
        string actorEmail,
        IAdminAuditRecorder recorder,
        IFieldPolicy fieldPolicy,
        ReportSettlement.Settled report,
        Guid? correlationId,
        DateTimeOffset now)
        => Audit(
            context, principal, actorEmail, recorder, fieldPolicy, ReportEntityType, report.ReportId,
            new Dictionary<FieldClass, object?> { [FieldClass.ReportStatus] = report.StatusBefore }, report.VersionBefore,
            new Dictionary<FieldClass, object?> { [FieldClass.ReportStatus] = report.StatusAfter }, report.VersionAfter,
            correlationId, now);

    private static string Snapshot(
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        Dictionary<FieldClass, object?> values,
        uint version)
    {
        var fields = values.ToDictionary(kv => kv.Key, kv => kv.Value is string text && !KeptWhole.Contains(kv.Key) ? Clip(text) : kv.Value);
        fields[FieldClass.EntityVersion] = version;
        return AdminAuditSnapshots.FromAllowedFields(
            fieldPolicy, principal, fields, FieldResourceContext.ForSelfProfile(string.Empty));
    }

    /// <summary>
    /// T24 (task document 3.1, 3.8): the operator's reasons are never cut to a beginning: 500
    /// characters take at most 3,000 of a snapshot's 4,096, in a row that holds no other text.
    /// </summary>
    private static readonly HashSet<FieldClass> KeptWhole = [FieldClass.ParticipantSuspensionReason, FieldClass.ListingRemovalReason];

    /// <summary>Room one text gets in a snapshot, counted as it is written in JSON.</summary>
    internal const int SnapshotTextBudget = 1500;

    /// <summary>
    /// A snapshot is kept whole only up to 4096 characters
    /// (<see cref="AdminAuditSnapshots.MaxSnapshotChars"/>), and an artifact's
    /// name and description may each be that long. So a long text is stored
    /// as its beginning, its full length and its SHA-256 (Spec §10, large
    /// snapshots), which keeps the before and after readable JSON.
    /// </summary>
    internal static object Clip(string text)
    {
        var used = 0;
        var keep = 0;
        while (keep < text.Length)
        {
            // Plain ASCII is written as itself; anything else may be written as \uXXXX.
            var cost = text[keep] is >= ' ' and <= '~' and not ('"' or '\\' or '<' or '>' or '&' or '\'' or '+' or '`')
                ? 1
                : 6;
            if (used + cost > SnapshotTextBudget)
                break;
            used += cost;
            keep++;
        }

        if (keep == text.Length)
            return text;
        if (keep > 0 && char.IsHighSurrogate(text[keep - 1]))
            keep--;

        return new Dictionary<string, object?>
        {
            ["truncated"] = text[..keep],
            ["length"] = text.Length,
            ["sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))
        };
    }

    // ---- The write --------------------------------------------------------------

    /// <summary>
    /// A row is no longer as it was when this write was prepared: a party
    /// acted on it, or another admin write landed first.
    /// </summary>
    private sealed class StaleEditException : Exception;

    /// <summary>T13 (spec §11.3): the owner move refused inside its transaction, with its message.</summary>
    private sealed class OwnerMoveRefusedException(string message) : Exception(message);

    /// <summary>
    /// Claims one row inside the write's transaction: an update that changes
    /// nothing and matches only while the row is exactly as it was read
    /// (version, and what a party action changes). Matching, it holds the
    /// row until the transaction ends, so nothing can change it before the
    /// write itself lands. Not matching, the write stops here.
    /// </summary>
    internal static async Task ClaimAsync(Task<int> rowStillAsRead)
    {
        if (await rowStillAsRead != 1)
            throw new StaleEditException();
    }

    /// <summary>
    /// The claims, the rows' changes and the audit rows in one transaction;
    /// then the record as the detail read gives it, with its new edit token.
    /// A stale row is 409 with nothing written. So is a transaction that
    /// PostgreSQL stopped because it collided with another (a deadlock or a
    /// serialization failure): it was rolled back, and the admin reads again.
    /// </summary>
    internal static async Task<IResult> SaveAsync(
        HttpContext context,
        DealowareDbContext db,
        IAdminAuditUnitOfWork unitOfWork,
        IReadOnlyList<AdminAuditEntry> audits,
        Func<CancellationToken, Task> claimRowsAsync,
        Func<Task<AdminReadEndpoints.Detail?>> readBackAsync,
        CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.ExecutePairedAsync(claimRowsAsync, audits, cancellationToken);
        }
        catch (Exception ex) when (ex is StaleEditException or DbUpdateConcurrencyException
                                   || DatabaseErrors.IsTransactionCollision(ex))
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ConflictResult();
        }
        catch (OwnerMoveRefusedException refused)
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ValidationResult(new Dictionary<string, string>
            {
                ["ownerParticipantId"] = refused.Message
            });
        }

        return AdminReadEndpoints.DetailResult(context, await readBackAsync());
    }
}
