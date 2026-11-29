using Dealoware.Api.Auth;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Artifact API endpoints with fail-closed authentication.
/// 
/// Authentication is REQUIRED for all artifact operations:
/// - POST /artifacts - Create artifact (requires valid credential)
/// - GET /artifacts/{id} - Get artifact (requires valid credential + owner-scope)
/// - GET /artifacts - List own artifacts (requires valid credential)
/// 
/// All endpoints use the Authorization header only (no query string or body tokens).
/// The authenticated principal's sub claim maps to Artifact.OwnerParticipantId.
/// 
/// Authorization formats:
/// - Bearer {jwt_token}  - JWT Bearer token
/// - ApiKey {api_key}    - API key authentication
/// - Bearer {api_key}    - API key as bearer (also supported)
/// 
/// T10 (spec §5.2): the create and the read answer the listing's version in
/// an <c>ETag</c> header, <c>"&lt;version&gt;"</c>, for a later edit's <c>If-Match</c>.
/// 
/// T10 (spec §7): the create is refused with 409 when the owner already holds
/// as many listings as their limit allows. The limit is checked on create only.
/// </summary>
public static class ArtifactEndpoints
{
    /// <summary>The create's refusal at the limit (spec §9.4). It names the limit in force.</summary>
    internal static string ListingLimitReached(int limit)
        => "You have reached your limit of " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture)
           + " listings. Listings that are not completed or removed count toward it. Remove one to add another.";

    /// <summary>The listing's version as a strong entity tag, for example <c>"3"</c>.</summary>
    internal static string ETagOf(Artifact artifact)
        => "\"" + artifact.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";

    public static void MapArtifactEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/artifacts");

        group.MapPost("/", CreateArtifact)
            .WithName("CreateArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}", GetArtifact)
            .WithName("GetArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/", ListOwnArtifacts)
            .WithName("ListOwnArtifacts")
            .Produces<List<ArtifactResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> CreateArtifact(
        HttpContext context,
        CreateArtifactRequest request,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IEngineSettingRepository settings,
        IEngineUnitOfWork unitOfWork,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var validation = ArtifactValidator.Validate(request);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", validation.Errors.ToArray() }
                });
        }

        var artifact = ArtifactMapper.ToDomain(request, sub);

        // T10 (spec §7, §11.3): one transaction whose first statement claims the owner's
        // participant row while it is active and not deleted. The claim holds the row, so a
        // second create by the same owner waits here and then counts this one. Then the count,
        // the limit in force (the owner's override, else the setting), and the listing.
        var signedOut = false;
        var limit = 0;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participantRepository.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Suspended or deleted since sign-in.
                    signedOut = true;
                    return false;
                }

                limit = EngineSetting.ListingLimitFor(
                    await participantRepository.GetListingLimitOverrideAsync(sub, ct),
                    await settings.GetValueAsync(EngineSetting.ListingLimitKey, ct));
                if (await artifactRepository.CountTowardListingLimitAsync(sub, ct) >= limit)
                    return false;

                await artifactRepository.AddAsync(artifact, ct);
                return true;
            },
            cancellationToken);

        if (!stored)
        {
            // Rolled back, nothing stored.
            return signedOut
                ? Results.Unauthorized()
                : Results.Conflict(new { error = ListingLimitReached(limit) });
        }

        var response = ArtifactMapper.ToResponse(artifact);
        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Created($"/artifacts/{artifact.Id}", response);
    }

    private static async Task<IResult> GetArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        
        if (artifact is null)
        {
            return Results.NotFound();
        }

        var response = ArtifactMapper.ToResponse(artifact);
        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(response);
    }

    private static async Task<IResult> ListOwnArtifacts(
        HttpContext context,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifacts = await artifactRepository.GetByOwnerAsync(sub, cancellationToken);
        var response = ArtifactMapper.ToResponseList(artifacts);
        return Results.Ok(response);
    }
}
