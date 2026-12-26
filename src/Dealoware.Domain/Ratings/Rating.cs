using System.Text.Json;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.1, E10.3, E10.4, task document 2.2, 2.3): the finished rating of one subject, a
/// participant, a bot or a listing: its score, its level and the reasons shown to the person it is
/// about. Written only by the Platform's power 4; how a score is made is not the engine's (RAT-9).
/// One row per subject, changed in place: the history of a rating is the Platform's.
/// <para>
/// <b>A subject with no row.</b> A participant stands at <see cref="RatingLevels.New"/> with no
/// reasons (E10.1, RAT-4). A bot or a listing stands at its participant's level (RAT-5, RAT-11).
/// Nothing is written at sign-up, at a bot's create or at a listing's create. A bot's stored level
/// is never above its participant's (E10.4): a set above it is refused, and a participant's set
/// lowers its bots.
/// </para>
/// FieldClass: RatingScore, RatingLevel, RatingReasons.
/// </summary>
public sealed class Rating
{
    public const string TableName = "Ratings";

    /// <summary>The primary key, the kind with the subject's ID.</summary>
    public const string KeyName = "PK_Ratings";

    // The kinds of a subject.
    public const string KindParticipant = "participant";
    public const string KindBot = "bot";
    public const string KindListing = "listing";

    public static readonly IReadOnlyList<string> Kinds = [KindParticipant, KindBot, KindListing];

    public const int KindMax = 16;

    public const int ScoreLowest = 0;
    public const int ScoreHighest = 1000;

    public const int ReasonsFewest = 1;
    public const int ReasonsMost = 5;

    /// <summary>The longest reason, after trimming.</summary>
    public const int ReasonMax = 200;

    /// <summary>The database's check of the kind.</summary>
    public const string KindCheck = "CK_Ratings_Kind";

    /// <summary>The check's text, valid on both databases (<see cref="Kinds"/>).</summary>
    public const string KindCheckSql = "\"Kind\" IN ('participant', 'bot', 'listing')";

    /// <summary>The database's check of the score.</summary>
    public const string ScoreCheck = "CK_Ratings_Score";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string ScoreCheckSql = "\"Score\" >= 0 AND \"Score\" <= 1000";

    // The sentences of a refused set (task document 2.8).
    public static readonly string ScoreFault = $"score must be a whole number from {ScoreLowest} to {ScoreHighest}.";

    public static readonly string LevelFault = "level must be one of: " + string.Join(", ", RatingLevels.All) + ".";

    public static readonly string ReasonsFault = $"reasons must be {ReasonsFewest} to {ReasonsMost} texts of 1 to {ReasonMax} characters each.";

    public const string ReasonsContactDetails = "reasons cannot contain contact details.";

    /// <summary>One of <see cref="Kinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary><c>Participants.Id</c>, <c>Bots.Id</c> or <c>Artifacts.Id</c>, by the kind.</summary>
    public Guid SubjectId { get; private set; }

    /// <summary>0 to 1000. Never answered to anyone (RAT-6, RAT-9).</summary>
    public int Score { get; private set; }

    /// <summary>One of <see cref="RatingLevels.All"/> when it was set.</summary>
    public string Level { get; private set; } = string.Empty;

    /// <summary>The reasons as stored: a JSON array of strings, in the order given.</summary>
    public string ReasonsJson { get; private set; } = "[]";

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Null until the first change.</summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>Moved by every change.</summary>
    public uint Version { get; private set; }

    /// <summary>The reasons, in the order given.</summary>
    public IReadOnlyList<string> Reasons => JsonSerializer.Deserialize<List<string>>(ReasonsJson) ?? [];

    private Rating() { }

    /// <summary>The first rating of a subject. The reasons are stored trimmed.</summary>
    public static Rating Create(string kind, Guid subjectId, int score, string level, IReadOnlyList<string?> reasons, DateTimeOffset now)
    {
        if (!Kinds.Contains(kind, StringComparer.Ordinal))
            throw new ArgumentException("Not a kind of subject.", nameof(kind));
        if (!IsScore(score))
            throw new ArgumentOutOfRangeException(nameof(score), ScoreFault);
        if (!RatingLevels.IsLevel(level))
            throw new ArgumentException(LevelFault, nameof(level));
        return new Rating
        {
            Kind = kind,
            SubjectId = subjectId,
            Score = score,
            Level = level,
            ReasonsJson = ToStored(reasons),
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>Whether a number is a score: whole, from 0 to 1000.</summary>
    public static bool IsScore(decimal? score)
        => score is { } value && value == decimal.Truncate(value) && value is >= ScoreLowest and <= ScoreHighest;

    /// <summary>
    /// The fault of a set's reasons, or null when they may be stored: 1 to 5 texts, each 1 to 200
    /// characters after trimming with no control character, and none with contact details
    /// (<see cref="OfferTerms.HasContactDetails"/>, as T63 checks the platform's default
    /// strategies), since the person they are about reads them.
    /// </summary>
    public static string? FaultOf(IReadOnlyList<string?>? reasons)
    {
        if (reasons is null || reasons.Count is < ReasonsFewest or > ReasonsMost)
            return ReasonsFault;
        foreach (var reason in reasons)
        {
            var text = reason?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > ReasonMax || text.Any(char.IsControl))
                return ReasonsFault;
        }

        return reasons.Any(r => OfferTerms.HasContactDetails(r!.Trim())) ? ReasonsContactDetails : null;
    }

    /// <summary>The reasons as the column holds them: trimmed, a JSON array. Refuses what <see cref="FaultOf"/> refuses.</summary>
    public static string ToStored(IReadOnlyList<string?> reasons)
    {
        if (FaultOf(reasons) is { } fault)
            throw new ArgumentException(fault, nameof(reasons));
        return JsonSerializer.Serialize(reasons.Select(r => r!.Trim()).ToList());
    }

    /// <summary>Whether the stored rating is exactly this one: a set of it again changes nothing.</summary>
    public bool Is(int score, string level, string reasonsJson)
        => Score == score
           && string.Equals(Level, level, StringComparison.Ordinal)
           && Reasons.SequenceEqual(JsonSerializer.Deserialize<List<string>>(reasonsJson) ?? [], StringComparer.Ordinal);

    /// <summary>
    /// E10.3: how a participant stands, from its own row: the stored level and reasons;
    /// <see cref="RatingLevels.New"/> with no reasons when it has no row, or when the stored name
    /// is no longer on the list.
    /// </summary>
    public static (string Level, IReadOnlyList<string> Reasons) StandingOf(Rating? rating)
        => rating is not null && RatingLevels.IsLevel(rating.Level) ? (rating.Level, rating.Reasons) : (RatingLevels.New, []);
}
