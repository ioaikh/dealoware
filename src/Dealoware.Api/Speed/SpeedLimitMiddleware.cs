using System.Data.Common;
using System.Globalization;
using Dealoware.Api.Admin;
using Dealoware.Api.Auth;
using Dealoware.Api.RateLimiting;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Speed;
using Microsoft.Extensions.Options;

namespace Dealoware.Api.Speed;

/// <summary>
/// T18 (E6.5, task document §2.1 to §2.7): the one counting step every request passes, after
/// <c>UseForwardedHeaders</c>, the admin host gate, the static files and routing, and before the
/// endpoint runs. In order:
/// <list type="number">
/// <item>The copy's memory is asked whether the address is already over a limit, with no database
/// work and no credential lookup.</item>
/// <item>The caller's credential is read once (<see cref="CallerCheck"/>; never on the admin host,
/// which is counted per address only) and kept on the request, so the endpoint's own sign-in check
/// reuses it.</item>
/// <item>Every counter that applies is taken in one database statement
/// (<see cref="ISpeedCounter"/>), unless the copy's memory already refuses it.</item>
/// </list>
/// A refusal is 429 with <c>Retry-After</c> and the auth limits' body; a counter that cannot be
/// written is 503 (fail closed). <c>GET /health</c> is left out.
/// <para>
/// T20 (task document 2.10): with a Platform identity set, a <c>Dealoware-Platform</c> header is
/// checked first, where a credential is read (not on the admin host's paths, not on
/// <c>/health</c>), with no database work (<see cref="Platform.PlatformSignature"/>). A signed call
/// is not counted against its address: it is counted against the one subject <c>platform</c>
/// (<c>speed-platform-per-minute</c>), and its credential, if any, as any other. A header that is
/// not valid is counted against the address as an unsigned call is (the copy's memory first), and
/// answered 429 when that count is over, otherwise 401 with <c>WWW-Authenticate:
/// Dealoware-Platform</c>; no credential is read for it. A pass on a call that is not signed is
/// 401 once counted. With no Platform identity the header is ignored everywhere.
/// </para>
/// <para>
/// T28 (P1.2): a signed call whose nonce an accepted call used already
/// (<see cref="Platform.PlatformNonces"/>) is refused as a header that is not valid is, against its
/// address and not the Platform's count. The nonce is taken last, once the call is through every
/// limit, so the copy holds no more of them than the Platform's limit lets in. A copy that can hold
/// no more answers a version 2 call 503; version 1 goes on as before.
/// </para>
/// </summary>
public sealed class SpeedLimitMiddleware
{
    /// <summary>The window of the per-minute limits.</summary>
    public const int MinuteSeconds = 60;

    public const string Unavailable = "Try again shortly.";

    public const int UnavailableRetryAfterSeconds = 5;

    /// <summary>The per-key counter's subject for a token that names no key: its participant's ID after this.</summary>
    public const string OldTokenSubjectPrefix = "participant:";

    private readonly RequestDelegate _next;
    private readonly ILogger<SpeedLimitMiddleware> _logger;
    private readonly AuthRateLimitOptions _authLimits;
    private long _lastWarningTicks = DateTimeOffset.MinValue.UtcTicks;

    public SpeedLimitMiddleware(RequestDelegate next, ILogger<SpeedLimitMiddleware> logger, IOptions<AuthRateLimitOptions> authLimits)
    {
        _next = next;
        _logger = logger;
        _authLimits = authLimits.Value;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ISpeedCounter counter,
        SpeedMemory memory,
        SpeedSettings settings,
        CallerCheck callerCheck,
        IIpHasher ipHasher,
        TimeProvider clock,
        Platform.PlatformSettings platform,
        Platform.PlatformSignatureWarnings platformWarnings,
        Platform.PlatformNonces platformNonces)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<SpeedExemptMetadata>() is not null)
        {
            await _next(context);
            return;
        }

        var cancellationToken = context.RequestAborted;
        var limits = await settings.CurrentAsync(cancellationToken);
        var addressText = SpeedAddress.Text(context.Connection.RemoteIpAddress);
        var address = ipHasher.Hash(addressText);
        var adminPath = context.Request.Path.StartsWithSegments(AdminHostMiddleware.AdminPathPrefix);

        // T20 (task document 2.10): the Platform's signature, before the address count, with no
        // database work; only where a credential is read, and only with a Platform identity.
        Platform.PlatformCall? platformCall = null;
        string? platformRefusal = null;
        if (!adminPath && platform.IdentitySet && context.Request.Headers.ContainsKey(Platform.PlatformSignature.HeaderName))
        {
            (platformCall, platformRefusal) = await Platform.PlatformSignature.VerifyAsync(context, platform, clock.GetUtcNow(), cancellationToken);
            if (platformCall is not null && platformNonces.IsUsed(platformCall))
                (platformCall, platformRefusal) = (null, Platform.PlatformSignature.Replay);
            if (platformCall is not null)
                context.Items[Platform.PlatformSignature.ItemKey] = platformCall;
            else
                platformWarnings.Report(_logger, clock, MaskedAddress(addressText), platformRefusal!);
        }

        // 1. The address's own counters (or, for a signed call, the Platform's), asked of the
        // copy's memory before anything else.
        var asks = new List<SpeedAsk>();
        if (platformCall is not null)
        {
            asks.Add(new SpeedAsk(
                new SpeedTake(SpeedWindow.PlatformKind, SpeedWindow.PlatformSubject, MinuteSeconds), limits.PlatformPerMinute, SpeedLimit.PlatformPerMinuteKey));
        }
        else
        {
            asks.Add(new SpeedAsk(new SpeedTake(SpeedWindow.AddressKind, address, MinuteSeconds), limits.AddressPerMinute, SpeedLimit.AddressPerMinuteKey));
            if (endpoint?.Metadata.GetMetadata<SpeedAuthLimitMetadata>() is { } auth && AuthLimitOf(auth.Kind) is { } authLimit)
            {
                asks.Add(new SpeedAsk(
                    new SpeedTake(auth.Kind, address, Math.Max(1, authLimit.WindowSeconds)),
                    Math.Max(1, authLimit.PermitLimit),
                    $"RateLimiting:{(auth.Kind == SpeedWindow.RegisterKind ? "AuthRegister" : "AuthToken")}"));
            }
        }

        if (memory.Refuses(asks) is { } early)
        {
            await SpeedLimited.WriteRateLimitedAsync(context, early);
            return;
        }

        // 2. The credential, read once, never on the admin host, nor for a refused Platform header.
        CheckedCaller? caller = null;
        if (!adminPath && platformRefusal is null)
        {
            var (fresh, tokenWithoutKeyAllowed) = CallerCheck.CheckOf(endpoint);
            caller = await callerCheck.CallerOfAsync(context, fresh, cancellationToken, tokenWithoutKeyAllowed);
        }

        if (caller is not null)
        {
            var participant = caller.ParticipantId.ToString("D");
            if (caller.KeyId is { } keyId)
                asks.Add(new SpeedAsk(new SpeedTake(SpeedWindow.KeyKind, keyId.ToString("D"), MinuteSeconds), limits.KeyPerMinute, SpeedLimit.KeyPerMinuteKey));
            else if (caller.IsPass && caller.Jti is { } passJti)
                // T20 (task document 2.10): a pass counts its jti as the key.
                asks.Add(new SpeedAsk(new SpeedTake(SpeedWindow.KeyKind, passJti, MinuteSeconds), limits.KeyPerMinute, SpeedLimit.KeyPerMinuteKey));
            else
                // Review fix (security N2): a token issued before T18 names no key; its every call
                // counts under its participant, with the per-key number (task document 2.2).
                asks.Add(new SpeedAsk(new SpeedTake(SpeedWindow.KeyKind, OldTokenSubjectPrefix + participant, MinuteSeconds), limits.KeyPerMinute, SpeedLimit.KeyPerMinuteKey));
            if (IsChanging(context.Request.Method))
                asks.Add(new SpeedAsk(new SpeedTake(SpeedWindow.ChangesKind, participant, MinuteSeconds), limits.ChangesPerMinute, SpeedLimit.ParticipantChangesPerMinuteKey));
            if (endpoint?.Metadata.GetMetadata<SpeedSearchMetadata>() is not null)
                asks.Add(new SpeedAsk(new SpeedTake(SpeedWindow.SearchesKind, participant, MinuteSeconds), limits.SearchesPerMinute, SpeedLimit.ParticipantSearchesPerMinuteKey));
        }

        // 3. Every counter in one statement, unless the copy's memory refuses first.
        if (memory.RefusesOrSendsOn(asks) is { } wait)
        {
            await SpeedLimited.WriteRateLimitedAsync(context, wait);
            return;
        }

        IReadOnlyList<SpeedCount> counts;
        try
        {
            counts = await counter.TakeAsync(asks.Select(a => a.Take).ToList(), cancellationToken);
        }
        catch (SpeedCounterUnavailableException ex)
        {
            // Re-check fix: the count is given back only when no connection was obtained. A
            // statement that was sent and then failed or timed out may have counted, and giving it
            // back would let one subject keep the counter's connections full during an outage.
            if (!ex.StatementSent)
                memory.Unsend(asks);
            WarnAtMostOnceAMinute(clock, ex);
            await SpeedLimited.WriteUnavailableAsync(context);
            return;
        }

        memory.Record(asks, counts);

        int? refuse = null;
        foreach (var count in counts)
        {
            var ask = asks.First(a => a.Take.Kind == count.Kind && a.Take.Subject == count.Subject);
            if (count.Count <= ask.Limit)
                continue;
            refuse = Math.Max(refuse ?? 0, count.SecondsLeft);
            if (count.Count == ask.Limit + 1)
            {
                // One line per subject and window: the first time it passes the limit. Never the
                // key, the token or the full address.
                _logger.LogInformation(
                    "[SpeedLimits] Limit reached: {Limit}, Address={Address}, Route={Route}, RetryAfter={RetryAfter}s",
                    ask.LimitName,
                    AuthRateLimiting.MaskIp(addressText.EndsWith("/64", StringComparison.Ordinal) ? addressText[..^3] : addressText),
                    RouteName(context),
                    count.SecondsLeft);
            }
        }

        if (refuse is { } seconds)
        {
            await SpeedLimited.WriteRateLimitedAsync(context, seconds);
            return;
        }

        // T20: a Platform header that is not valid, or a pass on a call that is not signed, once
        // counted: 401, no body.
        if (platformRefusal is not null || context.Items.ContainsKey(CallerCheck.PassUnsignedItemKey))
        {
            Unauthorized(context, challenge: platformRefusal is not null);
            return;
        }

        // T28: the call is through; its nonce is spent on this copy before anything is done for it.
        if (platformCall is not null)
        {
            switch (platformNonces.Use(platformCall))
            {
                case Platform.PlatformNonceUse.Used:
                    platformWarnings.Report(_logger, clock, MaskedAddress(addressText), Platform.PlatformSignature.Replay);
                    Unauthorized(context, challenge: true);
                    return;
                case Platform.PlatformNonceUse.TooLate:
                    platformWarnings.Report(_logger, clock, MaskedAddress(addressText), Platform.PlatformSignature.Time);
                    Unauthorized(context, challenge: true);
                    return;
                case Platform.PlatformNonceUse.Full when platformCall.Version == 2:
                    platformNonces.WarnFull(_logger);
                    await SpeedLimited.WriteUnavailableAsync(context);
                    return;
            }
        }

        await _next(context);
    }

    private static void Unauthorized(HttpContext context, bool challenge)
    {
        if (challenge)
            context.Response.Headers.WWWAuthenticate = Platform.PlatformSignature.Challenge;
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    }

    /// <summary>The address as the logs show it: masked, never whole.</summary>
    public static string MaskedAddress(string addressText)
        => AuthRateLimiting.MaskIp(addressText.EndsWith("/64", StringComparison.Ordinal) ? addressText[..^3] : addressText);

    private AuthRateLimitOptions.EndpointLimit? AuthLimitOf(string kind) => kind switch
    {
        SpeedWindow.RegisterKind => _authLimits.AuthRegister,
        SpeedWindow.TokenKind => _authLimits.AuthToken,
        _ => null,
    };

    /// <summary>A changing call: <c>POST</c>, <c>PUT</c>, <c>PATCH</c> or <c>DELETE</c>.</summary>
    public static bool IsChanging(string method)
        => HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    private static string RouteName(HttpContext context)
        => context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName
           ?? context.GetEndpoint()?.DisplayName
           ?? "(no route)";

    /// <summary>
    /// One Warning line a minute. T67: whether the statement was sent, the types of the fault and of
    /// the one inside it, and the database's error code, so the line tells a full counter, a
    /// connection that did not open and a statement that failed apart. Never a message: one can name
    /// the database's host or a value.
    /// </summary>
    private void WarnAtMostOnceAMinute(TimeProvider clock, SpeedCounterUnavailableException ex)
    {
        var now = clock.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastWarningTicks);
        if (now - last < TimeSpan.TicksPerMinute)
            return;
        if (Interlocked.CompareExchange(ref _lastWarningTicks, now, last) != last)
            return;
        var fault = ex.InnerException ?? ex;
        _logger.LogWarning(
            "[SpeedLimits] The speed counter could not be written ({FaultType}, inner {InnerFaultType}, SqlState {SqlState}, statement sent: {StatementSent}); requests are answered 503 until it can.",
            fault.GetType().Name,
            fault.InnerException?.GetType().Name ?? "none",
            (fault as DbException)?.SqlState ?? "none",
            ex.StatementSent);
    }
}

/// <summary>T18 (task document §2.6): the answers of the counting step.</summary>
public static class SpeedLimited
{
    public const string Message = "Too many requests. Retry after the number of seconds in the Retry-After header.";

    /// <summary>The start limit's own error value (task document §2.5).</summary>
    public const string StartLimitError = "start_limit";

    public const string StartLimitMessage =
        "You have reached the number of negotiations you may start in 24 hours. Retry after the number of seconds in the Retry-After header.";

    /// <summary>429, <c>Retry-After</c> in whole seconds (at least 1), the shared body.</summary>
    public static Task WriteRateLimitedAsync(HttpContext context, int retryAfterSeconds)
        => Write429Async(context, AuthRateLimiting.RateLimitedErrorCode, Message, retryAfterSeconds);

    /// <summary>The 429 as a result, for an endpoint that refuses on its own (the start limit, T17's limits).</summary>
    public static IResult RateLimited(int retryAfterSeconds, string error = AuthRateLimiting.RateLimitedErrorCode, string message = Message)
        => new SpeedLimitedResult(error, message, Math.Max(1, retryAfterSeconds));

    public static IResult StartLimited(int retryAfterSeconds) => RateLimited(retryAfterSeconds, StartLimitError, StartLimitMessage);

    private static async Task Write429Async(HttpContext context, string error, string message, int retryAfterSeconds)
    {
        retryAfterSeconds = Math.Max(1, retryAfterSeconds);
        var response = context.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        await response.WriteAsJsonAsync(new RateLimitRejectedResponse(error, message, retryAfterSeconds), context.RequestAborted);
    }

    /// <summary>
    /// Review fix (security N3): one call counted against a key that the endpoint itself checked
    /// (<c>POST /auth/token</c>, whose key sits in the body): null when it passes, otherwise the
    /// 429 or the 503 to answer.
    /// </summary>
    public static async Task<IResult?> TakeKeyAsync(ISpeedCounter counter, SpeedSettings settings, Guid keyId, CancellationToken cancellationToken)
    {
        var limits = await settings.CurrentAsync(cancellationToken);
        IReadOnlyList<SpeedCount> counts;
        try
        {
            counts = await counter.TakeAsync(
                [new SpeedTake(Dealoware.Domain.Speed.SpeedWindow.KeyKind, keyId.ToString("D"), SpeedLimitMiddleware.MinuteSeconds)],
                cancellationToken);
        }
        catch (SpeedCounterUnavailableException)
        {
            return new UnavailableResult();
        }

        var count = counts.Single();
        return count.Count > limits.KeyPerMinute ? RateLimited(count.SecondsLeft) : null;
    }

    /// <summary>503 as a result, for an endpoint that waits on something that does not answer now.</summary>
    public static IResult Unavailable() => new UnavailableResult();

    private sealed class UnavailableResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => WriteUnavailableAsync(httpContext);
    }

    /// <summary>503, <c>Retry-After: 5</c>, <c>{"error":"Try again shortly."}</c>.</summary>
    public static async Task WriteUnavailableAsync(HttpContext context)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.Headers.RetryAfter = SpeedLimitMiddleware.UnavailableRetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        await response.WriteAsJsonAsync(new { error = SpeedLimitMiddleware.Unavailable }, context.RequestAborted);
    }

    private sealed class SpeedLimitedResult(string error, string message, int retryAfterSeconds) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => Write429Async(httpContext, error, message, retryAfterSeconds);
    }
}
