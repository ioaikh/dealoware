namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T16 (E3.4): the first answer of a deal action sent with an <c>Idempotency-Key</c>, kept so
/// that the same caller and key get it again and nothing changes twice.
/// <para>
/// A receipt is written as a claim (<see cref="Claim"/>), the first statement of the action's
/// transaction, so a second request with the same caller and key waits on the unique index
/// <see cref="HoldingIndexName"/> until the first ends. The answer is filled in
/// (<see cref="Fill"/>) before the commit. A refused or failed action rolls back with its claim,
/// so no refusal is ever stored. The request is matched by its route name, its route values and
/// a SHA-256 of its body as bound (<see cref="SameRequest"/>). The answer of an accept is stored
/// without the other party's contact email, which a repeat reads again.
/// </para>
/// <para>
/// The table may change (the claim is filled in) and its rows are kept with no time limit for
/// now: a retention rule needs no schema change.
/// </para>
/// </summary>
public sealed class RequestReceipt
{
    public const string TableName = "RequestReceipts";

    public const string HoldingIndexName = "IX_RequestReceipts_Caller_Key";

    /// <summary>SQLite's unique-violation text names the table and these columns.</summary>
    public const string SqliteColumns = "RequestReceipts.CallerSub, RequestReceipts.Key";

    public const int MaxKeyLength = 200;

    public const int MaxCallerLength = 200;

    public const int MaxRouteNameLength = 100;

    public const int MaxRouteValuesLength = 300;

    /// <summary>A SHA-256, as 64 lower-case hex digits.</summary>
    public const int BodyHashLength = 64;

    public const int MaxLocationLength = 300;

    public Guid Id { get; private set; }

    public string CallerSub { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;

    /// <summary>The endpoint's name, such as <c>AcceptOffer</c>.</summary>
    public string RouteName { get; private set; } = string.Empty;

    /// <summary>The route values, sorted by name, as <c>name=value</c> joined by <c>&amp;</c>.</summary>
    public string RouteValues { get; private set; } = string.Empty;

    /// <summary>The SHA-256 of the body as bound, as JSON; of the empty text when there is none.</summary>
    public string BodyHash { get; private set; } = string.Empty;

    /// <summary>The negotiation the answer is about. A repeat is answered only while the caller can still see it.</summary>
    public Guid? NegotiationId { get; private set; }

    /// <summary>The offer the answer is about, if any. A repeat is answered only while the caller can still see it.</summary>
    public Guid? OfferId { get; private set; }

    /// <summary>The answer's status; 0 while the claim is not yet filled in (never committed so).</summary>
    public int StatusCode { get; private set; }

    /// <summary>The answer's body, as JSON.</summary>
    public string Body { get; private set; } = string.Empty;

    public string? Location { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private RequestReceipt() { }

    /// <summary>The claim on the caller and key, with the request it is for; no answer yet.</summary>
    public static RequestReceipt Claim(
        string callerSub,
        string key,
        string routeName,
        string routeValues,
        string bodyHash,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callerSub);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeName);
        return new RequestReceipt
        {
            Id = Guid.NewGuid(),
            CallerSub = callerSub,
            Key = key,
            RouteName = routeName,
            RouteValues = routeValues,
            BodyHash = bodyHash,
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>Fills in the answer, before the action's transaction commits.</summary>
    public void Fill(int statusCode, string body, string? location, Guid? negotiationId, Guid? offerId)
    {
        ArgumentNullException.ThrowIfNull(body);
        StatusCode = statusCode;
        Body = body;
        Location = location;
        NegotiationId = negotiationId;
        OfferId = offerId;
    }

    /// <summary>Whether this receipt is for the same request: route name, route values and body.</summary>
    public bool SameRequest(string routeName, string routeValues, string bodyHash)
        => string.Equals(RouteName, routeName, StringComparison.Ordinal)
           && string.Equals(RouteValues, routeValues, StringComparison.Ordinal)
           && string.Equals(BodyHash, bodyHash, StringComparison.Ordinal);
}
