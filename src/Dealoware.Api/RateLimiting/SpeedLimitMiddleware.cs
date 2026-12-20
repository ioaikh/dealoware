using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Admin;

namespace Dealoware.Api.RateLimiting;

/// <summary>
/// T18 (E6.5, API-3): every endpoint is limited per key and per address.
/// The count is in the database, so every copy of the engine shares it.
/// A refused caller is told, in Retry-After, when to try again.
/// </summary>
public sealed class SpeedLimitMiddleware
{
    private readonly RequestDelegate _next;

    public SpeedLimitMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, ISpeedGate gate, IIpHasher ipHasher)
    {
        var address = context.Connection.RemoteIpAddress?.ToString();
        var decision = await gate.TakeCallAsync(
            ReadCredential(context),
            ipHasher.Hash(string.IsNullOrEmpty(address) ? "unknown" : address),
            context.RequestAborted);
        if (!decision.Allowed)
        {
            await SpeedLimited.WriteAsync(context, decision.RetryAfterSeconds);
            return;
        }

        await _next(context);
    }

    /// <summary>The raw key or token, without its scheme. Null when the header is absent.</summary>
    public static string? ReadCredential(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("Authorization", out var header))
            return null;
        var value = header.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(value))
            return null;

        const string bearer = "Bearer ";
        const string apiKey = "ApiKey ";
        if (value.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
            return value[bearer.Length..].Trim();
        if (value.StartsWith(apiKey, StringComparison.OrdinalIgnoreCase))
            return value[apiKey.Length..].Trim();
        return null;
    }
}

/// <summary>429 with Retry-After, the same body the auth limiter already uses.</summary>
public static class SpeedLimited
{
    public static IResult Result(int retryAfterSeconds) => new Body(retryAfterSeconds);

    public static Task WriteAsync(HttpContext context, int retryAfterSeconds)
        => Result(retryAfterSeconds).ExecuteAsync(context);

    private sealed class Body(int seconds) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var retry = Math.Max(1, seconds);
            httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            httpContext.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await httpContext.Response.WriteAsJsonAsync(
                new RateLimitRejectedResponse(
                    AuthRateLimiting.RateLimitedErrorCode,
                    "Too many requests. Retry after the number of seconds in the Retry-After header.",
                    retry),
                httpContext.RequestAborted);
        }
    }
}
