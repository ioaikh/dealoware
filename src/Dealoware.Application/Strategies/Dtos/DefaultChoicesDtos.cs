namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// T63b (task document 2.7, 3.1, 3.2): <c>PUT /profile/negotiation-goal</c>: the person's usual
/// goal, one of the seven codes; null (or left out) clears it.
/// </summary>
public class NegotiationGoalRequest
{
    public string? Goal { get; set; }
}

/// <summary>
/// T63b (task document 2.7, 3.2): <c>GET</c> and <c>PUT /profile/negotiation-goal</c>: the
/// caller's own usual goal (FieldClass StrategyDefaults), and whether the caller picked it. Never
/// picked, or cleared: <c>fair-value</c> with <c>picked</c> false.
/// </summary>
public class NegotiationGoalResponse
{
    public string Goal { get; set; } = string.Empty;

    public bool Picked { get; set; }
}
