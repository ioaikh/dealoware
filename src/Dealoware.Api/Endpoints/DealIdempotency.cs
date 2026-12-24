using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T16 (E3.4): an optional <c>Idempotency-Key</c> on the seven deal actions: start a
/// negotiation, place, counter, accept, decline, withdraw, close. The same caller and key, for the
/// same request, get the first answer again, and nothing changes twice.
/// <list type="number">
/// <item>The header is read after the sign-in check and before every other check
/// (<see cref="Begin"/>): trimmed, blank counts as none; longer than
/// <see cref="RequestReceipt.MaxKeyLength"/> is 400 <see cref="KeyTooLong"/>. No key: the action
/// runs as before and nothing is stored.</item>
/// <item>After the action's own checks of who may see what it names (404), and before any other
/// check, a stored receipt is looked for (<see cref="ReplayAsync"/>): another request under the
/// same key (route name, route values or body differ) is 409 <see cref="KeyReused"/>; the same
/// request is answered with the stored answer, once the caller is checked to still see the
/// negotiation and offer the answer names (404 otherwise).</item>
/// <item>The receipt is claimed as the first statement of the action's transaction
/// (<see cref="ClaimAsync"/>) and filled in before the commit (<see cref="Fill"/>), so it commits
/// or rolls back with the action. A refusal is never stored: a repeat of a refused request is
/// judged again.</item>
/// <item>A repeat that runs at the same time as its twin waits on the claim's unique index, then
/// breaks it; a repeat whose checks already see the twin's change is refused by them. Either way
/// <see cref="RunAsync"/> looks for the twin's receipt and answers with it.</item>
/// </list>
/// </summary>
public static class DealIdempotency
{
    public const string HeaderName = "Idempotency-Key";

    public const string KeyTooLong = "Idempotency-Key must be at most 200 characters.";

    public const string KeyReused =
        "This Idempotency-Key was already used for another request. Send a new key for a new request.";

    public const string InProgress = "This request is already in progress.";

    /// <summary>The content type of a stored answer: the one the engine's JSON answers carry.</summary>
    public const string JsonContentType = "application/json; charset=utf-8";

    /// <summary>
    /// Reads the key. Returns the 400 for a key too long, or null; <paramref name="key"/> is null
    /// when the request has no key. <paramref name="body"/> is the request's body as bound (null
    /// when it has none). <paramref name="rewrite"/>, if given, turns a stored body into the
    /// answer of a repeat (the accept's contact, read again).
    /// </summary>
    public static IResult? Begin(
        HttpContext context,
        string callerSub,
        object? body,
        IRequestReceiptRepository receipts,
        out DealKey? key,
        Func<RequestReceipt, CancellationToken, Task<string>>? rewrite = null)
    {
        key = null;
        if (!context.Request.Headers.TryGetValue(HeaderName, out var values))
            return null;

        var value = values.ToString().Trim();
        if (value.Length == 0)
            return null;
        if (value.Length > RequestReceipt.MaxKeyLength)
            return Results.BadRequest(new { error = KeyTooLong });

        var json = JsonOf(context);
        var routeName = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName
                        ?? throw new InvalidOperationException("A keyed deal action has an endpoint name.");
        key = new DealKey(callerSub, value, routeName, RouteValuesOf(context), BodyHashOf(body, json), receipts, json, rewrite);
        return null;
    }

    /// <summary>The stored answer of this key, or a refusal of it; null when there is none.</summary>
    public static Task<IResult?> ReplayAsync(DealKey? key, CancellationToken cancellationToken)
        => key is null ? Task.FromResult<IResult?>(null) : key.ReplayAsync(cancellationToken);

    /// <summary>The claim, as the first statement of the action's transaction. Nothing without a key.</summary>
    public static Task ClaimAsync(DealKey? key, CancellationToken cancellationToken)
        => key is null ? Task.CompletedTask : key.ClaimAsync(cancellationToken);

    /// <summary>
    /// The answer, written into the claim before the commit. <paramref name="scrub"/> takes out of
    /// the stored copy what must not be kept (the accept's contact email).
    /// </summary>
    public static void Fill(
        DealKey? key,
        int statusCode,
        object body,
        string? location,
        Guid? negotiationId,
        Guid? offerId,
        Action<JsonObject>? scrub = null)
        => key?.Fill(statusCode, body, location, negotiationId, offerId, scrub);

    /// <summary>
    /// Runs the action of a keyed request. When it is refused (any status of 400 or more), or
    /// loses to a write that got there first, and its twin under the same key has committed
    /// meanwhile, the twin's answer is the answer. Without a key, the action alone.
    /// </summary>
    public static async Task<IResult> RunAsync(DealKey? key, Func<Task<IResult>> action, CancellationToken cancellationToken)
    {
        if (key is null)
            return await action();

        IResult result;
        try
        {
            result = await action();
        }
        catch (Exception ex) when (IsReceiptRace(ex) || ex is DbUpdateConcurrencyException || DatabaseErrors.IsTransactionCollision(ex))
        {
            if (await key.ReplayAsync(cancellationToken) is { } twin)
                return twin;
            if (IsReceiptRace(ex))
                return Results.Conflict(new { error = InProgress });
            throw;
        }

        if (result is IStatusCodeHttpResult { StatusCode: >= 400 } && await key.ReplayAsync(cancellationToken) is { } first)
            return first;
        return result;
    }

    /// <summary>The claim lost to a committed claim of the same caller and key.</summary>
    public static bool IsReceiptRace(Exception exception)
        => DatabaseErrors.IsUniqueViolationOfIndex(exception, RequestReceipt.HoldingIndexName, RequestReceipt.SqliteColumns);

    /// <summary>The engine's JSON options for answers (web defaults unless the host set others).</summary>
    internal static JsonSerializerOptions JsonOf(HttpContext context)
        => context.RequestServices.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions
           ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);

    /// <summary>The route values sorted by name; a GUID in its one lower-case form, however it was sent.</summary>
    private static string RouteValuesOf(HttpContext context)
        => string.Join(
            "&",
            context.Request.RouteValues
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv =>
                {
                    var text = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                    return $"{kv.Key}={(Guid.TryParse(text, out var id) ? id.ToString("D") : text)}";
                }));

    /// <summary>The SHA-256 of the body as bound, written again as JSON, so spacing and the order of members do not count.</summary>
    private static string BodyHashOf(object? body, JsonSerializerOptions json)
    {
        var text = body is null ? string.Empty : JsonSerializer.Serialize(body, body.GetType(), json);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>T16 (E3.4): one keyed request: the caller, the key and the request it names.</summary>
public sealed class DealKey
{
    private readonly IRequestReceiptRepository _receipts;
    private readonly JsonSerializerOptions _json;
    private readonly Func<RequestReceipt, CancellationToken, Task<string>>? _rewrite;
    private RequestReceipt? _claim;

    internal DealKey(
        string callerSub,
        string value,
        string routeName,
        string routeValues,
        string bodyHash,
        IRequestReceiptRepository receipts,
        JsonSerializerOptions json,
        Func<RequestReceipt, CancellationToken, Task<string>>? rewrite)
    {
        CallerSub = callerSub;
        Value = value;
        RouteName = routeName;
        RouteValues = routeValues;
        BodyHash = bodyHash;
        _receipts = receipts;
        _json = json;
        _rewrite = rewrite;
    }

    public string CallerSub { get; }

    public string Value { get; }

    public string RouteName { get; }

    public string RouteValues { get; }

    public string BodyHash { get; }

    internal async Task<IResult?> ReplayAsync(CancellationToken cancellationToken)
    {
        var prior = await _receipts.FindAsync(CallerSub, Value, cancellationToken);
        if (prior is null)
            return null;

        if (!prior.SameRequest(RouteName, RouteValues, BodyHash))
            return Results.Conflict(new { error = DealIdempotency.KeyReused });

        // Access first (T16 review, S4): what the answer names must still be the caller's to see.
        if (!await _receipts.StillVisibleAsync(prior, CallerSub, cancellationToken))
            return Results.NotFound();

        var body = _rewrite is null ? prior.Body : await _rewrite(prior, cancellationToken);
        return new StoredJsonResult(prior.StatusCode, body, prior.Location);
    }

    /// <summary>
    /// T22e1 (T22 task document 2.2, step 6): the replay of <see cref="ReplayAsync"/>, after the same
    /// checks, returning the stored status and body (never through a <c>rewrite</c>) in place of
    /// an HTTP result: null when no receipt is stored; 409 with <see cref="DealIdempotency.KeyReused"/>
    /// for another request under the key; 404 with no text when what the answer names is no longer
    /// the caller's to see. The doorway reads its twin's stored field list through it.
    /// </summary>
    public async Task<Dealoware.Domain.AgentGateway.DoorwayStoredAnswer?> ReplayStoredAsync(CancellationToken cancellationToken)
    {
        var prior = await _receipts.FindAsync(CallerSub, Value, cancellationToken);
        if (prior is null)
            return null;

        if (!prior.SameRequest(RouteName, RouteValues, BodyHash))
            return new(StatusCodes.Status409Conflict, null, DealIdempotency.KeyReused);

        if (!await _receipts.StillVisibleAsync(prior, CallerSub, cancellationToken))
            return new(StatusCodes.Status404NotFound, null, null);

        return new(prior.StatusCode, prior.Body, null);
    }

    internal async Task ClaimAsync(CancellationToken cancellationToken)
    {
        _claim = RequestReceipt.Claim(CallerSub, Value, RouteName, RouteValues, BodyHash, DateTimeOffset.UtcNow);
        await _receipts.ClaimAsync(_claim, cancellationToken);
    }

    internal void Fill(int statusCode, object body, string? location, Guid? negotiationId, Guid? offerId, Action<JsonObject>? scrub)
    {
        if (_claim is null)
            throw new InvalidOperationException("The receipt is filled in only after its claim.");

        var node = JsonSerializer.SerializeToNode(body, body.GetType(), _json);
        if (scrub is not null && node is JsonObject obj)
            scrub(obj);
        _claim.Fill(statusCode, node?.ToJsonString(_json) ?? "null", location, negotiationId, offerId);
    }
}

/// <summary>A stored answer, sent again as the engine sends its JSON answers.</summary>
internal sealed class StoredJsonResult : IResult, IStatusCodeHttpResult, IContentTypeHttpResult
{
    private readonly string _body;
    private readonly string? _location;

    public StoredJsonResult(int statusCode, string body, string? location)
    {
        StatusCode = statusCode;
        _body = body;
        _location = location;
    }

    public int? StatusCode { get; }

    public string ContentType => DealIdempotency.JsonContentType;

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCode ?? StatusCodes.Status200OK;
        httpContext.Response.ContentType = ContentType;
        if (!string.IsNullOrEmpty(_location))
            httpContext.Response.Headers.Location = _location;
        await httpContext.Response.WriteAsync(_body, Encoding.UTF8);
    }
}
