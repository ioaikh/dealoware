namespace Dealoware.Api.Moves;

/// <summary>
/// T22b (task document 2.2, "The same code as the public API"): what a move of
/// <see cref="DealMoves"/> answers, neutral of who asked: a status and an answer, a refusal with
/// its route's text, or T16's stored answer of a repeated key. A public route turns it into its
/// HTTP answer by <see cref="ToHttpResult"/>, exactly as its handler answered before the move was
/// moved out of it (T22-27); the doorway (T22e1) reads its members.
/// </summary>
public sealed class MoveResult
{
    private MoveResult(int statusCode, object? answer, string? location, string? error, IReadOnlyList<string>? errors, IResult? stored)
    {
        StatusCode = statusCode;
        Answer = answer;
        Location = location;
        Error = error;
        Errors = errors;
        Stored = stored;
    }

    /// <summary>The answer's status; for a stored answer, the status its HTTP result carries (or 200).</summary>
    public int StatusCode { get; }

    /// <summary>
    /// The move's answer when it took effect: the route's answer object for a move by hand, or what
    /// the origin's answer builder made of it (<see cref="MoveOrigin.BuildAnswer"/>). For a hook's
    /// refusal, its body, if any.
    /// </summary>
    public object? Answer { get; }

    /// <summary>The created offer's address, for a place or a counter (201).</summary>
    public string? Location { get; }

    /// <summary>A route refusal's text, answered as <c>{"error": text}</c>.</summary>
    public string? Error { get; }

    /// <summary>A route refusal of the body (400), answered as a validation problem under <c>errors</c>.</summary>
    public IReadOnlyList<string>? Errors { get; }

    /// <summary>T16's answer of a repeated key (the stored answer, 409 <c>KeyReused</c> or 404), as its replay gave it.</summary>
    public IResult? Stored { get; }

    /// <summary>True when the move took effect now (not a refusal, not a stored answer).</summary>
    public bool TookEffect => Stored is null && StatusCode < 400;

    /// <summary>A move that took effect, answered <paramref name="statusCode"/> with <paramref name="answer"/>.</summary>
    public static MoveResult Answered(int statusCode, object answer, string? location = null)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return new MoveResult(statusCode, answer, location, null, null, null);
    }

    /// <summary>404 with no body: what the move names is not the caller's to see.</summary>
    public static MoveResult NotFound() => new(StatusCodes.Status404NotFound, null, null, null, null, null);

    /// <summary>409 with the route's text.</summary>
    public static MoveResult Conflict(string error) => new(StatusCodes.Status409Conflict, null, null, error, null, null);

    /// <summary>403 with the route's text.</summary>
    public static MoveResult Forbidden(string error) => new(StatusCodes.Status403Forbidden, null, null, error, null, null);

    /// <summary>400 with the route's list of faults, as a validation problem under <c>errors</c>.</summary>
    public static MoveResult Invalid(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return new MoveResult(StatusCodes.Status400BadRequest, null, null, null, errors, null);
    }

    /// <summary>
    /// A refusal a hook gives (the doorway's guard, its counters, the owner's decision; T22e1 and
    /// later): its status and its body, given back as they are.
    /// </summary>
    public static MoveResult Refused(int statusCode, object? body)
    {
        if (statusCode < 400)
            throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode, "A refusal has a status of 400 or more.");
        return new MoveResult(statusCode, body, null, null, null, null);
    }

    /// <summary>T16's replay of a repeated key, as it answered.</summary>
    public static MoveResult Replayed(IResult stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var status = stored is IStatusCodeHttpResult { StatusCode: { } code } ? code : StatusCodes.Status200OK;
        return new MoveResult(status, null, null, null, null, stored);
    }

    /// <summary>
    /// The public route's answer, as its handler gave it before T22b: the stored answer as T16 gave
    /// it; <c>Results.ValidationProblem</c> under <c>errors</c>; <c>{"error": text}</c> with 409 or
    /// 403; 404 with no body; 200 with the answer; 201 with the address and the answer.
    /// </summary>
    public IResult ToHttpResult()
    {
        if (Stored is not null)
            return Stored;

        if (Errors is not null)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", Errors.ToArray() }
                });
        }

        if (Error is not null)
        {
            return StatusCode == StatusCodes.Status409Conflict
                ? Results.Conflict(new { error = Error })
                : Results.Json(new { error = Error }, statusCode: StatusCode);
        }

        return StatusCode switch
        {
            StatusCodes.Status404NotFound when Answer is null => Results.NotFound(),
            StatusCodes.Status200OK => Results.Ok(Answer),
            StatusCodes.Status201Created => Results.Created(Location, Answer),
            _ when Answer is null => Results.StatusCode(StatusCode),
            _ => Results.Json(Answer, statusCode: StatusCode)
        };
    }
}
