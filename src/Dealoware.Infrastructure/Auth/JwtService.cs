using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Dealoware.Domain.Participants;
using Microsoft.IdentityModel.Tokens;

namespace Dealoware.Infrastructure.Auth;

/// <summary>
/// JWT token service for issuing and validating tokens.
/// Uses OIDC-shaped claims for interoperability.
/// </summary>
public class JwtService
{
    private readonly JwtSettings _settings;
    private readonly IRevokedTokenRepository _revokedTokenRepository;
    private readonly SigningCredentials _signingCredentials;
    private readonly TokenValidationParameters _validationParameters;

    public const string Issuer = "dealoware";
    public const string Audience = "dealoware-api";

    /// <summary>
    /// T18 (task document §2.2): the claim that names the key a token was issued from, so the token
    /// counts against that key and stops working with it. A token issued before T18 has none.
    /// </summary>
    public const string KeyClaim = "dlw_key";

    /// <summary>
    /// T20 (task document 2.6): a pass's own audience, so the token check (audience
    /// <see cref="Audience"/>) refuses a pass everywhere, and a token is never accepted as a pass.
    /// </summary>
    public const string PassAudience = "dealoware-pass";

    /// <summary>T20: the claim a pass carries with the SHA-256 of the Platform's session reference.</summary>
    public const string SessionClaim = "dlw_session";

    /// <summary>T20 (task document 2.6, 3.1): a pass lasts 5 minutes.</summary>
    public static readonly TimeSpan PassLifetime = TimeSpan.FromMinutes(5);

    /// <summary>T20 (task document 2.6, 3.1): at most 30 seconds of clock skew for a pass.</summary>
    public static readonly TimeSpan PassClockSkew = TimeSpan.FromSeconds(30);

    private readonly SymmetricSecurityKey _key;

    public JwtService(JwtSettings settings, IRevokedTokenRepository revokedTokenRepository)
    {
        _settings = settings;
        _revokedTokenRepository = revokedTokenRepository;

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.SigningKey));
        _key = key;
        _signingCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        _validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = key,
            // Tokens are issued with HS256 only; reject any other alg (e.g. HS384/HS512, none).
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ClockSkew = TimeSpan.FromMinutes(1)
        };
    }

    /// <summary>
    /// Issues a JWT token for a participant.
    /// Returns the token string and its unique JTI for revocation purposes.
    /// T18: the token names the key it was issued from (<see cref="KeyClaim"/>).
    /// </summary>
    public (string Token, string Jti, DateTimeOffset ExpiresAt) IssueToken(Participant participant, Guid keyId)
    {
        var jti = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddMinutes(_settings.TokenLifetimeMinutes);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, participant.Sub),
            new Claim(JwtRegisteredClaimNames.Jti, jti),
            new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
            new Claim(JwtRegisteredClaimNames.Iss, Issuer),
            new Claim(JwtRegisteredClaimNames.Aud, Audience),
            new Claim(KeyClaim, keyId.ToString("D"))
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: _signingCredentials
        );

        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);
        return (tokenString, jti, expiresAt);
    }

    /// <summary>
    /// Validates a JWT token and returns the claims principal if valid.
    /// Checks revocation list as part of validation.
    /// </summary>
    public async Task<(bool IsValid, ClaimsPrincipal? Principal, string? Error)> ValidateTokenAsync(
        string token, 
        CancellationToken cancellationToken = default)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            var principal = handler.ValidateToken(token, _validationParameters, out var validatedToken);

            var jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
            if (!string.IsNullOrEmpty(jti))
            {
                var isRevoked = await _revokedTokenRepository.IsRevokedAsync(jti, cancellationToken);
                if (isRevoked)
                {
                    return (false, null, "Token has been revoked");
                }
            }

            return (true, principal, null);
        }
        catch (SecurityTokenExpiredException)
        {
            return (false, null, "Token has expired");
        }
        catch (SecurityTokenInvalidSignatureException)
        {
            return (false, null, "Invalid token signature");
        }
        catch (SecurityTokenException ex)
        {
            return (false, null, $"Invalid token: {ex.Message}");
        }
        catch (ArgumentException ex)
        {
            return (false, null, $"Invalid token format: {ex.Message}");
        }
        catch (Exception)
        {
            return (false, null, "Invalid token");
        }
    }

    /// <summary>
    /// T20 (E6.1 power 2, task document 2.6): a pass for one participant, signed with the token
    /// signing key, of audience <see cref="PassAudience"/>, lasting <see cref="PassLifetime"/> from
    /// <paramref name="now"/>, bound to the session by the hash of its reference. It names no key.
    /// </summary>
    public (string Pass, string Jti, DateTimeOffset ExpiresAt) IssuePass(Participant participant, string sessionHash, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(participant);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionHash);
        var jti = Guid.NewGuid().ToString();
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        var expiresAt = issuedAt + PassLifetime;
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, participant.Sub),
            new Claim(JwtRegisteredClaimNames.Jti, jti),
            new Claim(JwtRegisteredClaimNames.Iat, issuedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new Claim(SessionClaim, sessionHash)
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: PassAudience,
            claims: claims,
            notBefore: issuedAt.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: _signingCredentials);
        return (new JwtSecurityTokenHandler().WriteToken(token), jti, expiresAt);
    }

    /// <summary>
    /// T20 (task document 2.6): whether a bearer credential is shaped as a pass (a token whose
    /// audience, read without checking anything, is <see cref="PassAudience"/>). Only the shape:
    /// the check is <see cref="ValidatePassAsync"/>.
    /// </summary>
    public static bool LooksLikePass(string credential)
    {
        if (string.IsNullOrWhiteSpace(credential) || credential.Count(c => c == '.') != 2)
            return false;
        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(credential))
                return false;
            var jwt = handler.ReadJwtToken(credential);
            return jwt.Audiences.Contains(PassAudience, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// T20 (task document 2.6): a pass's check: the signature (HS256 only), the issuer, the
    /// audience <see cref="PassAudience"/>, the lifetime against <paramref name="now"/> with at most
    /// <see cref="PassClockSkew"/>, and its <c>jti</c> not revoked. The participant and whether
    /// the request is signed by the Platform are the caller check's.
    /// </summary>
    public async Task<(bool IsValid, ClaimsPrincipal? Principal)> ValidatePassAsync(
        string pass,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = PassAudience,
            // The lifetime is checked below against the engine's clock (TimeProvider).
            ValidateLifetime = false,
            RequireExpirationTime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _key,
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ClockSkew = TimeSpan.Zero
        };

        try
        {
            var handler = new JwtSecurityTokenHandler();
            var principal = handler.ValidateToken(pass, parameters, out var validated);
            var utcNow = now.UtcDateTime;
            if (validated.ValidTo == DateTime.MinValue || utcNow > validated.ValidTo + PassClockSkew)
                return (false, null);
            if (validated.ValidFrom != DateTime.MinValue && utcNow < validated.ValidFrom - PassClockSkew)
                return (false, null);
            var jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
            if (string.IsNullOrEmpty(jti) || await _revokedTokenRepository.IsRevokedAsync(jti, cancellationToken))
                return (false, null);
            return (true, principal);
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    /// <summary>
    /// Extracts the sub claim from a claims principal.
    /// </summary>
    public static string? GetSubFromPrincipal(ClaimsPrincipal principal)
    {
        return principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value 
            ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    }
}

/// <summary>
/// JWT configuration settings.
/// Values should come from environment variables - never commit real secrets.
/// </summary>
public class JwtSettings
{
    /// <summary>
    /// Signing key for JWT tokens. Must be at least 32 bytes (UTF-8) outside Development.
    /// Source: DEALOWARE_JWT_SIGNING_KEY environment variable.
    /// </summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>
    /// Token lifetime in minutes. Default: 60 minutes.
    /// Source: DEALOWARE_JWT_LIFETIME_MINUTES environment variable.
    /// </summary>
    public int TokenLifetimeMinutes { get; set; } = 60;
}
