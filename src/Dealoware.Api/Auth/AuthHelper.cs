using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;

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
    /// <summary>
    /// Extracts and validates the authenticated principal's sub claim from Authorization header.
    /// Returns (sub, apiKeyUsedIfAny) tuple.
    /// <para>
    /// T18 (E6.6, task document §2.8): the check is <see cref="CallerCheck"/>'s. The counting step
    /// has usually checked the request's credential already, and the result is kept on the request,
    /// so this does not check again. A route marked for a fresh check
    /// (<see cref="Speed.FreshCallerCheckMetadata"/>) never uses a kept result. The repositories and
    /// the token service are kept in the signature for the callers; the check takes its own from
    /// the request's services.
    /// </para>
    /// </summary>
    public static async Task<(string? Sub, string? ApiKeyUsed)> GetAuthenticatedSub(
        HttpContext context,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken = default)
    {
        var caller = await GetCallerAsync(context, cancellationToken);
        if (caller is null)
        {
            return (null, null);
        }

        return (caller.Sub, caller.IsApiKey ? CallerCheck.CredentialOf(context)?.Credential : null);
    }

    /// <summary>The request's checked caller, or null when it has no valid credential.</summary>
    public static Task<CheckedCaller?> GetCallerAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        var (fresh, tokenWithoutKeyAllowed) = CallerCheck.CheckOf(context.GetEndpoint());
        return context.RequestServices.GetRequiredService<CallerCheck>().CallerOfAsync(context, fresh, cancellationToken, tokenWithoutKeyAllowed);
    }
}
