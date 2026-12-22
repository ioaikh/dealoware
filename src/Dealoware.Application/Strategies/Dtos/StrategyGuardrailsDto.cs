namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// T21 (E5.1, task document 2.2, 3.2): the eight guardrails, the same nested shape in requests
/// and answers, on originals and copies. In a request a member left out or sent as null takes
/// its default; an answer always carries all eight.
/// </summary>
public class StrategyGuardrailsDto
{
    /// <summary>The lowest acceptable value, in <see cref="Currency"/>: at least 0, at most two decimal places, below 10^16.</summary>
    public decimal? LowestValue { get; set; }

    /// <summary>The highest acceptable value, as <see cref="LowestValue"/>, and not below it.</summary>
    public decimal? HighestValue { get; set; }

    /// <summary>Three letters A-Z, upper-cased on save; needed when either value is set.</summary>
    public string? Currency { get; set; }

    /// <summary>The most rounds the side's assistant may make in one negotiation: 1 to 100.</summary>
    public long? MaxRounds { get; set; }

    /// <summary>After it the assistant makes no move; after the time of the request when set; kept in UTC.</summary>
    public DateTimeOffset? LatestEndAt { get; set; }

    /// <summary>Whether a doorway accept waits for the owner; default true.</summary>
    public bool? AcceptNeedsOwner { get; set; }

    /// <summary>The terms the owner accepts: 0 to 20 texts, each one an offer could carry.</summary>
    public List<string?>? AcceptedTerms { get; set; }

    /// <summary>Whether a deal on the owner's repeatable listing holds it as a single item; default false.</summary>
    public bool? StricterAfterDeal { get; set; }
}
