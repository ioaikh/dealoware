using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §3 (E3.11) and §4.3 (E1.4), in the domain, with no host: the five statuses and
/// their numbers, the negotiation's table of moves, and the listing's moves of a deal.
/// T13-01, T13-02.
/// </summary>
public class NegotiationDealDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The 7 moves of spec §3.2, written out again here, apart from the code.</summary>
    private static readonly HashSet<(NegotiationStatus From, NegotiationStatus To)> SpecMoves =
    [
        (NegotiationStatus.Open, NegotiationStatus.Agreed),
        (NegotiationStatus.Open, NegotiationStatus.Paused),
        (NegotiationStatus.Paused, NegotiationStatus.Open),
        (NegotiationStatus.Open, NegotiationStatus.Closed),
        (NegotiationStatus.Paused, NegotiationStatus.Closed),
        (NegotiationStatus.Open, NegotiationStatus.Expired),
        (NegotiationStatus.Paused, NegotiationStatus.Expired),
    ];

    private static readonly NegotiationStatus[] Statuses = Enum.GetValues<NegotiationStatus>();

    // ---- T13-01: the statuses and the moves -----------------------------------------------

    [Fact]
    public void T13_01_TheFiveStatuses_KeepTheirNumbers_AndPausedAndAgreedAreAdded()
    {
        Assert.Equal(["Open", "Closed", "Expired", "Paused", "Agreed"], Statuses.Select(s => s.ToString()).ToArray());
        Assert.Equal(0, (int)NegotiationStatus.Open);
        Assert.Equal(1, (int)NegotiationStatus.Closed);
        Assert.Equal(2, (int)NegotiationStatus.Expired);
        Assert.Equal(3, (int)NegotiationStatus.Paused);
        Assert.Equal(4, (int)NegotiationStatus.Agreed);
    }

    [Fact]
    public void T13_01_AllTwentyFivePairs_ExactlyTheSevenMovesOfTheSpecAreAllowed()
    {
        var tried = 0;
        foreach (var from in Statuses)
        {
            foreach (var to in Statuses)
            {
                tried++;
                Assert.True(
                    SpecMoves.Contains((from, to)) == NegotiationMoves.IsAllowed(from, to),
                    $"{from} to {to}: allowed is {NegotiationMoves.IsAllowed(from, to)}");
            }
        }

        Assert.Equal(25, tried);
        Assert.Equal(SpecMoves.OrderBy(m => m).ToArray(), NegotiationMoves.All.OrderBy(m => m).ToArray());
        foreach (var final in new[] { NegotiationStatus.Agreed, NegotiationStatus.Closed, NegotiationStatus.Expired })
            Assert.All(Statuses, to => Assert.False(NegotiationMoves.IsAllowed(final, to), $"{final} to {to}"));
    }

    [Fact]
    public void T13_01_Agree_FromOpenOnly_MovesTheVersionAndTheTime()
    {
        foreach (var from in Statuses)
        {
            var n = NegotiationIn(from);
            var version = n.Version;
            var moved = n.Agree(Now.AddMinutes(5));

            Assert.True((from == NegotiationStatus.Open) == moved, $"Agree from {from}");
            if (moved)
            {
                Assert.Equal(NegotiationStatus.Agreed, n.Status);
                Assert.Equal(version + 1, n.Version);
                Assert.Equal(Now.AddMinutes(5), n.UpdatedAt);
                Assert.Null(n.PausedAt);
            }
            else
            {
                Assert.Equal(from, n.Status);
                Assert.Equal(version, n.Version);
            }
        }
    }

    [Fact]
    public void T13_01_Pause_FromOpenOnly_SetsPausedAt_AndResume_FromPausedOnly_ClearsIt()
    {
        foreach (var from in Statuses)
        {
            var n = NegotiationIn(from);
            var pausedAt = n.PausedAt;
            var version = n.Version;
            var paused = n.Pause(Now.AddMinutes(1));
            Assert.True((from == NegotiationStatus.Open) == paused, $"Pause from {from}");
            if (paused)
            {
                Assert.Equal(NegotiationStatus.Paused, n.Status);
                Assert.Equal(Now.AddMinutes(1), n.PausedAt);
                Assert.Equal(version + 1, n.Version);
            }
            else
            {
                Assert.Equal(from, n.Status);
                Assert.Equal(pausedAt, n.PausedAt);
                Assert.Equal(version, n.Version);
            }
        }

        foreach (var from in Statuses)
        {
            var n = NegotiationIn(from);
            var version = n.Version;
            var resumed = n.Resume(Now.AddMinutes(2));
            Assert.True((from == NegotiationStatus.Paused) == resumed, $"Resume from {from}");
            if (resumed)
            {
                Assert.Equal(NegotiationStatus.Open, n.Status);
                Assert.Null(n.PausedAt);
                Assert.Equal(version + 1, n.Version);
                Assert.Equal(Now.AddMinutes(2), n.UpdatedAt);
            }
            else
            {
                Assert.Equal(from, n.Status);
                Assert.Equal(version, n.Version);
            }
        }
    }

    [Fact]
    public void T13_01_Close_FromOpenOrPaused_KeepsPausedAt_AndRefusesTheFinalStatuses()
    {
        foreach (var from in Statuses)
        {
            var n = NegotiationIn(from);
            var pausedAt = n.PausedAt;
            var closed = n.Close();
            Assert.True((from is NegotiationStatus.Open or NegotiationStatus.Paused) == closed, $"Close from {from}");
            Assert.Equal(closed ? NegotiationStatus.Closed : from, n.Status);
            Assert.Equal(pausedAt, n.PausedAt);
        }
    }

    [Fact]
    public void T13_01_Expire_StaysOpenOnly()
    {
        foreach (var from in Statuses)
        {
            var n = NegotiationIn(from);
            var expired = n.Expire();
            Assert.True((from == NegotiationStatus.Open) == expired, $"Expire from {from}");
            Assert.Equal(expired ? NegotiationStatus.Expired : from, n.Status);
        }
    }

    [Fact]
    public void T13_01_HasLapsed_OpenAndPausedPastTheEndTime_NeverAgreed()
    {
        foreach (var from in Statuses)
        {
            var n = NegotiationIn(from, endsAt: Now.AddMinutes(-1));
            var lapsed = from is NegotiationStatus.Open or NegotiationStatus.Paused;
            Assert.True(lapsed == n.HasLapsed(Now), $"HasLapsed for {from}");
            Assert.False(NegotiationIn(from, endsAt: Now.AddMinutes(1)).HasLapsed(Now), $"not yet, {from}");
            Assert.False(NegotiationIn(from).HasLapsed(Now), $"no end time, {from}");
        }
    }

    [Fact]
    public void T13_01_CheckAndApplyExpiration_ExpiresPaused_KeepsPausedAt_AndNeverAgreed()
    {
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);

        var paused = NegotiationIn(NegotiationStatus.Paused, endsAt: past);
        var pausedAt = paused.PausedAt;
        Assert.True(paused.CheckAndApplyExpiration());
        Assert.Equal(NegotiationStatus.Expired, paused.Status);
        Assert.Equal(pausedAt, paused.PausedAt);

        var agreed = NegotiationIn(NegotiationStatus.Agreed, endsAt: past);
        Assert.False(agreed.CheckAndApplyExpiration());
        Assert.Equal(NegotiationStatus.Agreed, agreed.Status);

        var open = NegotiationIn(NegotiationStatus.Open, endsAt: past);
        Assert.True(open.CheckAndApplyExpiration());
        Assert.Equal(NegotiationStatus.Expired, open.Status);

        // A lapsed Paused negotiation cannot be closed: it is expired instead.
        var lapsedPaused = NegotiationIn(NegotiationStatus.Paused, endsAt: past);
        Assert.False(lapsedPaused.Close());
        Assert.Equal(NegotiationStatus.Expired, lapsedPaused.Status);
    }

    // The close's answer copy is closed at the write's time: an end time that has passed since
    // does not make it say Expired while the row says Closed.
    [Fact]
    public void T13_01_Close_AtTheWritesTime_ClosedEvenIfTheEndTimeHasPassedSince()
    {
        var end = DateTimeOffset.UtcNow.AddMinutes(-1);
        foreach (var from in new[] { NegotiationStatus.Open, NegotiationStatus.Paused })
        {
            var n = NegotiationIn(from, endsAt: end);
            Assert.True(n.Close(end.AddTicks(-1)), $"from {from}");
            Assert.Equal(NegotiationStatus.Closed, n.Status);

            var lapsed = NegotiationIn(from, endsAt: end);
            Assert.False(lapsed.Close(end));
            Assert.Equal(NegotiationStatus.Expired, lapsed.Status);
        }
    }

    // ---- T13-02: the listing's moves of a deal -------------------------------------------

    [Fact]
    public void T13_02_ListingMoves_HasThirteenMoves_WithPausedToReserved()
    {
        Assert.Equal(13, ListingMoves.All.Count);
        Assert.True(ListingMoves.IsAllowed(ListingStatus.Paused, ListingStatus.Reserved));
        Assert.True(ListingMoves.IsAllowed(ListingStatus.Active, ListingStatus.Reserved));
        Assert.False(ListingMoves.IsAllowed(ListingStatus.Held, ListingStatus.Reserved));
        Assert.False(ListingMoves.IsAllowed(ListingStatus.Completed, ListingStatus.Reserved));
    }

    [Fact]
    public void T13_02_Reserve_FromActiveOrPaused_Complete_AndReopen_FromReserved_MoveTheVersionAndTheMark()
    {
        foreach (var from in Enum.GetValues<ListingStatus>())
        {
            Check(from, l => l.Reserve(Now.AddHours(1)), from is ListingStatus.Active or ListingStatus.Paused, ListingStatus.Reserved);
            Check(from, l => l.Complete(Now.AddHours(1)), from == ListingStatus.Reserved, ListingStatus.Completed);
            Check(from, l => l.Reopen(Now.AddHours(1)), from == ListingStatus.Reserved, ListingStatus.Active);
        }

        static void Check(ListingStatus from, Func<Artifact, bool> move, bool allowed, ListingStatus to)
        {
            var listing = ListingIn(from);
            var version = listing.Version;
            var mark = listing.SearchTextVersion;
            var stored = listing.StoredStatus;
            Assert.Equal(version, mark);

            var moved = move(listing);

            Assert.True(allowed == moved, $"from {from} to {to}");
            if (moved)
            {
                Assert.Equal(to, listing.Status);
                Assert.Equal(version + 1, listing.Version);
                Assert.Equal(listing.Version, listing.SearchTextVersion);
                Assert.Equal(Now.AddHours(1), listing.UpdatedAt);
            }
            else
            {
                Assert.Equal(from, listing.Status);
                Assert.Equal(stored, listing.StoredStatus);
                Assert.Equal(version, listing.Version);
                Assert.Equal(mark, listing.SearchTextVersion);
            }
        }
    }

    /// <summary>A listing of the domain, in step with its search texts, moved to <paramref name="status"/> by allowed moves.</summary>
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
            Assert.True(listing.MoveTo(step, Now));
        Assert.Equal(status, listing.Status);
        return listing;
    }

    /// <summary>
    /// A negotiation of the domain in <paramref name="status"/>, reached by the moves of the
    /// table. A Closed one has no end time: a close applies the end time first.
    /// </summary>
    private static Negotiation NegotiationIn(NegotiationStatus status, DateTimeOffset? endsAt = null)
    {
        var (n, refusal) = Negotiation.StartFromListing(
            Guid.NewGuid(), "participant:buyer", "buy", "participant:owner", "sell",
            endsAt: status == NegotiationStatus.Closed ? null : endsAt);
        Assert.Null(refusal);
        var moved = status switch
        {
            NegotiationStatus.Open => true,
            NegotiationStatus.Paused => n!.Pause(Now),
            NegotiationStatus.Agreed => n!.Agree(Now),
            NegotiationStatus.Closed => n!.Pause(Now) && n.Close(),
            NegotiationStatus.Expired => n!.Expire(),
            _ => false
        };
        Assert.True(moved, $"to {status}");
        Assert.Equal(status, n!.Status);
        return n;
    }
}
