using System.Text.Json;
using System.Text.Json.Serialization;
using Dealoware.Application.Strategies.Dtos;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// The start of a negotiation from a listing (T12 spec §3.2): the listing and the caller's
/// own intent. The caller becomes party A (from the sign-in); the listing's owner becomes
/// party B, with the listing's intent, both read by the engine from the listing. Nobody names
/// the other side.
/// </summary>
public class CreateNegotiationRequest
{
    /// <summary>
    /// The listing. Left out, it is the empty GUID, which is no listing: 404.
    /// </summary>
    public Guid ArtifactId { get; set; }

    /// <summary>
    /// <b>Retired</b> (T12 spec §3.2, PRD decision 79). Kept only so that a request carrying it
    /// can be seen and refused: any value but JSON <c>null</c> is refused with 400 (row 2 of
    /// spec §3.5). Typed <see cref="JsonElement"/> so that any JSON value (a string, a number,
    /// <c>true</c>, an object, an array) reaches that refusal; as a string, a number or an
    /// object would be refused by the web framework with a bare 400 before sign-in. The engine
    /// never reads its value for anything else. A body that names the field twice is read with
    /// the last value winning (System.Text.Json), so a trailing <c>null</c> passes row 2; that is
    /// harmless, since the value is never used.
    /// </summary>
    public JsonElement? CounterpartyParticipantId { get; set; }

    /// <summary>
    /// The caller's own intent (party A), such as "buy". Required: 1 to 50 characters after
    /// trimming, without the null character U+0000 (T12 spec §4.1). When the listing's intent
    /// is in the engine's table, it must be one of its partners; when it is not, it is taken
    /// as given. Stored trimmed and lower-cased.
    /// </summary>
    public string? CallerIntent { get; set; }

    /// <summary>
    /// <b>Retired</b> (T12 spec §3.2, PRD decision 79): party B's intent is the listing's. Kept,
    /// and typed, as <see cref="CounterpartyParticipantId"/> is, only to be refused.
    /// </summary>
    public JsonElement? CounterpartyIntent { get; set; }

    /// <summary>
    /// Optional: When the negotiation becomes active. Stored in UTC.
    /// </summary>
    public DateTimeOffset? StartsAt { get; set; }

    /// <summary>
    /// Optional: When the negotiation expires (D10). Must be after <see cref="StartsAt"/> when
    /// both are given. Stored in UTC.
    /// </summary>
    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>
    /// T62 (task document 2.4, 3.3): optional, one of the caller's own originals, copied onto the
    /// new negotiation for the caller's side. Read as text, as on <c>PUT .../strategy</c>, so a
    /// string that is not a GUID is a listed fault; a value that is not a string is refused by
    /// the web framework. Left out of T16's hash when null, so a start without it hashes as
    /// before T62. A text that is a GUID is kept in the GUID's one lower-case form, however it was
    /// sent (upper case, braces), before T16 hashes the request, as T16 keeps route values, so a
    /// keyed retry that spells the same GUID otherwise is the same request (T62d); any other text
    /// is kept as sent, for its fault.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StrategyId
    {
        get => _strategyId;
        set => _strategyId = value is not null && Guid.TryParse(value, out var id) ? id.ToString("D") : value;
    }

    private string? _strategyId;

    /// <summary>
    /// T62 (task document 2.4, 2.14): the parameters of this assignment, as <c>parameters</c> on
    /// <c>PUT .../strategy</c>; only with <see cref="StrategyId"/>. Left out of T16's hash when null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StrategyParametersDto? StrategyParameters { get; set; }

    /// <summary>
    /// T62 (task document 2.4, 2.14): save the parameters given that had no default as the
    /// caller's profile defaults; only with <see cref="StrategyId"/>. Left out of T16's hash when null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaveAsMyDefaults { get; set; }

    /// <summary>
    /// T63f (answer Q3's follow-ups, task document 2.7, 3.3): optional, the caller's goal for this
    /// negotiation, one of the seven codes; stored for the caller's side only, the profile not
    /// changed. Left out, the caller's profile goal. A value that is not a string is refused by
    /// the web framework. Left out of T16's hash when null, so a start without it hashes as before
    /// T63.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Goal { get; set; }
}
