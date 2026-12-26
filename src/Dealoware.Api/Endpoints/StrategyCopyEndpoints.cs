using Dealoware.Api.Auth;
using Dealoware.Application.FieldChecks;
using Dealoware.Application.Strategies.Dtos;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T21b (E5.2, question 3, task document 2.4, 2.7, 2.8, 3.1 to 3.4): the copies of strategies,
/// addressed by their target. On <c>/artifacts/{id}/strategy</c> and
/// <c>/negotiations/{id}/strategy</c>: <c>GET</c> reads the caller's live copy there, <c>PUT</c>
/// attaches (copies one of the caller's originals there, replacing the live copy), <c>PATCH</c>
/// edits the caller's live copy there, <c>DELETE</c> detaches it.
/// <para>
/// Only the caller's own: a listing they own, their own side of a negotiation they are a party
/// to, their own originals. Everyone else gets 404 with no body, as for a target that does not
/// exist. None is marked for the assistant doorway, so T20's gate refuses an assistant key on each
/// (403). Every write asks the policy for Write for the caller's principal before it writes:
/// StrategyAttachment for attaching, editing and detaching, and StrategyGuardrails as well for
/// editing (404 when denied).
/// </para>
/// <para>
/// No event, no request key (T16): <c>PUT</c> and <c>DELETE</c> are safe to repeat by their
/// nature (attaching the same unchanged original again changes nothing). Attaching or editing a
/// copy writes only the caller's copy rows; the target's row is held, never changed.
/// </para>
/// </summary>
public static class StrategyCopyEndpoints
{
    /// <summary>Task document 3.4: <c>strategyId</c> unknown, deleted or another participant's.</summary>
    public const string StrategyNotFound = "Strategy not found.";

    /// <summary>Task document 3.4: a <c>PATCH</c> where the caller has no live copy.</summary>
    public const string NothingAttached = "No strategy is attached here.";

    /// <summary>Task document 3.4: attaching to, or editing a copy on, a Completed listing.</summary>
    public const string ListingCompleted = "A completed listing takes no strategy.";

    /// <summary>Task document 3.4: attaching to, or editing a copy on, an ended negotiation.</summary>
    public const string NegotiationEnded = "The negotiation has ended; it takes no strategy.";

    /// <summary>Task document 3.3: <c>strategyId</c> missing or not a GUID.</summary>
    public const string StrategyIdFault = "strategyId must be the ID of one of your strategies.";

    /// <summary>
    /// T63 task document 2.9, 3.3: the key of the validation shape under which a <c>PATCH</c> that
    /// sets <c>acceptNeedsOwner</c> false on a platform default copy is refused.
    /// </summary>
    public const string AcceptNeedsOwnerKey = "acceptNeedsOwner";

    /// <summary>T63 task document 2.9, 3.3: its text (point U).</summary>
    public const string PlatformDefaultAcceptsWait =
        "Accepts on the platform's default strategy always wait for you. Attach a strategy of your own to change this.";

    public static void MapStrategyCopyEndpoints(this WebApplication app)
    {
        Map(app.MapGroup("/artifacts"), StrategyTargetKind.Listing, "Listing", typeof(ListingStrategyResponse));
        Map(app.MapGroup("/negotiations"), StrategyTargetKind.Negotiation, "Negotiation", typeof(NegotiationStrategyResponse));
    }

    private static void Map(RouteGroupBuilder group, StrategyTargetKind kind, string name, Type answer)
    {
        group.MapGet("/{id:guid}/strategy", (HttpContext context, Guid id, IStrategyCopyRepository copies, IStrategyResolver resolver, IFieldPolicy fieldPolicy, AssistantSettings assistant, IEngineSettingRepository settings, IDefaultChoicesRepository choices, CancellationToken ct)
                => ReadAsync(context, kind, id, copies, resolver, fieldPolicy, assistant, settings, choices, ct))
            .WithName($"Get{name}Strategy")
            .Produces(StatusCodes.Status200OK, answer)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/strategy", (HttpContext context, Guid id, AttachStrategyRequest request, IStrategyCopyRepository copies, IStrategyDefaultsRepository defaults, IStrategyResolver resolver, IFieldPolicy fieldPolicy, IEngineUnitOfWork unitOfWork, TimeProvider clock, CancellationToken ct)
                => AttachAsync(context, kind, id, request, copies, defaults, resolver, fieldPolicy, unitOfWork, clock, ct))
            .WithName($"Attach{name}Strategy")
            .Produces(StatusCodes.Status200OK, answer)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPatch("/{id:guid}/strategy", (HttpContext context, Guid id, UpdateStrategyRequest request, IStrategyCopyRepository copies, IStrategyResolver resolver, IFieldPolicy fieldPolicy, IEngineUnitOfWork unitOfWork, IEngineSettingRepository settings, FieldCheckSettings fieldChecks, TimeProvider clock, CancellationToken ct)
                => EditAsync(context, kind, id, request, copies, resolver, fieldPolicy, unitOfWork, settings, fieldChecks, clock, ct))
            .WithName($"Edit{name}Strategy")
            .Produces(StatusCodes.Status200OK, answer)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}/strategy", (HttpContext context, Guid id, IStrategyCopyRepository copies, DefaultStrategyCopies defaultCopies, IFieldPolicy fieldPolicy, IEngineUnitOfWork unitOfWork, TimeProvider clock, CancellationToken ct)
                => DetachAsync(context, kind, id, copies, defaultCopies, fieldPolicy, unitOfWork, clock, ct))
            .WithName($"Detach{name}Strategy")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// <c>GET</c>: the caller's live copy on the target. 404, no body, when the listing is not the
    /// caller's or is removed, or the caller is not a party to the negotiation or it is
    /// soft-deleted. The other side's copy is never read (S7). T21c: on a negotiation, also which
    /// copy applies to the caller's side (task document 2.5), the resolver asked for the caller's
    /// own sub only; the <c>PUT</c> and <c>PATCH</c> answers carry it too, read after the commit.
    /// T63d (task document 2.7, 3.2): on a negotiation, the <c>GET</c> also answers the caller's
    /// own side's <c>goal</c> (<c>fair-value</c>, not picked, for a side with no goal row), with
    /// Read on StrategyDefaults (left out when denied); never the other side's.
    /// </summary>
    private static async Task<IResult> ReadAsync(
        HttpContext context,
        StrategyTargetKind kind,
        Guid id,
        IStrategyCopyRepository copies,
        IStrategyResolver resolver,
        IFieldPolicy fieldPolicy,
        AssistantSettings assistant,
        IEngineSettingRepository settings,
        IDefaultChoicesRepository choices,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!await copies.IsVisibleTargetAsync(kind, id, sub, cancellationToken))
            return Results.NotFound();

        var live = await copies.GetLiveAsync(sub, kind, id, cancellationToken);
        var applies = await AppliesAsync(resolver, kind, id, sub, cancellationToken);

        // T22f (T22 task document 2.6, 3.5; question 9 (a)): the engine-wide "every accept waits",
        // on the GET answer only, so the website can show it (P4.3).
        var everyAcceptWaits = await assistant.EveryAcceptWaitsAsync(settings, cancellationToken);
        var principal = FieldPrincipal.User(sub);
        var goal = kind == StrategyTargetKind.Negotiation
                   && fieldPolicy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub))
            ? GoalOf(await choices.GetSideGoalAsync(id, sub, cancellationToken))
            : null;
        return Results.Ok(Answer(kind, id, live, applies, principal, fieldPolicy) switch
        {
            ListingStrategyResponse listing => WithSetting(listing, everyAcceptWaits),
            NegotiationStrategyResponse negotiation => WithGoal(WithSetting(negotiation, everyAcceptWaits), goal),
            var other => other
        });
    }

    /// <summary>T63d (task document 2.7): a side's goal as answered; <c>fair-value</c>, not picked, for a side with no row.</summary>
    private static NegotiationGoalResponse GoalOf(NegotiationSideGoal? row)
        => row is null
            ? new NegotiationGoalResponse { Goal = NegotiationGoals.Default, Picked = false }
            : new NegotiationGoalResponse { Goal = row.Goal, Picked = row.Picked };

    private static NegotiationStrategyResponse WithGoal(NegotiationStrategyResponse answer, NegotiationGoalResponse? goal)
    {
        answer.Goal = goal;
        return answer;
    }

    /// <summary>
    /// <c>PUT</c> (task document 2.4, 2.8): attaching. The checks, in this order: sign-in (401);
    /// the policy's Write on StrategyAttachment (404); the body (400, <c>strategyId</c> missing or
    /// not a GUID). Then one transaction: the original's row held where the caller's and not
    /// deleted (404 <c>Strategy not found.</c>), its content read after the hold; the target's row
    /// held (404, no body; 409 when ended); the side's live copy read. When that copy was made from
    /// the same original at its current version and was never edited, nothing changes and it is
    /// answered as it is; otherwise it is detached (<c>replaced</c>) and the new copy is made,
    /// at one more than the highest version of the side's copies there.
    /// <para>
    /// T62 (task document 2.14, 2.15, 2.8): an assignment. The body's checks also take the
    /// parameters' faults of form (listed with <c>strategyId</c>'s), before anything is read; with
    /// <c>saveAsMyDefaults</c> true the policy's Write and Read on StrategyDefaults are asked with
    /// the other policy check (404), as the profile's own <c>PUT</c> asks them. In the transaction, the caller's profile defaults are read (no lock;
    /// none when the policy denies Read on StrategyDefaults) after the original's hold, and after
    /// the target's hold each parameter is found: given, else the original's default, else the
    /// profile's; with none, 400 with one fault per missing parameter (and T21's faults on the
    /// four as found), nothing stored; so is a date given that is no longer after the copy's attach
    /// time, read once the rows are held (T62d). The same unchanged original changes nothing only when the
    /// parameters found are also the copy's. With <c>saveAsMyDefaults</c> true, the parameters
    /// given that had no default are saved to the profile, after the copy rows (last; the save flushes the tracked copy rows first), in the
    /// same transaction; that save is made also when the copy is unchanged. A save that would
    /// leave the profile with a price in another currency, or as a set its own <c>PUT</c> refuses,
    /// is skipped as a whole, and the answer's <c>defaultsNotSaved</c> says why (the assignment is
    /// still made); so is a save that finds the profile changed since it was read (the write is
    /// conditional on the version read). A save that writes nothing because the participant is
    /// no longer active answers 401, and the whole transaction is rolled back (no copy stored).
    /// </para>
    /// </summary>
    private static async Task<IResult> AttachAsync(
        HttpContext context,
        StrategyTargetKind kind,
        Guid id,
        AttachStrategyRequest request,
        IStrategyCopyRepository copies,
        IStrategyDefaultsRepository defaults,
        IStrategyResolver resolver,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var principal = FieldPrincipal.User(sub);
        var save = request.SaveAsMyDefaults == true;
        var readsProfile = fieldPolicy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub));

        // A save also needs Read, as the profile's own PUT does: with Read denied the profile
        // would be taken as empty, and the save would overwrite defaults that exist.
        if (!MayWrite(fieldPolicy, principal, sub, FieldClass.StrategyAttachment)
            || (save && (!MayWrite(fieldPolicy, principal, sub, FieldClass.StrategyDefaults) || !readsProfile)))
            return Results.NotFound();

        var now = NowAsStored(clock);
        var faults = new List<string>();
        var hasId = request.StrategyId is { } text && Guid.TryParse(text, out _);
        if (!hasId)
            faults.Add(StrategyIdFault);
        var (given, parameterFaults) = StrategyParameters.CheckForm(StrategyMapper.ToInput(request.Parameters), now);
        faults.AddRange(parameterFaults);
        if (faults.Count > 0)
            return Invalid(faults);

        var strategyId = Guid.Parse(request.StrategyId!);
        IResult? refused = null;
        StrategyCopyView? answered = null;
        AttachedStrategy? made = null;
        string? defaultsNotSaved = null;

        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var original = await copies.HoldOriginalAsync(strategyId, sub, ct);
                if (original is null)
                {
                    refused = Results.NotFound(new { error = StrategyNotFound });
                    return false;
                }

                var profileRow = readsProfile ? await defaults.GetAsync(sub, ct) : null;
                var profile = profileRow?.Defaults;
                var readVersion = profileRow?.Version ?? 0u;

                if (await HoldTargetAsync(copies, kind, id, sub, now, ct) is { } targetRefused)
                {
                    refused = targetRefused;
                    return false;
                }

                // The clock read again once the rows are held, so a copy replaced by a request
                // that waited here is never detached before its own attach time; a duration on a
                // negotiation counts from it.
                var at = NowAsStored(clock);
                var (parameters, missing) = StrategyParameters.Resolve(given!, original.Defaults, profile ?? ParameterDefaults.None, kind, at);

                // A date given was checked against the time of the request, before the holds; the
                // copy is attached at this later time. One that passed while the request waited is
                // refused as the body's check refuses it, with any parameter not found.
                var passed = given!.LatestEndAt is { } date && date <= at;
                if (parameters is null || passed)
                {
                    refused = Invalid(passed ? missing.Prepend(StrategyRules.LatestEndAtNotAfterNow) : missing);
                    return false;
                }

                var live = await copies.GetLiveAsync(sub, kind, id, ct);
                if (live is not null && live.Copy.IsUnchangedCopyOf(original, parameters))
                {
                    // Attaching the same unchanged original again, with the same parameters,
                    // changes nothing (task document 2.4, 2.14); a save asked for is still made.
                    answered = live;
                    var (saved, clash) = await SaveToProfileAsync(defaults, sub, save, profile, readVersion, parameters, at, ct);
                    defaultsNotSaved = clash;
                    if (saved == ProfileSave.ParticipantInactive)
                    {
                        refused = Results.Unauthorized();
                        return false;
                    }

                    return saved == ProfileSave.Saved;
                }

                if (live is not null)
                    await copies.DetachLiveAsync(sub, kind, id, AttachedStrategy.ReasonReplaced, at, ct);

                var version = await copies.HighestVersionAsync(sub, kind, id, ct) is { } highest ? highest + 1 : 0u;
                made = AttachedStrategy.CopyOf(original, kind, id, version, at, parameters);
                await copies.AddAsync(made, ct);
                var (outcome, notSaved) = await SaveToProfileAsync(defaults, sub, save, profile, readVersion, parameters, at, ct);
                defaultsNotSaved = notSaved;
                if (outcome == ProfileSave.ParticipantInactive)
                {
                    // The participant was deactivated after sign-in: the whole assignment is
                    // rolled back, nothing stored.
                    refused = Results.Unauthorized();
                    return false;
                }

                return true;
            },
            cancellationToken);

        if (refused is not null)
            return refused;

        var view = answered ?? new StrategyCopyView(made!, CopiedFromState.Same);
        var applies = await AppliesAsync(resolver, kind, id, sub, cancellationToken);
        return Results.Ok(Answer(kind, id, view, applies, principal, fieldPolicy, defaultsNotSaved));
    }

    /// <summary>
    /// <c>PATCH</c> (task document 2.4, 2.8, 3.3): editing the caller's live copy on the target,
    /// with the members of <c>PATCH /strategies/{id}</c>: only the members given change, and
    /// <c>guardrails</c>, when given, replaces the whole set. The checks, in this order: sign-in
    /// (401); the target the caller's and not removed or soft-deleted (404, no body); the policy's
    /// Write on StrategyGuardrails and StrategyAttachment (404); the live copy (404
    /// <c>No strategy is attached here.</c>); the body (400; the end time checked only when sent
    /// as another instant than the copy's). Then one transaction: the target's row held (404, no
    /// body; 409 when ended); a <c>version</c> sent that is not the one read is not saved; the
    /// save, which changes the copy only while it is the one read, not detached and at the version
    /// read, and moves that version. T62 (task document 2.14): <c>endsAfterMinutes</c> in place of
    /// <c>latestEndAt</c>: kept as a duration on a listing copy (its date cleared, and the
    /// duration cleared by a date), the time of the edit plus it on a negotiation copy. A save that matches nothing changes nothing, and the side's
    /// live copy is read again: 404 <c>No strategy is attached here.</c> when there is none, else
    /// 409 with its version.
    /// <para>
    /// T63e (task document 2.8, 2.9, points T and U): on a copy with parameters not set, a
    /// parameter the <c>guardrails</c> give a value, or name in <c>noLimit</c>, is set (its bit
    /// cleared), and one they leave out stays not set (its bit kept), saved with the edit; T21's
    /// checks run on the result as built. On a platform default copy, <c>acceptNeedsOwner</c>
    /// false is refused, 400 in the validation shape under the key <c>acceptNeedsOwner</c>, with
    /// the body's other faults; nothing changed. <c>guardrails</c> that leave it out keep it true
    /// (T21's default).
    /// </para>
    /// </summary>
    private static async Task<IResult> EditAsync(
        HttpContext context,
        StrategyTargetKind kind,
        Guid id,
        UpdateStrategyRequest request,
        IStrategyCopyRepository copies,
        IStrategyResolver resolver,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        IEngineSettingRepository settings,
        FieldCheckSettings fieldChecks,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!await copies.IsVisibleTargetAsync(kind, id, sub, cancellationToken))
            return Results.NotFound();

        var principal = FieldPrincipal.User(sub);
        if (!MayWrite(fieldPolicy, principal, sub, FieldClass.StrategyGuardrails)
            || !MayWrite(fieldPolicy, principal, sub, FieldClass.StrategyAttachment))
            return Results.NotFound();

        var read = await copies.GetLiveAsync(sub, kind, id, cancellationToken);
        if (read is null)
            return Results.NotFound(new { error = NothingAttached });

        var copy = read.Copy;
        var now = NowAsStored(clock);
        var errors = new List<string>();
        if (StrategyRules.VersionFault(request.Version) is { } versionFault)
            errors.Add(versionFault);

        var name = request.Name ?? copy.Name;
        var body = request.StrategyBody ?? copy.StrategyBody;
        errors.AddRange(StrategyRules.NameAndBodyFaults(name, body));

        var guardrails = copy.Guardrails;
        var endsAfterMinutes = copy.EndsAfterMinutes;
        var guardrailsSent = StrategyMapper.ToInput(request.Guardrails);
        if (guardrailsSent is not null)
        {
            // T62 (task document 2.14): the end time as a date or a duration, not both.
            var (checkedGuardrails, checkedMinutes, guardrailErrors) = StrategyRules.ValidateCopyEdit(
                guardrailsSent, now, copy.LatestEndAt,
                await fieldChecks.OfferTermsContactCheckAsync(settings, cancellationToken));
            errors.AddRange(guardrailErrors);
            guardrails = checkedGuardrails ?? guardrails;
            endsAfterMinutes = checkedMinutes;
        }

        // T63e (task document 2.9, point U): accepts on the platform's default always wait, so its
        // copy's flag is never set false by the person's edit.
        var platformDefaultFault = copy.DefaultKind == StrategyDefaultKind.Platform && guardrailsSent?.AcceptNeedsOwner == false;
        if (errors.Count > 0 || platformDefaultFault)
            return Invalid(errors, platformDefaultFault);

        // T63e (task document 2.8, point T): the not-set bits after the edit, from the copy read.
        var notSet = copy.NotSetAfterEdit(guardrailsSent);

        // The save is always against the version read here, which the members kept were merged
        // from; a version sent that is not that one is out of date, so nothing is saved.
        var expected = copy.Version;
        IResult? refused = null;
        var edited = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await HoldTargetAsync(copies, kind, id, sub, now, ct) is { } targetRefused)
                {
                    refused = targetRefused;
                    return false;
                }

                if (request.Version is { } sent && (uint)sent != expected)
                    return false;

                // The clock read again once the target is held (the time read before is the
                // one the end time and the negotiation's end were checked against). T62: on a
                // negotiation a duration becomes the time of the edit plus it; on a listing it is
                // kept as a duration.
                var at = NowAsStored(clock);
                var edit = guardrails;
                int? minutes = null;
                if (endsAfterMinutes is { } m)
                {
                    if (kind == StrategyTargetKind.Listing)
                        minutes = m;
                    else
                        edit = guardrails with { LatestEndAt = StrategyRules.EndOf(at, m) };
                }

                copy.ApplyEdit(name, body, edit, expected, at, minutes, notSet);
                return await copies.SaveEditAsync(copy, expected, ct) == 1;
            },
            cancellationToken);

        if (refused is not null)
            return refused;

        if (!edited)
        {
            // Nothing changed. Read again: no live copy is 404; otherwise another version is live.
            var again = await copies.GetLiveAsync(sub, kind, id, cancellationToken);
            return again is null
                ? Results.NotFound(new { error = NothingAttached })
                : Results.Conflict(new { error = StrategyEndpoints.ChangedByAnother, version = again.Copy.Version });
        }

        // Read again after the commit, so copiedFrom.state is the original's state now (read in
        // one statement with the copy, task document 3.2). Should another request have changed
        // or detached the copy since, the copy as this edit saved it is answered.
        var saved = await copies.GetLiveAsync(sub, kind, id, cancellationToken);
        var answered = saved is not null && saved.Copy.Id == copy.Id && saved.Copy.Version == copy.Version
            ? saved
            : read with { Copy = copy };
        var applies = await AppliesAsync(resolver, kind, id, sub, cancellationToken);
        return Results.Ok(Answer(kind, id, answered, applies, principal, fieldPolicy));
    }

    /// <summary>
    /// <c>DELETE</c> (task document 2.4, 2.8): detaching the caller's live copy on the target,
    /// whatever the target's status, a removed listing and a soft-deleted negotiation included.
    /// The checks: sign-in (401); the policy's Write on StrategyAttachment (404). Then one
    /// transaction: the target's row held where the listing is the caller's or the caller is a
    /// party (404, no body, when not), then the copy detached (<c>detached</c>). 204, also when
    /// nothing was attached. T63f (answer Q1, task document 2.12): on a negotiation that is Open
    /// or Paused and not soft-deleted, read after the hold, the caller's side then gets its
    /// default copy in the same transaction, so no move can find the side without a copy (a
    /// doorway move holds the same row first); the answer stays 204. A listing's detach is as
    /// built: defaults are made on negotiations only.
    /// </summary>
    private static async Task<IResult> DetachAsync(
        HttpContext context,
        StrategyTargetKind kind,
        Guid id,
        IStrategyCopyRepository copies,
        DefaultStrategyCopies defaultCopies,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!MayWrite(fieldPolicy, FieldPrincipal.User(sub), sub, FieldClass.StrategyAttachment))
            return Results.NotFound();

        var held = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (!await copies.HoldForDetachAsync(kind, id, sub, ct))
                    return false;

                // The clock read once the target is held, after any attach or edit that held it first.
                var now = NowAsStored(clock);
                await copies.DetachLiveAsync(sub, kind, id, AttachedStrategy.ReasonDetached, now, ct);

                if (kind == StrategyTargetKind.Negotiation)
                {
                    var made = await defaultCopies.GiveAfterDetachAsync(id, sub, now, ct);
                    await defaultCopies.StageParametersNeededAsync(made, ct);
                }

                return true;
            },
            cancellationToken);

        return held ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>
    /// Task document 2.14 ("Saving to the profile"): the save asked with <c>saveAsMyDefaults</c>,
    /// checked first against <paramref name="profile"/>, the caller's defaults as read in this
    /// transaction (<see cref="StrategyParameters.SaveClash"/>). On a clash nothing is written,
    /// and the fixed text says why; the assignment goes on. The write is made only while the row
    /// is still at <paramref name="readVersion"/>; when it writes nothing, the participant no
    /// longer active is told (401) from a profile changed since it was read (not saved,
    /// <see cref="StrategyParameters.DefaultsChanged"/>). T62b: the start's <c>strategyId</c> saves
    /// through it too (task document 2.4, 2.14).
    /// </summary>
    internal static async Task<(ProfileSave Outcome, string? Clash)> SaveToProfileAsync(
        IStrategyDefaultsRepository defaults,
        string sub,
        bool save,
        ParameterDefaults? profile,
        uint readVersion,
        ResolvedParameters parameters,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (!save || parameters.Unknown == ParameterColumns.None)
            return (ProfileSave.Nothing, null);
        if (StrategyParameters.SaveClash(profile ?? ParameterDefaults.None, parameters) is { } clash)
            return (ProfileSave.Nothing, clash);
        if (await defaults.SaveAsync(sub, parameters.Given, parameters.Unknown, readVersion, at, cancellationToken) > 0)
            return (ProfileSave.Saved, null);
        return await defaults.IsActiveAsync(sub, cancellationToken)
            ? (ProfileSave.Nothing, StrategyParameters.DefaultsChanged)
            : (ProfileSave.ParticipantInactive, null);
    }

    /// <summary>What an assignment's save to the profile did.</summary>
    internal enum ProfileSave
    {
        /// <summary>Not asked, nothing to save, skipped on a clash, or the profile changed since it was read.</summary>
        Nothing,

        /// <summary>The row written.</summary>
        Saved,

        /// <summary>Nothing written: the participant is no longer active (401, all rolled back).</summary>
        ParticipantInactive,
    }

    /// <summary>The target's hold for an attach or an edit: null when held, else the answer (404 with no body, or 409).</summary>
    private static async Task<IResult?> HoldTargetAsync(
        IStrategyCopyRepository copies,
        StrategyTargetKind kind,
        Guid id,
        string sub,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var hold = kind == StrategyTargetKind.Listing
            ? await copies.HoldListingAsync(id, sub, cancellationToken)
            : await copies.HoldNegotiationAsync(id, sub, now, cancellationToken);
        return hold switch
        {
            StrategyTargetHold.Held => null,
            StrategyTargetHold.Ended => Results.Conflict(new { error = kind == StrategyTargetKind.Listing ? ListingCompleted : NegotiationEnded }),
            _ => Results.NotFound()
        };
    }

    /// <summary>
    /// The time of the request in UTC, cut to the microsecond, as PostgreSQL's <c>timestamptz</c>
    /// keeps it: the copy's times in a write's answer are then the ones a later read gives, on
    /// both databases.
    /// </summary>
    private static DateTimeOffset NowAsStored(TimeProvider clock) => StrategyRules.ToStoredInstant(clock.GetUtcNow());

    /// <summary>
    /// T21c (task document 2.5, 3.2): for a negotiation, the copy that applies to the caller's
    /// side, read by the resolver after the route's own read or commit; none for a listing.
    /// </summary>
    private static Task<AppliedStrategy?> AppliesAsync(
        IStrategyResolver resolver,
        StrategyTargetKind kind,
        Guid id,
        string sub,
        CancellationToken cancellationToken)
        => kind == StrategyTargetKind.Negotiation
            ? resolver.ForSideAsync(id, sub, cancellationToken)
            : Task.FromResult<AppliedStrategy?>(null);

    private static object Answer(
        StrategyTargetKind kind,
        Guid id,
        StrategyCopyView? view,
        AppliedStrategy? applies,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy,
        string? defaultsNotSaved = null)
    {
        var copy = StrategyMapper.ToCopyResponse(view, principal, fieldPolicy);
        return kind == StrategyTargetKind.Listing
            ? new ListingStrategyResponse { ListingId = id, Copy = copy, DefaultsNotSaved = defaultsNotSaved }
            : new NegotiationStrategyResponse
            {
                NegotiationId = id,
                Attached = copy,
                Applies = StrategyMapper.ToAppliesResponse(applies, principal, fieldPolicy),
                DefaultsNotSaved = defaultsNotSaved
            };
    }

    private static ListingStrategyResponse WithSetting(ListingStrategyResponse answer, bool everyAcceptWaits)
    {
        answer.EveryAcceptWaits = everyAcceptWaits;
        return answer;
    }

    private static NegotiationStrategyResponse WithSetting(NegotiationStrategyResponse answer, bool everyAcceptWaits)
    {
        answer.EveryAcceptWaits = everyAcceptWaits;
        return answer;
    }

    private static async Task<string?> SubAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    /// <summary>
    /// Task document 2.7: every write of a copy asks the policy for Write on the class given, for
    /// the caller's principal, with the caller as the resource's owner. On these routes the caller
    /// is always <c>User</c>, so it is always allowed; an assistant (<c>OwnAgent</c>) never is.
    /// </summary>
    private static bool MayWrite(IFieldPolicy fieldPolicy, FieldPrincipal principal, string owner, FieldClass fieldClass)
        => fieldPolicy.Evaluate(principal, fieldClass, FieldAction.Write, FieldResourceContext.ForSelfProfile(owner));

    private static IResult Invalid(IEnumerable<string> errors)
        => Results.ValidationProblem(
            new Dictionary<string, string[]>
            {
                { "errors", errors.ToArray() }
            });

    /// <summary>
    /// T63e (task document 3.3): the edit's faults under <c>errors</c>, as built, and the refusal
    /// of <c>acceptNeedsOwner</c> false on a platform default copy under its own key; each key
    /// only when it holds a fault.
    /// </summary>
    private static IResult Invalid(IReadOnlyCollection<string> errors, bool platformDefaultFault)
    {
        var faults = new Dictionary<string, string[]>();
        if (errors.Count > 0)
            faults["errors"] = errors.ToArray();
        if (platformDefaultFault)
            faults[AcceptNeedsOwnerKey] = [PlatformDefaultAcceptsWait];
        return Results.ValidationProblem(faults);
    }
}
