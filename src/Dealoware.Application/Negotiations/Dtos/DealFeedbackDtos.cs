using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// T49 (E10.2, task document 2.5): <c>POST /negotiations/{id}/feedback</c>: what the caller's side
/// says of the deal. Both members are required.
/// </summary>
public sealed class DealFeedbackRequest
{
    /// <summary>Whether the deal went through.</summary>
    public bool? WentThrough { get; set; }

    /// <summary><c>up</c> or <c>down</c>, about the other party.</summary>
    public string? Thumb { get; set; }
}

/// <summary>
/// T49 (E10.2, task document 2.5): the caller's own feedback on the deal (FieldClass DealFeedback),
/// or <c>{"given": false}</c> alone when its side has given none. Never the other side's, nor
/// whether the other side has given any.
/// </summary>
public sealed class DealFeedbackResponse
{
    public bool Given { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? WentThrough { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Thumb { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? GivenAt { get; set; }
}
