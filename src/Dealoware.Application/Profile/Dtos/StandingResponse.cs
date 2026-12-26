namespace Dealoware.Application.Profile.Dtos;

/// <summary>
/// T49 (E10.3, task document 2.4): the caller's own standing. Its level and the reasons, in the
/// order the Platform gave them; never the score, and never the time of the last change.
/// </summary>
public sealed class StandingResponse
{
    /// <summary>The level (FieldClass: RatingLevel).</summary>
    public string Level { get; set; } = string.Empty;

    /// <summary>The reasons (FieldClass: RatingReasons); empty for a participant with no rating.</summary>
    public IReadOnlyList<string> Reasons { get; set; } = [];
}
