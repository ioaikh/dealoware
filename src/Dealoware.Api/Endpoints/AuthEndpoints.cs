using Dealoware.Api.Speed;
using Dealoware.Api.Auth;
using Dealoware.Api.RateLimiting;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain;
using Dealoware.Domain.Budget;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Dealoware.Api.Endpoints;

public static class AuthEndpoints
{
    /// <summary>T20 (E6.2, task document 3.4): <c>POST /auth/register</c> with open sign-up off.</summary>
    public const string SignUpClosed = "Sign-up is closed. Participants are created through the Platform.";

    /// <summary>T20 (S6, task document 3.4): <c>POST /auth/rotate-key</c> with a bot's key or token.</summary>
    public const string BotKeyThroughPlatform = "A bot's key is replaced through the Platform.";

    /// <summary>
    /// Maps authentication endpoints for participant registration and credential management.
    /// POST /auth/register and POST /auth/token are limited per client address by the database
    /// counters (T18; the numbers in RateLimiting in appsettings). CAPTCHA / proof-of-work remain out
    /// of scope for this PoC. Revoke and rotate-key always check the caller's credential in full
    /// (T18, task document §2.8).
    /// </summary>
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/auth");

        group.MapPost("/register", Register)
            .WithName("Register")
            .WithAuthSpeedLimit(Dealoware.Domain.Speed.SpeedWindow.RegisterKind)
            .Produces<RegisterResponse>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests);

        group.MapPost("/token", IssueToken)
            .WithName("IssueToken")
            .WithAuthSpeedLimit(Dealoware.Domain.Speed.SpeedWindow.TokenKind)
            .Produces<TokenResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status429TooManyRequests);

        group.MapPost("/revoke", Revoke)
            .WithName("Revoke")
            .RequireFreshCallerCheck(allowTokenWithoutKey: true)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest);

        group.MapPost("/rotate-key", RotateKey)
            .WithName("RotateKey")
            .RequireFreshCallerCheck()
            .Produces<RotateKeyResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    /// <summary>
    /// Register a new participant and issue initial API key.
    /// This is a bootstrap endpoint - creates principal + credential in one call.
    /// Stage C #68: Also provisions initial budget for metered invocations.
    /// 
    /// Limited per client address (RateLimiting:AuthRegister, counted in the database: T18).
    /// CAPTCHA / proof-of-work remain out of scope for this PoC.
    /// </summary>
    private static async Task<IResult> Register(
        HttpContext httpContext,
        RegisterRequest? request,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IBudgetService budgetService,
        ILoggerFactory loggerFactory,
        Dealoware.Api.Platform.PlatformSettings platform,
        CancellationToken cancellationToken)
    {
        // T20 (E6.2, task document 2.4): with open sign-up off nothing is made; the counting step
        // has already counted the call against its address, as an open sign-up does.
        if (!platform.OpenSignUp)
        {
            return Results.Json(new { error = SignUpClosed }, statusCode: StatusCodes.Status403Forbidden);
        }

        var logger = loggerFactory.CreateLogger("Dealoware.Api.Auth.Register");
        var partitionKey = AuthRateLimiting.GetPartitionKey(httpContext);
        var xff = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        logger.LogDebug(
            "Register request: PartitionKey={PartitionKey}, XFF={XffPresent}, RemoteIp={RemoteIp}",
            AuthRateLimiting.MaskIp(partitionKey),
            xff is not null,
            AuthRateLimiting.MaskIp(httpContext.Connection.RemoteIpAddress?.ToString()));
        
        // PostgreSQL cannot store U+0000 in text: refused, so it is never a 500.
        if (StoredText.HasNul(request?.DisplayName))
        {
            return Results.BadRequest(new ProblemDetails
            {
                Title = StoredText.NulFault("displayName"),
                Status = StatusCodes.Status400BadRequest
            });
        }

        var participant = Participant.Create(request?.DisplayName);
        var (credential, rawApiKey) = ApiKeyCredential.Create(participant.Id);

        await participantRepository.AddAsync(participant, cancellationToken);
        await apiKeyRepository.AddAsync(credential, cancellationToken);
        await participantRepository.SaveChangesAsync(cancellationToken);

        // Stage C #68: Provision initial budget for the new participant
        // A8-minimum default limit; mature analytics → V3
        await budgetService.EnsureBudgetExistsAsync(participant.Sub, 1000, cancellationToken);

        var response = new RegisterResponse
        {
            Sub = participant.Sub,
            DisplayName = participant.DisplayName,
            ApiKey = rawApiKey,
            ApiKeyPrefix = credential.KeyPrefix,
            CreatedAt = participant.CreatedAt
        };

        return Results.Created($"/auth/participants/{participant.Sub}", response);
    }

    /// <summary>
    /// Issue a JWT token using API key authentication.
    /// The API key must be valid and not revoked.
    /// </summary>
    private static async Task<IResult> IssueToken(
        HttpContext httpContext,
        TokenRequest request,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IIssuedTokenRepository issuedTokenRepository,
        JwtService jwtService,
        ILoggerFactory loggerFactory,
        Dealoware.Infrastructure.Speed.ISpeedCounter speedCounter,
        Dealoware.Infrastructure.Speed.SpeedSettings speedSettings,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("Dealoware.Api.Auth.Token");
        var partitionKey = AuthRateLimiting.GetPartitionKey(httpContext);
        var xff = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        logger.LogDebug(
            "Token request: PartitionKey={PartitionKey}, XFF={XffPresent}, RemoteIp={RemoteIp}",
            AuthRateLimiting.MaskIp(partitionKey),
            xff is not null,
            AuthRateLimiting.MaskIp(httpContext.Connection.RemoteIpAddress?.ToString()));
        
        // T24 (task document 3.2): this route's answer is about the key in the body, not about a
        // credential the header may carry.
        httpContext.Items.Remove(SuspensionNotice.ItemKey);
        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            return Results.Unauthorized();
        }

        var (participant, key, suspension) = await ValidateApiKeyAndGetParticipant(
            request.ApiKey, 
            participantRepository, 
            apiKeyRepository, 
            fieldPolicy,
            cancellationToken);
        if (suspension is not null)
        {
            httpContext.Items[SuspensionNotice.ItemKey] = suspension;
        }

        if (participant is null || key is null)
        {
            return Results.Unauthorized();
        }

        // Review fix (security N3): the key sits in the body, so the counting step could not count
        // it; once it is checked, this call counts against the key's own per-key limit too.
        var keyLimit = await Speed.SpeedLimited.TakeKeyAsync(speedCounter, speedSettings, key.Id, cancellationToken);
        if (keyLimit is not null)
        {
            return keyLimit;
        }

        // T18 (task document §2.2, §2.8): the token names its key, and is recorded as issued to the
        // participant, so a revoke by its ID is the owner's only.
        var (token, jti, expiresAt) = jwtService.IssueToken(participant, key.Id);
        await issuedTokenRepository.AddAsync(
            IssuedToken.Create(jti, participant.Id, key.Id, expiresAt, DateTimeOffset.UtcNow), cancellationToken);
        await issuedTokenRepository.SaveChangesAsync(cancellationToken);
        var expiresIn = (int)(expiresAt - DateTimeOffset.UtcNow).TotalSeconds;

        return Results.Ok(new TokenResponse
        {
            AccessToken = token,
            TokenType = "Bearer",
            ExpiresIn = expiresIn,
            Sub = participant.Sub
        });
    }

    /// <summary>
    /// Revoke a credential (API key or JWT).
    /// Requires authentication via Authorization header, always checked in full (T18).
    /// A token ID is revoked only if it was issued to the caller (recorded at issue) or is the ID
    /// of the token the caller presents; the answer is 204 for every token ID, revoked or not
    /// (T18, owner's decision 7 (b)), so it tells nothing about other people's tokens. The revoked
    /// key's or token's kept check is dropped on this copy at once. A token issued before T18,
    /// which names no key, is accepted here alone of the routes that check in full; it may revoke
    /// only itself (the token ID it presents; any other is answered 204, not revoked) and no key
    /// (401).
    /// </summary>
    private static async Task<IResult> Revoke(
        HttpContext context,
        RevokeRequest request,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IRevokedTokenRepository revokedTokenRepository,
        IIssuedTokenRepository issuedTokenRepository,
        CallerCheck callerCheck,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        var sub = caller.Sub;

        // Re-check fix (question 7): a token issued before T18 names no key, so it cannot be
        // checked against one. It may revoke only itself, the token it presents; any other token
        // ID is answered 204 as for any token that is not the caller's, and a key is not revoked
        // with it (as on the other routes that check in full, it is refused). T20: a pass names
        // no key either, but it is not such a token: it is checked in full as a pass.
        var tokenWithoutKey = caller.Kind == CallerKind.Token && caller.KeyId is null;

        if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            // T20 (task document 2.6): a pass never revokes a key.
            if (caller.IsPass)
            {
                return Results.Json(new { error = Dealoware.Api.Auth.CallerScopeGate.PassNotHere }, statusCode: StatusCodes.Status403Forbidden);
            }

            if (tokenWithoutKey)
            {
                return Results.Unauthorized();
            }

            var keyPrefix = ExtractKeyPrefix(request.ApiKey);
            if (keyPrefix is null)
            {
                return Results.BadRequest(new ProblemDetails 
                { 
                    Title = "Invalid API key format",
                    Status = StatusCodes.Status400BadRequest
                });
            }

            var credential = await apiKeyRepository.GetByKeyPrefixAsync(keyPrefix, cancellationToken);
            if (credential is null || !credential.VerifyKey(request.ApiKey))
            {
                return Results.BadRequest(new ProblemDetails 
                { 
                    Title = "API key not found or already revoked",
                    Status = StatusCodes.Status400BadRequest
                });
            }

            var participant = await participantRepository.GetByIdAsync(credential.ParticipantId, cancellationToken);
            if (participant?.Sub != sub)
            {
                return Results.Forbid();
            }

            credential.Revoke();
            await apiKeyRepository.SaveChangesAsync(cancellationToken);
            callerCheck.DropKey(credential.Id);
            return Results.NoContent();
        }

        if (!string.IsNullOrWhiteSpace(request.TokenJti))
        {
            // Only the caller's own token: the one it presents, or one recorded as issued to it.
            var presented = string.Equals(request.TokenJti, caller.Jti, StringComparison.Ordinal);
            // A token ID holding U+0000 was never issued (and PostgreSQL could not look it up):
            // not the caller's, so 204 as for any other token that is not.
            var own = presented
                      || (!tokenWithoutKey
                          && !StoredText.HasNul(request.TokenJti)
                          && await issuedTokenRepository.IsIssuedToAsync(request.TokenJti, caller.ParticipantId, cancellationToken));
            if (!own)
            {
                return Results.NoContent();
            }

            var isAlreadyRevoked = await revokedTokenRepository.IsRevokedAsync(request.TokenJti, cancellationToken);
            if (isAlreadyRevoked)
            {
                return Results.NoContent();
            }

            // T20 (task document 2.6, C3): added only where the ID is not there yet, so a revoke
            // racing a session's end (or another revoke of the same ID) answers 204 as well.
            var now = clock.GetUtcNow();
            await revokedTokenRepository.AddIfAbsentAsync(request.TokenJti, sub, now.AddDays(7), now, cancellationToken);
            callerCheck.DropToken(request.TokenJti);
            return Results.NoContent();
        }

        return Results.BadRequest(new ProblemDetails 
        { 
            Title = "Either ApiKey or TokenJti must be provided",
            Status = StatusCodes.Status400BadRequest
        });
    }

    /// <summary>
    /// Rotate API key - revoke current key and issue a new one.
    /// Requires authentication via the current API key in Authorization header, always checked in
    /// full (T18: a key cancelled on another copy cannot make itself a new key). The revoked key's
    /// kept check is dropped on this copy at once.
    /// </summary>
    private static async Task<IResult> RotateKey(
        HttpContext context,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CallerCheck callerCheck,
        CancellationToken cancellationToken)
    {
        var (sub, apiKeyUsed) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (sub is null)
        {
            return Results.Unauthorized();
        }

        // T20 (task document 2.5, 2.6): a pass never makes a key the Platform could keep, and a
        // bot's key is replaced through the Platform (PRD decision 70), so a key made here could
        // not outlive the bot's cancellation.
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        if (caller is { IsPass: true })
        {
            return Results.Json(new { error = Dealoware.Api.Auth.CallerScopeGate.PassNotHere }, statusCode: StatusCodes.Status403Forbidden);
        }

        if (caller is { IsBot: true })
        {
            return Results.Json(new { error = BotKeyThroughPlatform }, statusCode: StatusCodes.Status403Forbidden);
        }

        var participant = await participantRepository.GetBySubAsync(sub, cancellationToken);
        if (participant is null)
        {
            return Results.Unauthorized();
        }

        string? revokedPrefix = null;
        Guid? revokedKey = null;

        if (!string.IsNullOrWhiteSpace(apiKeyUsed))
        {
            var keyPrefix = ExtractKeyPrefix(apiKeyUsed);
            if (keyPrefix is not null)
            {
                var oldCredential = await apiKeyRepository.GetByKeyPrefixAsync(keyPrefix, cancellationToken);
                if (oldCredential is not null && oldCredential.ParticipantId == participant.Id)
                {
                    oldCredential.Revoke();
                    revokedPrefix = oldCredential.KeyPrefix;
                    revokedKey = oldCredential.Id;
                }
            }
        }

        var (newCredential, rawApiKey) = ApiKeyCredential.Create(participant.Id);
        await apiKeyRepository.AddAsync(newCredential, cancellationToken);
        await apiKeyRepository.SaveChangesAsync(cancellationToken);
        if (revokedKey is { } dropped)
        {
            callerCheck.DropKey(dropped);
        }

        return Results.Ok(new RotateKeyResponse
        {
            ApiKey = rawApiKey,
            ApiKeyPrefix = newCredential.KeyPrefix,
            RevokedKeyPrefix = revokedPrefix ?? ""
        });
    }

    /// <summary>
    /// The key's participant and the key; neither when it does not work. T24: a working key of a
    /// suspended participant gives neither, and the notice for the answer.
    /// </summary>
    private static async Task<(Participant? Participant, ApiKeyCredential? Key, SuspensionNotice? Suspension)> ValidateApiKeyAndGetParticipant(
        string apiKey,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var keyPrefix = ExtractKeyPrefix(apiKey);
        if (keyPrefix is null) return (null, null, null);

        var credential = await apiKeyRepository.GetByKeyPrefixAsync(keyPrefix, cancellationToken);
        if (credential is null || !credential.VerifyKey(apiKey)) return (null, null, null);

        var participant = await participantRepository.GetByIdAsync(credential.ParticipantId, cancellationToken);
        if (participant is null || participant.DeletedAt is not null) return (null, null, null);
        if (!participant.IsActive)
        {
            var isAssistant = string.Equals(credential.EffectiveScope, Bot.ScopeAssistant, StringComparison.Ordinal);
            return (null, null, SuspensionNotice.Of(participant, isAssistant, fieldPolicy));
        }

        return (participant, credential, null);
    }

    /// <summary>
    /// The prefix a key is looked up by; null for a key not of the form. A prefix holding U+0000
    /// is not of the form: no key has it, and PostgreSQL could not look it up. (U+0000 elsewhere
    /// in the key never reaches the database: the key is only checked against its hash.)
    /// </summary>
    private static string? ExtractKeyPrefix(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        
        var parts = apiKey.Split('_');
        if (parts.Length >= 2 && parts[0] == "dlw")
        {
            return StoredText.HasNul(parts[1]) ? null : parts[1];
        }
        return null;
    }
}
