using System.Text.Json.Serialization;
using Dealoware.Domain.Strategies;

namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// T21 (E5.1, task document 2.2, 3.2): the eight guardrails, the same nested shape in requests
/// and answers, on originals and copies. In a request a member left out or sent as null takes
/// its default; a copy's answer always carries all eight. T62 (task document 2.14, 3.2): a request
/// may give the end time as a duration (<see cref="EndsAfterMinutes"/>) and name parameters
/// with "no limit" (<see cref="NoLimit"/>); an original takes only the duration
/// (<c>latestEndAt</c> refused) and is answered as <see cref="StrategyOriginalGuardrailsDto"/>; a
/// listing copy's answer carries <c>endsAfterMinutes</c> when its end time is a duration.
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

    /// <summary>T62: the end time as a duration, 1 to 525,600 minutes; in an answer, only a listing copy's.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EndsAfterMinutes { get; set; }

    private List<string?>? _noLimit;

    /// <summary>T62: the parameters with "no limit": <c>endTime</c>, <c>lowestValue</c>, <c>highestValue</c>; sorted and each once when bound.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string?>? NoLimit
    {
        get => _noLimit;
        set => _noLimit = StrategyParameters.Normalised(value);
    }
}

/// <summary>
/// T63d (task document 2.8, 3.2): a copy's guardrails as its answers carry them: T21's eight (and
/// a listing copy's duration), then <c>notSet</c>, the parameters no default gave, by name in
/// the bits' order (endTime, lowestValue, highestValue) as
/// <see cref="StrategyParameters.NotSetNamesOf"/> names them, unlike <c>noLimit</c>, which is in
/// ordinal order; empty on every copy that is not a default copy.
/// Read with FieldClass StrategyGuardrails. Never in a request.
/// </summary>
public class StrategyCopyGuardrailsDto : StrategyGuardrailsDto
{
    [JsonPropertyOrder(1)]
    public List<string> NotSet { get; set; } = [];
}

/// <summary>
/// T62 (task document 3.2): an original's guardrails as its answers carry them: T21's eight with
/// the end time's default as a duration and the "no limit" defaults in place of
/// <c>latestEndAt</c>. A parameter with neither a value nor "no limit" has no default and is
/// asked at assignment.
/// </summary>
public class StrategyOriginalGuardrailsDto
{
    public decimal? LowestValue { get; set; }

    public decimal? HighestValue { get; set; }

    public string? Currency { get; set; }

    public long? MaxRounds { get; set; }

    /// <summary>The end time's default as a duration in minutes; null when none.</summary>
    public int? EndsAfterMinutes { get; set; }

    /// <summary>The parameters that default to "no limit", in ordinal order.</summary>
    public List<string> NoLimit { get; set; } = [];

    public bool AcceptNeedsOwner { get; set; }

    public List<string> AcceptedTerms { get; set; } = [];

    public bool StricterAfterDeal { get; set; }
}
