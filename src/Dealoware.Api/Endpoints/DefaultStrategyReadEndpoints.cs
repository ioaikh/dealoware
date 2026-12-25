using Dealoware.Api.Auth;
using Dealoware.Application.Strategies.Dtos;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T63d (P4.3, E5.8, E5.9, task document 2.5, 2.6, 2.11, 3.1 to 3.4, 4.1): a person's reads of
/// the defaults. <c>GET /profile/default-strategy</c> answers the caller's mark and, with
/// <c>?artifactId=</c>, which default the caller's side would get at a start on that listing,
/// naming no strategy (<c>atStart</c>), as the default finder chooses it (2.3).
/// <c>GET /platform-default-strategies</c> and <c>GET /platform-default-strategies/{id}</c> answer
/// the platform default in use for each type, its name, type and fixed guardrails, never its
/// guidance, never a row not in use.
/// <para>
/// Reads only, with no lock; nothing is written, nothing is logged. A participant credential (a
/// key, its token, a <c>full</c> bot, a pass); the Platform alone gets 401. None is marked for
/// the assistant doorway, so T20's gate refuses an assistant key (403). The policy is asked as
/// <c>User</c> with the caller as the resource's owner: Read on StrategyDefaults for the mark and
/// <c>atStart</c>, Read (and List for the list) on PlatformDefaultStrategy for a platform default
/// (404 with no body when denied).
/// </para>
/// </summary>
public static class DefaultStrategyReadEndpoints
{
    /// <summary>Task document 3.4: a listing a search would not show the caller.</summary>
    public const string ArtifactNotFound = "Artifact not found.";

    /// <summary>Task document 3.3: <c>artifactId</c> given, but not one GUID.</summary>
    public const string ArtifactIdFault = "artifactId must be the ID of a listing.";

    public const string ArtifactIdParameter = "artifactId";

    public static void MapDefaultStrategyReadEndpoints(this WebApplication app)
    {
        app.MapGet("/profile/default-strategy", GetDefaultStrategyAsync)
            .WithName("GetDefaultStrategy")
            .Produces<DefaultStrategyResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        var platform = app.MapGroup("/platform-default-strategies");

        platform.MapGet("", ListPlatformDefaultsAsync)
            .WithName("ListPlatformDefaultStrategies")
            .Produces<List<PlatformDefaultStrategyResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        platform.MapGet("/{id:guid}", GetPlatformDefaultAsync)
            .WithName("GetPlatformDefaultStrategy")
            .Produces<PlatformDefaultStrategyResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// The checks, in this order: sign-in (401); the policy's Read on StrategyDefaults (404); the
    /// query (400 when <c>artifactId</c> is given and is not one GUID). Then the mark, read with
    /// its original in one statement (<c>{"strategyId": null}</c> when none). With
    /// <c>artifactId</c>: the listing's intent, only when a search would show it to the caller
    /// (404 <c>Artifact not found.</c> otherwise), and from its type the default the finder
    /// chooses: the caller's own default, its parameters found from the original's defaults, else
    /// the caller's profile defaults, else not set; else the platform default in use for the type, else
    /// <c>other</c>'s, else the built-in from the code, its prices always not set (2.8). A
    /// platform default answered needs Read on PlatformDefaultStrategy (404 when denied).
    /// </summary>
    private static async Task<IResult> GetDefaultStrategyAsync(
        HttpContext context,
        IDefaultChoicesRepository choices,
        IStrategyDefaultsRepository profileDefaults,
        IPlatformDefaultStrategyRepository platformDefaults,
        IArtifactRepository artifacts,
        IFieldPolicy fieldPolicy,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldClass.StrategyDefaults, FieldAction.Read))
            return Results.NotFound();

        Guid? artifactId = null;
        if (context.Request.Query.TryGetValue(ArtifactIdParameter, out var values))
        {
            if (values.Count != 1 || !Guid.TryParse(values[0], out var parsed))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", [ArtifactIdFault] }
                    });
            }

            artifactId = parsed;
        }

        var marked = await choices.GetMarkedOriginalAsync(sub, cancellationToken);
        DefaultStrategyResponse response = marked is null
            ? new DefaultStrategyResponse { StrategyId = null }
            : new MarkedDefaultStrategyResponse { StrategyId = marked.Id, Name = marked.Name };

        if (artifactId is { } listingId)
        {
            // Only the intent of a listing search shows the caller; nothing of its owner is read.
            var listing = await artifacts.GetShownIntentAsync(listingId, sub, cancellationToken);
            if (listing is null)
                return Results.NotFound(new { error = ArtifactNotFound });

            var type = NegotiationTypes.Of(listing.Intent);
            PlatformDefaultSource? forType = null;
            PlatformDefaultSource? forOther = null;
            if (marked is null)
            {
                var inUse = await platformDefaults.ListInUseAsync(cancellationToken);
                forType = PlatformDefaultSource.FromInUse(inUse.FirstOrDefault(r => string.Equals(r.NegotiationType, type, StringComparison.Ordinal)));
                forOther = PlatformDefaultSource.FromInUse(inUse.FirstOrDefault(r => string.Equals(r.NegotiationType, NegotiationTypes.Other, StringComparison.Ordinal)));
            }

            var source = DefaultStrategyFinder.Choose(sub, type, marked, forType, forOther);
            var at = StrategyRules.ToStoredInstant(clock.GetUtcNow());
            if (source.Kind == StrategyDefaultKind.Own)
            {
                var profile = (await profileDefaults.GetAsync(sub, cancellationToken))?.Defaults ?? ParameterDefaults.None;
                response.AtStart = new DefaultAtStartResponse
                {
                    From = StrategyMapper.OwnDefault,
                    StrategyId = source.Original!.Id,
                    Name = source.Original.Name,
                    NotSet = StrategyParameters.NotSetNamesOf(DefaultCopyParameters.ForOwn(source.Original.Defaults, profile, at).NotSet)
                };
            }
            else
            {
                if (!May(fieldPolicy, sub, FieldClass.PlatformDefaultStrategy, FieldAction.Read))
                    return Results.NotFound();

                var platform = source.Platform!;
                response.AtStart = new DefaultAtStartResponse
                {
                    From = StrategyMapper.PlatformDefault,
                    Type = platform.NegotiationType,
                    PlatformDefaultId = platform.Id,
                    Name = platform.Name,
                    NotSet = StrategyParameters.NotSetNamesOf(DefaultCopyParameters.ForPlatform(platform, at).NotSet)
                };
            }
        }

        return Results.Ok<object>(response);
    }

    /// <summary>
    /// The checks: sign-in (401); the policy's List and Read on PlatformDefaultStrategy (404).
    /// Then the rows in use, one for each type, in the types' order: never a row not in use, never
    /// a deleted one, never the guidance.
    /// </summary>
    private static async Task<IResult> ListPlatformDefaultsAsync(
        HttpContext context,
        IPlatformDefaultStrategyRepository platformDefaults,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldClass.PlatformDefaultStrategy, FieldAction.List)
            || !May(fieldPolicy, sub, FieldClass.PlatformDefaultStrategy, FieldAction.Read))
            return Results.NotFound();

        var rows = await platformDefaults.ListInUseAsync(cancellationToken);
        return Results.Ok(rows.Select(StrategyMapper.ToPersonResponse).ToList());
    }

    /// <summary>
    /// The checks: sign-in (401); the policy's Read on PlatformDefaultStrategy (404). Then the row,
    /// only while it is in use and not deleted: any other ID, 404 with no body.
    /// </summary>
    private static async Task<IResult> GetPlatformDefaultAsync(
        HttpContext context,
        Guid id,
        IPlatformDefaultStrategyRepository platformDefaults,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldClass.PlatformDefaultStrategy, FieldAction.Read))
            return Results.NotFound();

        var row = await platformDefaults.GetInUseAsync(id, cancellationToken);
        return row is null ? Results.NotFound() : Results.Ok(StrategyMapper.ToPersonResponse(row));
    }

    /// <summary>The policy asked as <c>User</c>, with the caller as the resource's owner (task document 3.6).</summary>
    private static bool May(IFieldPolicy fieldPolicy, string sub, FieldClass fieldClass, FieldAction action)
        => fieldPolicy.Evaluate(FieldPrincipal.User(sub), fieldClass, action, FieldResourceContext.ForSelfProfile(sub));

    private static async Task<string?> SubAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}
