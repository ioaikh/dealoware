using System.Text.Json.Serialization;

namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// T63d (task document 2.6, 2.11, 3.1, 3.2): <c>GET /profile/default-strategy</c> when the caller
/// has marked none: <c>{"strategyId": null}</c>, and with <c>?artifactId=</c> also <c>atStart</c>.
/// The caller's own choice (FieldClass StrategyDefaults).
/// </summary>
public class DefaultStrategyResponse
{
    [JsonPropertyOrder(-2)]
    public Guid? StrategyId { get; set; }

    /// <summary>Which default the caller's side would get at a start on the listing named; left out without <c>artifactId</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DefaultAtStartResponse? AtStart { get; set; }
}

/// <summary>
/// T63d (task document 2.6, 3.2): <c>GET /profile/default-strategy</c> when the caller has marked
/// one of its originals: <c>{"strategyId", "name"}</c>, the name as the original has it (null
/// included).
/// </summary>
public class MarkedDefaultStrategyResponse : DefaultStrategyResponse
{
    [JsonPropertyOrder(-1)]
    public string? Name { get; set; }
}

/// <summary>
/// T63d (P4.3, task document 2.3, 2.8, 2.11, 3.2): <c>atStart</c>, which default the caller's side
/// would get at a start on that listing, naming no strategy: the caller's own default
/// (<c>{"from": "own", "strategyId", "name", "notSet"}</c>), else the platform default in use
/// for the listing's type (<c>{"from": "platform", "type", "platformDefaultId", "name",
/// "notSet"}</c>). <c>notSet</c>: the parameters that copy would hold not set, in the bits' order
/// (endTime, lowestValue, highestValue) as <see cref="Dealoware.Domain.Strategies.StrategyParameters.NotSetNamesOf"/> names
/// them, unlike <c>noLimit</c>, which is in ordinal order. Nothing of the listing's owner.
/// </summary>
public class DefaultAtStartResponse
{
    /// <summary><c>own</c> or <c>platform</c>.</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>The caller's marked original; left out for a platform default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? StrategyId { get; set; }

    /// <summary>The platform default's type (the listing's, or <c>other</c>); left out for an own default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; set; }

    /// <summary>The platform default's ID; left out for an own default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PlatformDefaultId { get; set; }

    public string? Name { get; set; }

    public List<string> NotSet { get; set; } = [];
}

/// <summary>
/// T63d (E5.9, task document 2.5, 2.11, 3.1, 3.2): a platform default as a person reads it, the
/// one in use for its type: its ID, type, name and fixed guardrails (FieldClass
/// PlatformDefaultStrategy). Never its guidance (PlatformDefaultGuidance, the operator's alone),
/// never a price, a currency or an end date.
/// </summary>
public class PlatformDefaultStrategyResponse
{
    public Guid Id { get; set; }

    public string Type { get; set; } = string.Empty;

    public string? Name { get; set; }

    public PlatformDefaultGuardrailsDto Guardrails { get; set; } = new();
}

/// <summary>
/// T63d (task document 2.5, 3.2): a platform default's fixed guardrails: the most rounds, the end
/// time as a duration in minutes (never "no limit"), the accept flag (always true: its accepts
/// always wait, 2.9), the accepted terms and whether it is stricter after a deal.
/// </summary>
public class PlatformDefaultGuardrailsDto
{
    public int? MaxRounds { get; set; }

    public int EndsAfterMinutes { get; set; }

    public bool AcceptNeedsOwner { get; set; } = true;

    public List<string> AcceptedTerms { get; set; } = [];

    public bool StricterAfterDeal { get; set; }
}
