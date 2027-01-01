using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Moves;

/// <summary>
/// T67: what a start answers, as its route builds it, given to the origin's answer builder before
/// T16's <c>Fill</c> stores it. <see cref="Defaults"/> are the default copies the start made, of
/// either side: a builder says nothing of the other side's.
/// </summary>
public sealed record StartAnswer(
    Negotiation Negotiation,
    IReadOnlyList<AttachedStrategy> Defaults,
    int StatusCode,
    object Answer,
    string? Location);

/// <summary>
/// T67 (E5.11): who starts a negotiation, as <see cref="MoveOrigin"/> says who makes a move: by hand
/// (the public route), whose answer is the route's, or an assistant bot at the doorway, whose ID goes
/// on the start's event (E7.1) and whose answer is the doorway's field list, never the route's object.
/// </summary>
public sealed class StartOrigin
{
    private readonly Func<StartAnswer, StartAnswer> _answerBuilder;

    private StartOrigin(DealKey? key, Guid? doorwayBotId, Func<StartAnswer, StartAnswer> answerBuilder)
    {
        Key = key;
        DoorwayBotId = doorwayBotId;
        _answerBuilder = answerBuilder;
    }

    /// <summary>A start on the public route, with the key its <c>Begin</c> read (null for none).</summary>
    public static StartOrigin ByHand(DealKey? key) => new(key, null, static answer => answer);

    /// <summary>A start with the key of the assistant bot <paramref name="doorwayBotId"/>, answering what <paramref name="answerBuilder"/> makes.</summary>
    public static StartOrigin Doorway(DealKey? key, Guid doorwayBotId, Func<StartAnswer, StartAnswer> answerBuilder)
    {
        if (doorwayBotId == Guid.Empty)
            throw new ArgumentException("A doorway start names its assistant bot.", nameof(doorwayBotId));
        ArgumentNullException.ThrowIfNull(answerBuilder);
        return new StartOrigin(key, doorwayBotId, answerBuilder);
    }

    /// <summary>T16's request key, or null when the request has none.</summary>
    public DealKey? Key { get; }

    /// <summary>The assistant bot that starts at the doorway; null by hand.</summary>
    public Guid? DoorwayBotId { get; }

    /// <summary>
    /// The answer the start gives and stores. Fails closed, as a move's: a doorway answer that is
    /// still the route's object, which names both parties, is refused, and the start rolls back.
    /// </summary>
    internal StartAnswer BuildAnswer(StartAnswer routeAnswer)
    {
        var answer = _answerBuilder(routeAnswer) ?? throw new InvalidOperationException("The answer builder gave no answer.");
        if (DoorwayBotId is not null && ReferenceEquals(answer.Answer, routeAnswer.Answer))
            throw new InvalidOperationException("A doorway start answers its own field list, never the route's answer object.");
        return answer;
    }
}

/// <summary>
/// T67 (E5.11): what <see cref="NegotiationStarts"/> answers, neutral of who asked: the negotiation
/// started, a refusal with the route's status and text, or T16's stored answer of a repeated key.
/// </summary>
public sealed class StartResult
{
    private StartResult(int statusCode) => StatusCode = statusCode;

    public int StatusCode { get; }

    /// <summary>The answer of a start that took effect; null otherwise.</summary>
    public StartAnswer? Answer { get; private init; }

    /// <summary>A refusal's text, answered as <c>{"error": text}</c>.</summary>
    public string? Error { get; private init; }

    /// <summary>The faults of a refused body (400), each under its member.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; private init; }

    /// <summary>The caller's live negotiation on the listing, beside the 409 that says there is one.</summary>
    public Guid? NegotiationId { get; private init; }

    /// <summary>The seconds to wait, of the daily start limit's 429.</summary>
    public int? RetryAfterSeconds { get; private init; }

    /// <summary>T16's answer of a repeated key, as its replay gave it.</summary>
    public IResult? Stored { get; private init; }

    public static StartResult Started(StartAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return new StartResult(answer.StatusCode) { Answer = answer };
    }

    public static StartResult Invalid(Dictionary<string, string[]> errors)
        => new(StatusCodes.Status400BadRequest) { Errors = errors };

    /// <summary>The caller's participant was switched off or removed since its credential was checked.</summary>
    public static StartResult Unauthorized() => new(StatusCodes.Status401Unauthorized);

    public static StartResult Forbidden(string error) => new(StatusCodes.Status403Forbidden) { Error = error };

    public static StartResult NotFound(string error) => new(StatusCodes.Status404NotFound) { Error = error };

    public static StartResult Conflict(string error, Guid? negotiationId = null)
        => new(StatusCodes.Status409Conflict) { Error = error, NegotiationId = negotiationId };

    /// <summary>The daily start limit (NEG-9).</summary>
    public static StartResult StartLimited(int retryAfterSeconds)
        => new(StatusCodes.Status429TooManyRequests) { Error = Speed.SpeedLimited.StartLimitMessage, RetryAfterSeconds = retryAfterSeconds };

    public static StartResult Replayed(IResult stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return new StartResult(stored is IStatusCodeHttpResult { StatusCode: { } code } ? code : StatusCodes.Status200OK) { Stored = stored };
    }

    /// <summary>The public route's answer, as its handler gave it before the start was moved out of it.</summary>
    public IResult ToHttpResult()
    {
        if (Stored is not null)
            return Stored;
        if (Answer is not null)
            return Results.Created(Answer.Location, Answer.Answer);
        if (Errors is not null)
            return Results.ValidationProblem(Errors.ToDictionary(e => e.Key, e => e.Value));
        if (RetryAfterSeconds is { } wait)
            return Speed.SpeedLimited.StartLimited(wait);

        return StatusCode switch
        {
            StatusCodes.Status401Unauthorized => Results.Unauthorized(),
            StatusCodes.Status404NotFound => Results.NotFound(new { error = Error }),
            StatusCodes.Status409Conflict when NegotiationId is { } live => Results.Conflict(new { error = Error, negotiationId = live }),
            StatusCodes.Status409Conflict => Results.Conflict(new { error = Error }),
            _ => Results.Json(new { error = Error }, statusCode: StatusCode)
        };
    }
}
