namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T22 (task document 2.2, step 7; 3.4): a doorway call refused after its body was read: its
/// status, the reason (set only on a refusal by the rules, 403, or by a counted limit, 429), the
/// fixed text, and how long to wait before trying again (a 429's <c>Retry-After</c>). It travels up
/// through <see cref="ToolResponse"/>, <see cref="ScrubbedToolResponse"/>, <see cref="GatewayResult"/>
/// and the assistant's result to the handler, which answers its status.
/// <list type="bullet">
/// <item>404 has no reason and no text: the target is unknown or not the caller's to see.</item>
/// <item>With no reason, the text is answered as <c>{"error": text}</c> (the search's own refusals,
/// 400 and its time limit 422, as <c>GET /search/artifacts</c> answers them).</item>
/// <item>With a reason, the doorway's refusal shape (<c>outcome</c> <c>refused</c>, <c>reason</c>,
/// <c>errorCode</c> <c>REFUSED</c>).</item>
/// <item>A move's own route refusal (T22e1; 3.2, 3.4's <c>MOVE_REFUSED</c> row): its route's
/// status and text, no reason, <see cref="ErrorCode"/> <see cref="MoveRefusedCode"/>, in the
/// doorway's refusal shape.</item>
/// </list>
/// A refusal's text is the engine's own and holds no value of the call (2.3, wall 5).
/// </summary>
public sealed record ToolRefusal(string? Reason, int Status, string? Text, TimeSpan? Wait = null, string? ErrorCode = null)
{
    /// <summary>T22e1 (3.2, 3.4): the error code of a refusal by a move's own route.</summary>
    public const string MoveRefusedCode = "MOVE_REFUSED";

    /// <summary>The error code of a refusal by the doorway's own rules or limits (3.2).</summary>
    public const string RefusedCode = "REFUSED";

    /// <summary>
    /// T22e1 (3.4): a refusal by the move's own route (its status, a terms fault, the paused rule,
    /// T16's <c>KeyReused</c> and <c>InProgress</c>), with the route's status and text.
    /// </summary>
    public static ToolRefusal MoveRefused(int status, string text) => new(null, status, text, null, MoveRefusedCode);

    /// <summary>T22e1 (3.4): a refusal by the doorway's own rules, 403, with its reason and fixed text.</summary>
    public static ToolRefusal ByRule(string reason, string text) => new(reason, 403, text, null, RefusedCode);

    /// <summary>
    /// T67: the negotiation the refusal is about, which the call did not name: the live one of a
    /// refused start, or that of the offer a refused move named. Answered in the refusal shape only.
    /// </summary>
    public Guid? NegotiationId { get; init; }

    /// <summary>True when the refusal is answered in the doorway's refusal shape (a reason, or a move's route).</summary>
    public bool InRefusalShape => Reason is not null || ErrorCode is not null;

    /// <summary>The target is unknown, or one the caller may not see: 404, no body (3.4).</summary>
    public static ToolRefusal NotFound { get; } = new(null, 404, null);

    /// <summary>A refusal with no reason, answered as <c>{"error": text}</c> with its status.</summary>
    public static ToolRefusal WithText(int status, string text) => new(null, status, text);
}
