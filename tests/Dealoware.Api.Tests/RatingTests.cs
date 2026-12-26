using Dealoware.Domain.Ratings;

namespace Dealoware.Api.Tests;

/// <summary>
/// T49-01 (E10.1, E10.4, T49 task document 2.2, 2.3, 2.8): the levels are the task document's list,
/// in order; a name outside it, a score that is not a whole number from 0 to 1000, and reasons that
/// are not 1 to 5 texts of 1 to 200 characters or that hold contact details are refused with their
/// sentences; a level stored under a name no longer on the list ranks below all for a participant
/// and above all for a bot, and reads as <c>new</c> with no reasons in the standing.
/// </summary>
public class RatingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 30, 0, TimeSpan.FromHours(-5));

    private static readonly Guid Subject = Guid.NewGuid();

    private static Rating Of(int score = 500, string level = RatingLevels.Known, params string[] reasons)
        => Rating.Create(Rating.KindParticipant, Subject, score, level, reasons.Length == 0 ? ["TEST reason"] : reasons, Now);

    /// <summary>A rating as a row would hold it after a later step took its level's name off the list.</summary>
    private static Rating WithLevel(string stored)
    {
        var rating = Of();
        typeof(Rating).GetProperty(nameof(Rating.Level))!.SetValue(rating, stored);
        return rating;
    }

    // ---- The levels ----

    [Fact]
    public void T49_01_TheLevels_AreTheList_LowestFirst()
    {
        Assert.Equal(["low", "new", "known", "trusted"], RatingLevels.All);
        Assert.All(RatingLevels.All, l => Assert.True(RatingLevels.IsLevel(l), l));
        Assert.Equal(["low"], RatingLevels.UpTo(RatingLevels.Low));
        Assert.Equal(["low", "new"], RatingLevels.UpTo(RatingLevels.New));
        Assert.Equal(["low", "new", "known"], RatingLevels.UpTo(RatingLevels.Known));
        Assert.Equal(RatingLevels.All, RatingLevels.UpTo(RatingLevels.Trusted));
        Assert.Equal("level must be one of: low, new, known, trusted.", Rating.LevelFault);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("gold")]
    [InlineData("Known")]
    [InlineData("NEW")]
    [InlineData(" low")]
    [InlineData("trusted ")]
    public void T49_01_ANameOutsideTheList_IsNoLevel(string? name)
    {
        Assert.False(RatingLevels.IsLevel(name));
        if (name is null)
            return;
        Assert.Throws<ArgumentException>(() => Of(level: name));
        Assert.Throws<ArgumentException>(() => RatingLevels.UpTo(name));
        Assert.Throws<ArgumentException>(() => RatingLevels.BotMayStandAt(name, RatingLevels.Trusted));
    }

    [Theory]
    [InlineData("low", 1)]
    [InlineData("new", 2)]
    [InlineData(null, 2)] // no rating of the participant: it stands at new
    [InlineData("known", 3)]
    [InlineData("trusted", 4)]
    [InlineData("a name taken off the list", 0)]
    public void T49_01_ABot_MayStandAtItsParticipantsLevelAndBelow_NoneUnderANameNotOnTheList(string? participant, int allowed)
        => Assert.Equal(RatingLevels.All.Take(allowed), RatingLevels.All.Where(l => RatingLevels.BotMayStandAt(l, participant)));

    // ---- The score ----

    [Fact]
    public void T49_01_AScore_IsAWholeNumberFrom0To1000()
    {
        foreach (var score in new decimal[] { 0m, 1m, 500m, 999m, 1000m, 720.0m })
            Assert.True(Rating.IsScore(score), $"{score}");
        foreach (var score in new decimal?[] { null, -1m, 1001m, 0.5m, 999.99m, -0.1m, 1000.0001m, decimal.MaxValue, decimal.MinValue })
            Assert.False(Rating.IsScore(score), $"{score}");
        Assert.Throws<ArgumentOutOfRangeException>(() => Of(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Of(1001));
        Assert.Equal("score must be a whole number from 0 to 1000.", Rating.ScoreFault);
    }

    // ---- The reasons ----

    [Fact]
    public void T49_01_OneToFiveReasons_OfUpTo200Characters_AreTaken_AndStoredTrimmed_InOrder()
    {
        var longest = new string('a', Rating.ReasonMax);
        string[] five = ["Most of your deals went through.", $"  {longest}  ", "3 of 4 people answered: 100 %", "Zoë \"quoted\"", "d"];
        Assert.Null(Rating.FaultOf(five));
        Assert.Null(Rating.FaultOf(["x"]));

        var rating = Of(reasons: five);
        Assert.Equal([five[0], longest, five[2], five[3], five[4]], rating.Reasons);
        Assert.Equal(Rating.ToStored(five), rating.ReasonsJson);
    }

    public static TheoryData<string, string?[]?> RefusedReasons => new()
    {
        { "none given", null },
        { "0", [] },
        { "6", ["a", "b", "c", "d", "e", "f"] },
        { "an empty one", ["a", ""] },
        { "a blank one", ["a", "   "] },
        { "a null one", ["a", null] },
        { "201 characters", [new string('a', 201)] },
        { "a control character", ["a\u0007b"] },
        { "a NUL", ["a\0b"] },
        { "a line feed", ["a\nb"] },
    };

    [Theory]
    [MemberData(nameof(RefusedReasons))]
    public void T49_01_ReasonsOfAWrongCountOrLength_AreRefused(string what, string?[]? reasons)
    {
        Assert.True(Rating.FaultOf(reasons) == "reasons must be 1 to 5 texts of 1 to 200 characters each.", what);
        if (reasons is not null)
            Assert.Throws<ArgumentException>(() => Rating.ToStored(reasons));
    }

    [Theory]
    [InlineData("Write to seller@example.com about it.")]
    [InlineData("See https://example.com/deal for more.")]
    [InlineData("See www.example.com for more.")]
    [InlineData("Call 512 555 0123 to settle it.")]
    [InlineData("Call 5125550123.")]
    public void T49_01_AReasonWithContactDetails_IsRefused(string reason)
    {
        Assert.Equal("reasons cannot contain contact details.", Rating.FaultOf(["Most of your deals went through.", reason]));
        Assert.Throws<ArgumentException>(() => Of(reasons: reason));
    }

    // ---- The stored rating ----

    [Fact]
    public void T49_01_AFirstRating_HoldsWhatWasSet_AndASetOfItAgain_IsTheSame()
    {
        var rating = Of(720, RatingLevels.Known, "One", "Two");
        Assert.Equal(
            (Rating.KindParticipant, Subject, 720, RatingLevels.Known, Now.ToUniversalTime(), TimeSpan.Zero, (DateTimeOffset?)null, 0u),
            (rating.Kind, rating.SubjectId, rating.Score, rating.Level, rating.CreatedAt, rating.CreatedAt.Offset, rating.UpdatedAt, rating.Version));

        Assert.True(rating.Is(720, RatingLevels.Known, Rating.ToStored(["One", " Two "])));
        Assert.False(rating.Is(721, RatingLevels.Known, Rating.ToStored(["One", "Two"])));
        Assert.False(rating.Is(720, RatingLevels.New, Rating.ToStored(["One", "Two"])));
        Assert.False(rating.Is(720, RatingLevels.Known, Rating.ToStored(["Two", "One"])));
        Assert.False(rating.Is(720, RatingLevels.Known, Rating.ToStored(["One"])));
        Assert.Throws<ArgumentException>(() => Rating.Create("deal", Subject, 1, RatingLevels.New, ["x"], Now));
    }

    // ---- The standing ----

    [Fact]
    public void T49_01_TheStanding_IsTheStoredLevelAndReasons_NewWithNone_AndNewForANameNotOnTheList()
    {
        var (level, reasons) = Rating.StandingOf(Of(100, RatingLevels.Low, "One", "Two"));
        Assert.Equal(RatingLevels.Low, level);
        Assert.Equal(["One", "Two"], reasons);

        foreach (var rating in new[] { null, WithLevel("a name taken off the list") })
        {
            (level, reasons) = Rating.StandingOf(rating);
            Assert.Equal(RatingLevels.New, level);
            Assert.Empty(reasons);
        }
    }
}
