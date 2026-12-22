namespace Dealoware.Api.RateLimiting;

/// <summary>
/// Fixed-window limits of the auth bootstrap endpoints, per address. Bound from configuration
/// section "RateLimiting". Since T18 the database counters read them (task document §2.1), so
/// they hold across copies; each window starts at a whole multiple of its length on the
/// database's clock.
/// </summary>
public sealed class AuthRateLimitOptions
{
    public const string SectionName = "RateLimiting";

    public EndpointLimit AuthRegister { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };
    public EndpointLimit AuthToken { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };

    public sealed class EndpointLimit
    {
        /// <summary>Max requests per address within the window.</summary>
        public int PermitLimit { get; set; } = 10;

        /// <summary>Fixed window length in seconds.</summary>
        public int WindowSeconds { get; set; } = 60;
    }
}
