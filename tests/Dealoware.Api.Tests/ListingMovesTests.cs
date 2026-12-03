using Dealoware.Domain.Artifacts;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §4 (E1.4): the six statuses and the one table of allowed moves,
/// in the domain. T10-05.
/// </summary>
public class ListingMovesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 9, 30, 0, TimeSpan.Zero);

    /// <summary>The 12 moves of spec §4.2, and T13's Paused → Reserved (T13 spec §4.3), written out again here, apart from the code.</summary>
    private static readonly HashSet<(ListingStatus From, ListingStatus To)> SpecMoves =
    [
        (ListingStatus.Active, ListingStatus.Paused),
        (ListingStatus.Paused, ListingStatus.Active),
        (ListingStatus.Active, ListingStatus.Held),
        (ListingStatus.Held, ListingStatus.Active),
        (ListingStatus.Held, ListingStatus.Removed),
        (ListingStatus.Active, ListingStatus.Reserved),
        (ListingStatus.Reserved, ListingStatus.Completed),
        (ListingStatus.Reserved, ListingStatus.Active),
        (ListingStatus.Active, ListingStatus.Removed),
        (ListingStatus.Paused, ListingStatus.Removed),
        (ListingStatus.Reserved, ListingStatus.Removed),
        (ListingStatus.Completed, ListingStatus.Removed),
        (ListingStatus.Paused, ListingStatus.Reserved),
    ];

    private static readonly ListingStatus[] Statuses = Enum.GetValues<ListingStatus>();

    [Fact]
    public void T10_05_TheSixStatuses_AreActivePausedHeldReservedCompletedAndRemoved()
    {
        Assert.Equal(
            ["Active", "Paused", "Held", "Reserved", "Completed", "Removed"],
            Statuses.Select(s => s.ToString()).ToArray());

        // The values the Status column keeps (spec §4.1). Removed is never stored.
        Assert.Equal(0, (int)ListingStatus.Active);
        Assert.Equal(1, (int)ListingStatus.Paused);
        Assert.Equal(2, (int)ListingStatus.Held);
        Assert.Equal(3, (int)ListingStatus.Reserved);
        Assert.Equal(4, (int)ListingStatus.Completed);
    }

    [Fact]
    public void T10_05_AllThirtySixPairs_ExactlyTheThirteenMovesOfTheSpecAreAllowed()
    {
        var tried = 0;
        var allowed = new List<(ListingStatus, ListingStatus)>();
        foreach (var from in Statuses)
        {
            foreach (var to in Statuses)
            {
                tried++;
                var isAllowed = ListingMoves.IsAllowed(from, to);
                Assert.True(SpecMoves.Contains((from, to)) == isAllowed, $"{from} to {to}: allowed is {isAllowed}");
                if (isAllowed)
                    allowed.Add((from, to));
            }
        }

        Assert.Equal(36, tried);
        Assert.Equal(13, allowed.Count);
        Assert.Equal(SpecMoves.OrderBy(m => m).ToArray(), ListingMoves.All.OrderBy(m => m).ToArray());
    }

    [Fact]
    public void T10_05_NoMoveFromAStatusToItself_AndNoneOutOfRemoved()
    {
        foreach (var status in Statuses)
        {
            Assert.False(ListingMoves.IsAllowed(status, status));
            Assert.False(ListingMoves.IsAllowed(ListingStatus.Removed, status));
        }
    }

    // The one move method: each pair from a listing put in that status, through allowed moves only.
    [Fact]
    public void T10_05_TheMoveMethod_MakesExactlyTheAllowedMoves_AndChangesNothingOtherwise()
    {
        foreach (var from in Statuses)
        {
            foreach (var to in Statuses)
            {
                var listing = ListingIn(from);
                var version = listing.Version;
                var updatedAt = listing.UpdatedAt;
                var deletedAt = listing.DeletedAt;
                var stored = listing.StoredStatus;
                var at = Now.AddHours(1);

                var moved = listing.MoveTo(to, at);

                var pair = $"{from} to {to}";
                Assert.True(ListingMoves.IsAllowed(from, to) == moved, pair);
                if (!moved)
                {
                    Assert.Equal(from, listing.Status);
                    Assert.Equal(stored, listing.StoredStatus);
                    Assert.Equal(version, listing.Version);
                    Assert.Equal(updatedAt, listing.UpdatedAt);
                    Assert.Equal(deletedAt, listing.DeletedAt);
                    continue;
                }

                // Every move is a write to the listing row: the next version and the time (spec §11.2, R1).
                Assert.Equal(to, listing.Status);
                Assert.Equal(version + 1, listing.Version);
                Assert.Equal(at, listing.UpdatedAt);
                if (to == ListingStatus.Removed)
                {
                    // Removed is the soft-delete marker; the Status column keeps the status it had.
                    Assert.Equal(at, listing.DeletedAt);
                    Assert.Equal(from, listing.StoredStatus);
                }
                else
                {
                    Assert.Null(listing.DeletedAt);
                    Assert.Equal(to, listing.StoredStatus);
                }
            }
        }
    }

    [Fact]
    public void T10_05_TheMoveMethod_NeverStoresRemoved()
    {
        var listing = ListingIn(ListingStatus.Active);
        Assert.True(listing.MoveTo(ListingStatus.Removed, Now));
        Assert.Equal(ListingStatus.Active, listing.StoredStatus);
        Assert.False(listing.MoveTo(ListingStatus.Active, Now.AddMinutes(1)));
        Assert.Equal(ListingStatus.Removed, listing.Status);
    }

    // T10-07, in the domain: the status read reports Removed while DeletedAt is set, and the
    // admin's soft delete keeps the Status column as it was.
    [Fact]
    public void T10_07_ASoftDeletedListing_ReadsAsRemoved_AndKeepsItsStoredStatus()
    {
        var listing = ListingIn(ListingStatus.Paused);

        Assert.True(listing.SoftDelete(Now.AddDays(1)));

        Assert.Equal(ListingStatus.Removed, listing.Status);
        Assert.Equal(ListingStatus.Paused, listing.StoredStatus);
    }

    // T10-01, in the domain: a new listing is Active, single, in "other", with no structured location.
    [Fact]
    public void T10_01_ANewListing_IsActiveSingleOther_WithNoStructuredLocation()
    {
        var listing = Artifact.Create("participant:owner", [SubjectEntity.Create("Lamp", "Brass")], "sell");

        Assert.Equal(ListingStatus.Active, listing.Status);
        Assert.Equal(ListingStatus.Active, listing.StoredStatus);
        Assert.Equal(ListingKind.Single, listing.Kind);
        Assert.Equal("other", listing.Category);
        Assert.Equal(ListingCategories.Default, listing.Category);
        Assert.Null(listing.LocationState);
        Assert.Null(listing.LocationCity);
        Assert.Null(listing.LocationZip);
        Assert.Equal(0u, listing.Version);
    }

    [Fact]
    public void T10_01_TheCategoryList_AndTheStateList_AreTheSpecs()
    {
        Assert.Equal(["goods", "vehicles", "property", "services", "rentals", "other"], ListingCategories.All.ToArray());
        Assert.Equal(
            ("AL AK AZ AR CA CO CT DE DC FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY "
             + "NC ND OH OK OR PA RI SC SD TN TX UT VT VA WA WV WI WY").Split(' '),
            UsStates.Codes.ToArray());
        Assert.Equal(51, UsStates.Codes.Count);
    }

    /// <summary>A new listing, moved to <paramref name="status"/> through allowed moves only.</summary>
    private static Artifact ListingIn(ListingStatus status)
    {
        var listing = Artifact.Create("participant:owner", [SubjectEntity.Create("Lamp", "Brass")], "sell");
        ListingStatus[] path = status switch
        {
            ListingStatus.Active => [],
            ListingStatus.Completed => [ListingStatus.Reserved, ListingStatus.Completed],
            _ => [status],
        };
        foreach (var step in path)
        {
            Assert.True(listing.MoveTo(step, Now));
        }

        Assert.Equal(status, listing.Status);
        return listing;
    }
}
