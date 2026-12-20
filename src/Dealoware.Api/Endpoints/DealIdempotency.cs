using System.Text.Json;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T16 (E3.4): an optional Idempotency-Key on a deal write. The same caller and
/// key returns the first result and does not apply the write again.
/// </summary>
public static class DealIdempotency
{
    public const string HeaderName = "Idempotency-Key";

    public const string KeyTooLong = "Idempotency-Key must be at most 200 characters.";

    public const string KeyReused = "This idempotency key was already used.";

    public const string InProgress = "This request is already in progress.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? ReadKey(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderName, out var value))
            return null;
        var key = value.ToString().Trim();
        return key.Length == 0 ? null : key;
    }

    public static IResult? RejectKey(string? key)
        => key is { Length: > RequestReceipt.MaxKeyLength }
            ? Results.BadRequest(new { error = KeyTooLong })
            : null;

    public static async Task<IResult?> ReplayAsync(
        IRequestReceiptRepository receipts,
        string callerSub,
        string? key,
        string path,
        CancellationToken cancellationToken)
    {
        if (key is null)
            return null;

        var prior = await receipts.FindAsync(callerSub, key, cancellationToken);
        if (prior is null)
            return null;

        if (!string.Equals(prior.Path, path, StringComparison.Ordinal))
            return Results.Conflict(new { error = KeyReused });

        return new StoredJsonResult(prior.StatusCode, prior.Body, prior.Location);
    }

    public static void Stage(
        IRequestReceiptRepository receipts,
        string callerSub,
        string? key,
        string path,
        int statusCode,
        object body,
        string? location,
        DateTimeOffset now)
    {
        if (key is null)
            return;

        receipts.Stage(RequestReceipt.Create(
            callerSub, key, path, statusCode, JsonSerializer.Serialize(body, Json), location, now));
    }

    public static IResult Respond(int statusCode, object body, string? location = null)
        => new StoredJsonResult(statusCode, JsonSerializer.Serialize(body, Json), location);

    public static async Task<(string? Key, IResult? Stop)> BeginAsync(
        HttpContext context,
        string callerSub,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var key = ReadKey(context.Request);
        if (RejectKey(key) is { } bad)
            return (key, bad);
        if (await ReplayAsync(receipts, callerSub, key, context.Request.Path, cancellationToken) is { } replay)
            return (key, replay);
        return (key, null);
    }

    public static async Task<IResult> FinishAsync(
        IRequestReceiptRepository receipts,
        string callerSub,
        string? key,
        string path,
        int statusCode,
        object body,
        string? location,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (key is null)
            return Respond(statusCode, body, location);

        Stage(receipts, callerSub, key, path, statusCode, body, location, now);
        try
        {
            await receipts.SaveAsync(cancellationToken);
        }
        catch (Exception ex) when (IsReceiptRace(ex))
        {
            var prior = await receipts.FindAsync(callerSub, key, cancellationToken);
            return prior is null
                ? Results.Conflict(new { error = InProgress })
                : Replay(prior);
        }

        return Respond(statusCode, body, location);
    }

    public static IResult Replay(RequestReceipt prior)
        => new StoredJsonResult(prior.StatusCode, prior.Body, prior.Location);

    public static bool IsReceiptRace(Exception exception)
        => Infrastructure.Persistence.DatabaseErrors.IsUniqueViolationOfIndex(
            exception, RequestReceipt.HoldingIndexName, RequestReceipt.SqliteColumns);
}

internal sealed class StoredJsonResult : IResult
{
    private readonly int _status;
    private readonly string _body;
    private readonly string? _location;

    public StoredJsonResult(int status, string body, string? location)
    {
        _status = status;
        _body = body;
        _location = location;
    }

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = _status;
        httpContext.Response.ContentType = "application/json";
        if (!string.IsNullOrEmpty(_location))
            httpContext.Response.Headers.Location = _location;
        await httpContext.Response.WriteAsync(_body);
    }
}
