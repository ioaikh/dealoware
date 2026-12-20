using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// T15 (E3.10): one page of a party's negotiations or offers.
/// </summary>
public sealed class PartyListResponse<T>
{
    public List<T> Items { get; init; } = [];

    /// <summary>The cursor of the next page. Null on the last page. Always present.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? NextCursor { get; init; }
}
