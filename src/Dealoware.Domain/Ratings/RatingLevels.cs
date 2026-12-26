namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.1, E10.4, task document 2.2): the levels of a rating, one ordered list, the lowest
/// first. A level stands above another when it is later in the list. The database holds the name
/// with no check, so the names can change without a migration (GA open point O7).
/// <para>
/// A stored name that is no longer on the list ranks below every listed name for a participant
/// (no set of its bots passes the cap) and above every listed name for a bot (the next set of its
/// participant lowers it). A step that changes the list has the Platform set every rating again,
/// or renames the stored values in its own migration.
/// </para>
/// </summary>
public static class RatingLevels
{
    public const string Low = "low";

    /// <summary>Where a participant with no rating stands (E10.1, RAT-4).</summary>
    public const string New = "new";

    public const string Known = "known";

    public const string Trusted = "trusted";

    /// <summary>The longest name the column holds.</summary>
    public const int NameMax = 16;

    /// <summary>Every level, the lowest first.</summary>
    public static readonly IReadOnlyList<string> All = [Low, New, Known, Trusted];

    public static bool IsLevel(string? level) => level is not null && PlaceOf(level) >= 0;

    /// <summary>The levels at or below <paramref name="level"/>, one of <see cref="All"/>.</summary>
    public static IReadOnlyList<string> UpTo(string level)
    {
        var place = PlaceOf(level);
        if (place < 0)
            throw new ArgumentException("Not a level.", nameof(level));
        return All.Take(place + 1).ToList();
    }

    /// <summary>
    /// E10.4: whether a bot may be set to <paramref name="level"/> under a participant whose stored
    /// level is <paramref name="participantLevel"/> (null when it has no rating, so it stands at
    /// <see cref="New"/>). A stored name not on the list lets no level pass.
    /// </summary>
    public static bool BotMayStandAt(string level, string? participantLevel)
    {
        var bot = PlaceOf(level);
        if (bot < 0)
            throw new ArgumentException("Not a level.", nameof(level));
        return bot <= PlaceOf(participantLevel ?? New);
    }

    private static int PlaceOf(string level)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i], level, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }
}
