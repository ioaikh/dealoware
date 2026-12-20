using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Dealoware.Api.Auth;

/// <summary>
/// Helper for extracting authenticated principal from Authorization header.
/// Supports both JWT Bearer tokens and API keys.
/// 
/// Authorization header formats:
/// - Bearer {jwt_token}     - JWT Bearer token
/// - ApiKey {api_key}       - API key authentication
/// - Bearer {api_key}       - API key as bearer (also supported)
/// 
/// IMPORTANT: Tokens in query strings or request bodies are NOT supported
/// and will be rejected. Authorization header is the only valid transport.
/// </summary>
public static class AuthHelper
{
    public const string AssistantRefusedItem = "dealoware.assistant-key-refused";

    private const string BearerScheme = "Bearer";
    private const string ApiKeyScheme = "ApiKey";

    /// <summary>
    /// Extracts and validates the authenticated principal's sub claim from Authorization header.
    /// Returns (sub, apiKeyUsedIfAny) tuple.
    /// </summary>
    public static async Task<(string? Sub, string? ApiKeyUsed)> GetAuthenticatedSub(
        HttpContext context,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken = default)
    {
        if (!context.Request.Headers.TryGetValue(HeaderNames.Authorization, out var authHeader))
        {
            return (null, null);
        }

        var authValue = authHeader.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authValue))
        {
            return (null, null);
        }

        if (authValue.StartsWith(BearerScheme + " ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authValue[(BearerScheme.Length + 1)..].Trim();
            return await ValidateCredential(context, token, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        }

        if (authValue.StartsWith(ApiKeyScheme + " ", StringComparison.OrdinalIgnoreCase))
        {
            var apiKey = authValue[(ApiKeyScheme.Length + 1)..].Trim();
            if (apiKey.StartsWith(UserPass.Prefix, StringComparison.Ordinal))
                return await ValidatePass(context, apiKey, participantRepository, cancellationToken);
            var hit = await ValidateApiKey(apiKey, participantRepository, apiKeyRepository, cancellationToken);
            if (BlockAssistant(context, hit.Scope))
                return (null, null);
            return (hit.Sub, hit.Sub is not null ? apiKey : null);
        }

        return (null, null);
    }

    private static async Task<(string? Sub, string? ApiKeyUsed)> ValidateCredential(
        HttpContext context,
        string credential,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        if (credential.StartsWith(UserPass.Prefix, StringComparison.Ordinal))
            return await ValidatePass(context, credential, participantRepository, cancellationToken);

        if (credential.StartsWith("dlw_"))
        {
            var hit = await ValidateApiKey(credential, participantRepository, apiKeyRepository, cancellationToken);
            if (BlockAssistant(context, hit.Scope))
                return (null, null);
            return (hit.Sub, hit.Sub is not null ? credential : null);
        }

        if (CallerCheck.TryGet(credential, out var cachedSub))
            return (cachedSub, null);

        var (isValid, principal, _) = await jwtService.ValidateTokenAsync(credential, cancellationToken);
        if (!isValid || principal is null)
        {
            return (null, null);
        }

        var sub2 = JwtService.GetSubFromPrincipal(principal);
        if (string.IsNullOrEmpty(sub2))
        {
            return (null, null);
        }

        // A soft-deleted participant is refused exactly like an inactive one
        // (the repository already leaves it out; this keeps the rule here too).
        var participant = await participantRepository.GetBySubAsync(sub2, cancellationToken);
        if (participant is null || participant.DeletedAt is not null)
        {
            CallerCheck.Remember(credential, null);
            return (null, null);
        }
        if (!participant.IsActive)
            throw new AccountSuspendedException(ReasonOf(participant));

        CallerCheck.Remember(credential, sub2);
        return (sub2, null);
    }

    private static async Task<CallerCheck.CallerHit> ValidateApiKey(
        string apiKey,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        CancellationToken cancellationToken)
    {
        if (CallerCheck.TryGetCaller(apiKey, out var cached))
            return cached;

        var keyPrefix = ExtractKeyPrefix(apiKey);
        if (keyPrefix is null)
        {
            CallerCheck.Remember(apiKey, null);
            return default;
        }

        var credential = await apiKeyRepository.GetByKeyPrefixAsync(keyPrefix, cancellationToken);
        if (credential is null || !credential.VerifyKey(apiKey))
        {
            CallerCheck.Remember(apiKey, null);
            return default;
        }

        var participant = await participantRepository.GetByIdAsync(credential.ParticipantId, cancellationToken);
        if (participant is null || participant.DeletedAt is not null)
        {
            CallerCheck.Remember(apiKey, null);
            return default;
        }
        if (!participant.IsActive)
            throw new AccountSuspendedException(ReasonOf(participant));

        CallerCheck.Remember(apiKey, participant.Sub, credential.Scope);
        return new CallerCheck.CallerHit(participant.Sub, credential.Scope);
    }

    private static async Task<(string? Sub, string? ApiKeyUsed)> ValidatePass(
        HttpContext context,
        string token,
        IParticipantRepository participantRepository,
        CancellationToken cancellationToken)
    {
        if (CallerCheck.TryGet(token, out var cached))
            return (cached, null);

        var db = context.RequestServices.GetRequiredService<DealowareDbContext>();
        var hash = ApiKeyCredential.HashKey(token);
        var pass = await db.UserPasses.AsNoTracking().FirstOrDefaultAsync(p => p.TokenHash == hash, cancellationToken);
        if (pass is null || !pass.IsCurrent(DateTimeOffset.UtcNow))
        {
            CallerCheck.Remember(token, null);
            return (null, null);
        }

        var participant = await participantRepository.GetBySubAsync(pass.ParticipantSub, cancellationToken);
        if (participant is null || participant.DeletedAt is not null)
        {
            CallerCheck.Remember(token, null);
            return (null, null);
        }
        if (!participant.IsActive)
            throw new AccountSuspendedException(ReasonOf(participant));

        CallerCheck.Remember(token, participant.Sub);
        return (participant.Sub, null);
    }

    private static bool BlockAssistant(HttpContext context, string? scope)
    {
        if (scope != ApiKeyCredential.AssistantScope || context.Request.Path.StartsWithSegments("/assistant"))
            return false;
        context.Items[AssistantRefusedItem] = true;
        return true;
    }

    private static string ReasonOf(Participant participant)
        => string.IsNullOrWhiteSpace(participant.SuspensionReason) ? "Suspended." : participant.SuspensionReason;

    private static string? ExtractKeyPrefix(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        
        var parts = apiKey.Split('_');
        if (parts.Length >= 2 && parts[0] == "dlw")
        {
            return parts[1];
        }
        return null;
    }
}
