using Dealoware.Api.Auth;
using Dealoware.Application.Strategies.Dtos;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Strategy CRUD endpoints with owner-scoped authorization.
/// MVP Stage B minimal CRUD (P3 partial); T21a (E5.1, task document 2.2, 2.7, 2.8, 3.1 to 3.5)
/// adds the guardrails, the version check, the cap of 100 originals and the participant hold.
///
/// All endpoints require valid Authorization header (Bearer JWT or ApiKey).
/// Owner-only access: OwnerParticipantId == principal sub (query-plane enforced).
/// Non-owner requests return 404 (no information leak).
/// None is marked for the assistant doorway, so T20's gate refuses an assistant key on each (403).
///
/// StrategyBody FieldClass ACL:
/// - User R/W
/// - OwnAgent R/W (for owner)
/// - Counterparty Deny
/// - Stranger/Unauth Deny
/// StrategyGuardrails (T21): User R/W; OwnAgent Read; everyone else Deny. Every write asks the
/// policy for Write on it, for the caller's principal, before it writes.
///
/// OUT: Free-form condition engine (V1); Strategy sandbox A5 (V4);
///      Assistant runtime (Stage C/X1).
/// </summary>
public static class StrategyEndpoints
{
    /// <summary>T21 (task document 3.4): an edit made against a version no longer stored, or that lost to another edit.</summary>
    public const string ChangedByAnother = "The strategy was changed by another request. Read it again.";

    /// <summary>T21 (question 5 (a)): the 101st original not deleted.</summary>
    public const string TooMany = "You have the most strategies allowed. Delete one first.";

    public static void MapStrategyEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/strategies");

        group.MapGet("/", ListStrategies)
            .WithName("ListStrategies")
            .Produces<List<StrategyResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/", CreateStrategy)
            .WithName("CreateStrategy")
            .Produces<StrategyResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}", GetStrategy)
            .WithName("GetStrategy")
            .Produces<StrategyResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}", UpdateStrategy)
            .WithName("UpdateStrategy")
            .Produces<StrategyResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPatch("/{id:guid}", PatchStrategy)
            .WithName("PatchStrategy")
            .Produces<StrategyResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}", DeleteStrategy)
            .WithName("DeleteStrategy")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// Lists all strategies owned by the authenticated participant.
    /// Owner-scoped at query plane; T21: sorted in the database, the newest change first, each
    /// with its live copies, read for all of them in one more query (task document 3.5).
    /// </summary>
    private static async Task<IResult> ListStrategies(
        HttpContext context,
        IStrategyRepository strategyRepository,
        IStrategyCopyRepository copyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var strategies = await strategyRepository.GetByOwnerAsync(sub, cancellationToken);
        var principal = FieldPrincipal.User(sub);
        var copies = (await copyRepository.GetLiveCopiesOfAsync(sub, strategies.Select(s => s.Id).ToList(), cancellationToken))
            .ToLookup(c => c.SourceStrategyId);

        var response = strategies
            .Select(s => StrategyMapper.ToResponse(s, principal, fieldPolicy, LinksOf(copies[s.Id])))
            .ToList();

        return Results.Ok(response);
    }

    /// <summary>
    /// Creates a new strategy for the authenticated participant.
    /// T21 (task document 2.7, 2.8, 3.3, 3.4): the policy's Write on the guardrails (403 when
    /// denied, nothing stored); the body checked (400, every fault listed); then one transaction:
    /// the caller's participant row held (active and not deleted, else 401), the count of its
    /// originals not deleted (409 at 100), the insert.
    /// </summary>
    private static async Task<IResult> CreateStrategy(
        HttpContext context,
        CreateStrategyRequest request,
        IStrategyRepository strategyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var principal = FieldPrincipal.User(sub);
        if (!MayWrite(fieldPolicy, principal, sub))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        // The time cut to the microsecond, as PostgreSQL keeps it: an answer's createdAt and
        // updatedAt are then the ones a later read gives (also in the edit and the delete below).
        var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
        // T62 (task document 2.14, 3.3): the end time's default only as a duration; "no limit" defaults.
        var (guardrails, endsAfterMinutes, noLimit, guardrailErrors) = StrategyRules.ValidateDefaults(StrategyMapper.ToInput(request.Guardrails));
        var errors = StrategyRules.NameAndBodyFaults(request.Name, request.StrategyBody).Concat(guardrailErrors).ToList();
        if (errors.Count > 0)
            return Invalid(errors);

        var (strategy, createErrors) = Strategy.Create(sub, request.Name, request.StrategyBody, guardrails, now, endsAfterMinutes, noLimit);

        if (createErrors.Count > 0)
            return Invalid(createErrors);

        var signedOut = false;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participantRepository.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Suspended or deleted since sign-in.
                    signedOut = true;
                    return false;
                }

                if (await strategyRepository.CountKeptAsync(sub, ct) >= StrategyRules.MaxPerParticipant)
                    return false;

                await strategyRepository.AddAsync(strategy!, ct);
                return true;
            },
            cancellationToken);

        if (!stored)
        {
            // Rolled back, nothing stored.
            return signedOut
                ? Results.Unauthorized()
                : Results.Conflict(new { error = TooMany });
        }

        var response = StrategyMapper.ToResponse(strategy!, principal, fieldPolicy);

        return Results.Created($"/strategies/{strategy!.Id}", response);
    }

    /// <summary>
    /// Gets a strategy by ID if the authenticated participant is the owner.
    /// Returns 404 if not found OR if the caller is not the owner (no info leak).
    /// </summary>
    private static async Task<IResult> GetStrategy(
        HttpContext context,
        Guid id,
        IStrategyRepository strategyRepository,
        IStrategyCopyRepository copyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var strategy = await strategyRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        if (strategy is null)
            return Results.NotFound();

        var principal = FieldPrincipal.User(sub);
        var response = StrategyMapper.ToResponse(strategy, principal, fieldPolicy, await CopiesOfAsync(copyRepository, strategy, cancellationToken));

        return Results.Ok(response);
    }

    /// <summary>
    /// Updates a strategy (full update): name, body and guardrails are replaced, an absent member
    /// taking its default (T21, task document 3.1). Only the owner can update their strategy.
    /// </summary>
    private static Task<IResult> UpdateStrategy(
        HttpContext context,
        Guid id,
        UpdateStrategyRequest request,
        IStrategyRepository strategyRepository,
        IStrategyCopyRepository copyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
        => EditAsync(
            context, id, request, replace: true,
            strategyRepository, copyRepository, participantRepository, apiKeyRepository, fieldPolicy, jwtService, unitOfWork, clock, cancellationToken);

    /// <summary>
    /// Patches a strategy (partial update).
    /// Only the owner can update their strategy.
    /// Only non-null fields in the request are updated; T21: <c>guardrails</c>, when given,
    /// replaces the whole set.
    /// </summary>
    private static Task<IResult> PatchStrategy(
        HttpContext context,
        Guid id,
        UpdateStrategyRequest request,
        IStrategyRepository strategyRepository,
        IStrategyCopyRepository copyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
        => EditAsync(
            context, id, request, replace: false,
            strategyRepository, copyRepository, participantRepository, apiKeyRepository, fieldPolicy, jwtService, unitOfWork, clock, cancellationToken);

    /// <summary>
    /// T21 (question 7 (a), task document 2.8, 3.1, 3.3, 3.4): the edit of an original. The checks,
    /// in this order: sign-in (401); the strategy the caller's and not deleted (404); the policy's
    /// Write on the guardrails (404 when denied); the body (400, every fault listed; T62: the end
    /// time's default only as a duration, <c>latestEndAt</c> refused); a
    /// <c>version</c> sent that is not the one read here is not saved (409, as below).
    /// Then one transaction whose one statement is the save: it changes the row only while it is
    /// the caller's, not deleted, and at the version read here, and moves that version. A save that matches nothing
    /// changes nothing, and the strategy is read again: 404 when it is now deleted, else 409 with
    /// the stored version. No copy changes.
    /// </summary>
    private static async Task<IResult> EditAsync(
        HttpContext context,
        Guid id,
        UpdateStrategyRequest request,
        bool replace,
        IStrategyRepository strategyRepository,
        IStrategyCopyRepository copyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
        var strategy = await strategyRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        if (strategy is null)
            return Results.NotFound();

        var principal = FieldPrincipal.User(sub);
        if (!MayWrite(fieldPolicy, principal, strategy.OwnerParticipantId))
            return Results.NotFound();

        var errors = new List<string>();
        if (StrategyRules.VersionFault(request.Version) is { } versionFault)
            errors.Add(versionFault);

        var name = replace || request.Name is not null ? request.Name : strategy.Name;
        var body = replace || request.StrategyBody is not null ? request.StrategyBody : strategy.StrategyBody;
        errors.AddRange(StrategyRules.NameAndBodyFaults(name, body));

        var guardrails = strategy.Guardrails;
        var endsAfterMinutes = strategy.EndsAfterMinutes;
        var noLimit = strategy.NoLimitDefaults;
        if (replace || request.Guardrails is not null)
        {
            // T62 (task document 2.14, 3.3): the end time's default only as a duration.
            var (checkedGuardrails, checkedMinutes, checkedNoLimit, guardrailErrors) = StrategyRules.ValidateDefaults(
                StrategyMapper.ToInput(request.Guardrails));
            errors.AddRange(guardrailErrors);
            guardrails = checkedGuardrails ?? guardrails;
            endsAfterMinutes = checkedMinutes;
            noLimit = checkedNoLimit;
        }

        if (errors.Count > 0)
            return Invalid(errors);

        // The save is always against the version read here, which the members kept were merged
        // from; a version sent that is not that one is out of date: nothing is saved, so 409 at once.
        var expected = strategy.Version;
        var saved = false;
        if (request.Version is not { } sent || (uint)sent == expected)
        {
            strategy.ApplyEdit(name, body, guardrails, expected, now, endsAfterMinutes, noLimit);
            saved = await unitOfWork.ExecuteAsync(
                async ct => await strategyRepository.SaveEditAsync(strategy, expected, ct) == 1,
                cancellationToken);
        }

        if (!saved)
        {
            // Nothing changed. Read again: deleted since is 404; otherwise another version is stored.
            var again = await strategyRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
            return again is null
                ? Results.NotFound()
                : Results.Conflict(new { error = ChangedByAnother, version = again.Version });
        }

        return Results.Ok(StrategyMapper.ToResponse(strategy, principal, fieldPolicy, await CopiesOfAsync(copyRepository, strategy, cancellationToken)));
    }

    /// <summary>
    /// Deletes (deactivates) a strategy.
    /// Only the owner can delete their strategy.
    /// T21 (task document 2.8, question 3): the policy's Write on the guardrails (404 when
    /// denied); then one conditional update where the strategy is the caller's and not deleted,
    /// whatever its version (a delete is never refused for one), which hides it and moves its
    /// version and change time. Matching nothing is 404. No copy changes.
    /// </summary>
    private static async Task<IResult> DeleteStrategy(
        HttpContext context,
        Guid id,
        IStrategyRepository strategyRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (!MayWrite(fieldPolicy, FieldPrincipal.User(sub), sub))
            return Results.NotFound();

        var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
        var deleted = await unitOfWork.ExecuteAsync(
            async ct => await strategyRepository.DeleteAsync(id, sub, now, ct) == 1,
            cancellationToken);

        return deleted ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>T21b (task document 3.2): the live copies made from one original, as its answer lists them.</summary>
    private static async Task<IReadOnlyList<StrategyCopyLinkResponse>> CopiesOfAsync(
        IStrategyCopyRepository copyRepository,
        Strategy strategy,
        CancellationToken cancellationToken)
        => LinksOf(await copyRepository.GetLiveCopiesOfAsync(strategy.OwnerParticipantId, [strategy.Id], cancellationToken));

    private static List<StrategyCopyLinkResponse> LinksOf(IEnumerable<AttachedStrategy> copies)
        => copies.Select(StrategyMapper.ToCopyLink).ToList();

    /// <summary>
    /// T21 (task document 2.7): every write of an original asks the policy for Write on the
    /// guardrails, for the caller's principal, with the owner as the resource's owner. On these
    /// routes the caller is always that owner (<c>User</c>), so it is always allowed; an
    /// assistant (<c>OwnAgent</c>) never is.
    /// </summary>
    private static bool MayWrite(IFieldPolicy fieldPolicy, FieldPrincipal principal, string owner)
        => fieldPolicy.Evaluate(principal, FieldClass.StrategyGuardrails, FieldAction.Write, FieldResourceContext.ForSelfProfile(owner));

    private static IResult Invalid(IEnumerable<string> errors)
        => Results.ValidationProblem(
            new Dictionary<string, string[]>
            {
                { "errors", errors.ToArray() }
            });
}
