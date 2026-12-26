using Dealoware.Api.Auth;
using Dealoware.Application.Strategies.Dtos;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T62 (E5.2, PRD decisions 117 and 118, task document 2.15, 3.1 to 3.4): a person's own default
/// parameters. <c>GET /profile/strategy-defaults</c> answers the caller's set (the empty set when
/// none is saved); <c>PUT</c> replaces the whole set, a member left out clearing that default, with
/// an optional version check (409 when out of date). Validated as an original's four defaults.
/// <para>
/// Only the caller's own row, found from its sub through <c>Participants.Sub</c>; no other route
/// answers it. FieldClass StrategyDefaults: <c>User</c> reads and writes; every other caller type
/// is denied (404 with no body when the policy denies). Neither route is marked for the assistant
/// doorway, so T20's gate refuses an assistant key (403). T18 counts the <c>PUT</c> as a change. No
/// event; no value is logged.
/// </para>
/// </summary>
public static class StrategyDefaultsEndpoints
{
    /// <summary>Task document 2.15: a <c>PUT</c> with a version no longer stored.</summary>
    public const string ChangedByAnother = "Your strategy defaults were changed by another request. Read them again.";

    public static void MapStrategyDefaultsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/profile/strategy-defaults");

        group.MapGet("", GetAsync)
            .WithName("GetStrategyDefaults")
            .Produces<StrategyDefaultsResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPut("", PutAsync)
            .WithName("PutStrategyDefaults")
            .Produces<StrategyDefaultsResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> GetAsync(
        HttpContext context,
        IStrategyDefaultsRepository defaults,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldAction.Read))
            return Results.NotFound();

        return Results.Ok(StrategyMapper.ToDefaultsResponse(await defaults.GetAsync(sub, cancellationToken)));
    }

    /// <summary>
    /// The checks, in this order: sign-in (401); the policy's Write and Read on StrategyDefaults
    /// (404); the body (400, every fault listed). Then one transaction: the row's one
    /// insert-or-update, with the version check when <c>version</c> is sent (0 for a person with
    /// no row); 409 with the stored version when out of date, 401 when the participant is no
    /// longer active; then the row read back and answered.
    /// </summary>
    private static async Task<IResult> PutAsync(
        HttpContext context,
        StrategyDefaultsRequest request,
        IStrategyDefaultsRepository defaults,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldAction.Write) || !May(fieldPolicy, sub, FieldAction.Read))
            return Results.NotFound();

        var errors = new List<string>();
        if (StrategyRules.VersionFault(request.Version) is { } versionFault)
            errors.Add(versionFault);
        // The profile takes no accepted terms, so there is no text to check for contact details.
        var (guardrails, endsAfterMinutes, noLimit, faults) = StrategyRules.ValidateDefaults(StrategyMapper.ToInput(request), checkContact: true);
        errors.AddRange(faults);
        if (errors.Count > 0)
            return Invalid(errors);

        var values = new ParameterDefaults(endsAfterMinutes, guardrails!.LowestValue, guardrails.HighestValue, guardrails.Currency, noLimit);
        uint? expected = request.Version is { } v ? (uint)v : null;
        ParticipantStrategyDefaults? stored = null;
        var written = false;
        var active = true;
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                written = await defaults.ReplaceAsync(sub, values, expected, StrategyRules.ToStoredInstant(clock.GetUtcNow()), ct) == 1;
                if (!written)
                    active = await defaults.IsActiveAsync(sub, ct);
                stored = await defaults.GetAsync(sub, ct);
                return written;
            },
            cancellationToken);

        if (!written)
        {
            // Nothing changed: the participant no longer active (401, also when a version was
            // sent), else an out-of-date version (409).
            return active && expected is not null
                ? Results.Conflict(new { error = ChangedByAnother, version = stored?.Version ?? 0u })
                : Results.Unauthorized();
        }

        return Results.Ok(StrategyMapper.ToDefaultsResponse(stored));
    }

    private static bool May(IFieldPolicy fieldPolicy, string sub, FieldAction action)
        => fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.StrategyDefaults, action, FieldResourceContext.ForSelfProfile(sub));

    private static async Task<string?> SubAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    private static IResult Invalid(IEnumerable<string> errors)
        => Results.ValidationProblem(
            new Dictionary<string, string[]>
            {
                { "errors", errors.ToArray() }
            });
}
