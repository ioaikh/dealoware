using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;

namespace Dealoware.Api.Tests;

/// <summary>
/// The domain mutators behind the admin edit paths (A7 Step 9, TD-ADM-178).
/// E9, E10 and E11 (an offer's amount, currency and terms) have none, by the
/// owner's decision "Cancel only": what a party sent is never rewritten.
/// </summary>
public class AdminEditDomainTests
{
    private static Negotiation NewNegotiation(DateTimeOffset? startsAt = null, DateTimeOffset? endsAt = null)
    {
        var (negotiation, errors) = Negotiation.Create(Guid.NewGuid(), "participant:a", "participant:b", "sell", "buy", startsAt, endsAt);
        Assert.Empty(errors);
        return negotiation!;
    }

    private static Offer NewOffer()
    {
        var (offer, errors) = Offer.Create(Guid.NewGuid(), "participant:a", "participant:b", 12.50m, "USD", "as sent", checkContact: true);
        Assert.Empty(errors);
        return offer!;
    }

    // E1. T24 (E6.7, A4): with the reason and the time, set by the suspension, cleared by the reinstatement.
    [Fact]
    public void TD_ADM_178_E1_Activate_SuspendedToActive_AndBack()
    {
        var at = new DateTimeOffset(2026, 12, 26, 7, 0, 0, TimeSpan.FromHours(-5));
        var participant = Participant.Create("Ada");
        Assert.Null(participant.SuspensionReason);
        Assert.Null(participant.SuspendedAt);

        Assert.True(participant.Suspend("First reason.", at));
        Assert.False(participant.IsActive);
        Assert.Equal("First reason.", participant.SuspensionReason);
        Assert.Equal(at, participant.SuspendedAt);
        Assert.Equal(TimeSpan.Zero, participant.SuspendedAt!.Value.Offset);

        // Suspended already: the first reason and time stay.
        Assert.False(participant.Suspend("Second reason.", at.AddHours(1)));
        Assert.False(participant.IsActive);
        Assert.Equal("First reason.", participant.SuspensionReason);
        Assert.Equal(at, participant.SuspendedAt);

        Assert.True(participant.Reinstate());
        Assert.True(participant.IsActive);
        Assert.Null(participant.SuspensionReason);
        Assert.Null(participant.SuspendedAt);

        Assert.False(participant.Reinstate());
        Assert.True(participant.IsActive);
    }

    // T24-01: the limits of the reason, held by the entity itself; nothing changes on a refusal.
    [Fact]
    public void T24_01_Suspend_NeedsATrimmedReasonOfAtMost500WithoutNul()
    {
        var at = DateTimeOffset.UtcNow;
        var participant = Participant.Create("Ada");
        foreach (var bad in new[] { "", "   ", "\n", " leading", "trailing\n", "with\0nul", new string('r', Participant.SuspensionReasonMax + 1) })
            Assert.ThrowsAny<ArgumentException>(() => participant.Suspend(bad, at));
        Assert.ThrowsAny<ArgumentException>(() => participant.Suspend(null!, at));
        Assert.True(participant.IsActive);
        Assert.Null(participant.SuspensionReason);
        Assert.Null(participant.SuspendedAt);

        Assert.Equal(500, Participant.SuspensionReasonMax);
        Assert.True(participant.Suspend(new string('r', Participant.SuspensionReasonMax), at));
        Assert.True(participant.Reinstate());
        Assert.True(participant.Suspend("Two\nlines.", at));
        Assert.Equal("Two\nlines.", participant.SuspensionReason);
    }

    // E3
    [Fact]
    public void TD_ADM_178_E3_UpdateName_RequiredAndAtMost4096()
    {
        var entity = SubjectEntity.Create("Old", "desc");

        Assert.True(entity.UpdateName("  New  "));
        Assert.Equal("New", entity.Name);

        Assert.True(entity.UpdateName(new string('n', SubjectEntity.MaxTextLength)));
        Assert.Equal(SubjectEntity.MaxTextLength, entity.Name.Length);

        var kept = entity.Name;
        Assert.False(entity.UpdateName(""));
        Assert.False(entity.UpdateName("   "));
        Assert.False(entity.UpdateName(new string('n', SubjectEntity.MaxTextLength + 1)));
        Assert.Equal(kept, entity.Name);
    }

    // E4
    [Fact]
    public void TD_ADM_178_E4_UpdateDescription_MayBeEmpty_AtMost4096()
    {
        var entity = SubjectEntity.Create("Name", "desc");

        Assert.True(entity.UpdateDescription(""));
        Assert.Equal("", entity.Description);

        Assert.True(entity.UpdateDescription(null));
        Assert.Equal("", entity.Description);

        Assert.True(entity.UpdateDescription(new string('d', SubjectEntity.MaxTextLength)));
        Assert.False(entity.UpdateDescription(new string('d', SubjectEntity.MaxTextLength + 1)));
        Assert.Equal(SubjectEntity.MaxTextLength, entity.Description.Length);
    }

    // E5
    [Fact]
    public void TD_ADM_178_E5_ReassignOwner_SetsTheOwner_RefusesNone()
    {
        var artifact = Artifact.Create("participant:a", [SubjectEntity.Create("N", "D")], "sell");

        artifact.ReassignOwner("participant:b");
        Assert.Equal("participant:b", artifact.OwnerParticipantId);

        Assert.ThrowsAny<ArgumentException>(() => artifact.ReassignOwner(" "));
        Assert.Equal("participant:b", artifact.OwnerParticipantId);
    }

    // E6
    [Fact]
    public void TD_ADM_178_E6_UpdateEndsAt_WhileOpen_AfterTheStart()
    {
        var start = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var now = start.AddMinutes(30);
        var negotiation = NewNegotiation(start, start.AddHours(2));

        Assert.True(negotiation.UpdateEndsAt(start.AddHours(3), now));
        Assert.Equal(start.AddHours(3), negotiation.EndsAt);

        // Stored as UTC whatever offset it came with.
        Assert.True(negotiation.UpdateEndsAt(new DateTimeOffset(2026, 11, 1, 15, 0, 0, TimeSpan.FromHours(2)), now));
        Assert.Equal(TimeSpan.Zero, negotiation.EndsAt!.Value.Offset);
        Assert.Equal(start.AddHours(4), negotiation.EndsAt);

        Assert.False(negotiation.UpdateEndsAt(start, now));
        Assert.False(negotiation.UpdateEndsAt(start.AddMinutes(-1), now));
        Assert.Equal(start.AddHours(4), negotiation.EndsAt);

        Assert.True(negotiation.UpdateEndsAt(null, now));
        Assert.Null(negotiation.EndsAt);

        // With no end time there is nothing to lapse: one can be set at any time.
        Assert.False(negotiation.HasLapsed(now.AddYears(5)));
        Assert.True(negotiation.UpdateEndsAt(now.AddYears(6), now.AddYears(5)));
    }

    // E6: Expired is final even before the status says so.
    [Fact]
    public void TD_ADM_178_E6_UpdateEndsAt_RefusedOnceTheEndTimeHasPassed()
    {
        var start = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(2);
        var negotiation = NewNegotiation(start, end);
        Assert.False(negotiation.HasLapsed(end.AddTicks(-1)));
        Assert.True(negotiation.HasLapsed(end));
        Assert.True(negotiation.HasLapsed(end.AddDays(1)));

        // The stored status is still Open, and the end time is not moved or cleared.
        Assert.Equal(NegotiationStatus.Open, negotiation.Status);
        Assert.False(negotiation.UpdateEndsAt(end.AddYears(1), end));
        Assert.False(negotiation.UpdateEndsAt(null, end.AddDays(1)));
        Assert.Equal(end, negotiation.EndsAt);

        // The clock of the engine's own expiry check is the default.
        var longAgo = NewNegotiation(endsAt: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.False(longAgo.UpdateEndsAt(DateTimeOffset.UtcNow.AddYears(1)));
        Assert.False(longAgo.Close());
        Assert.Equal(NegotiationStatus.Expired, longAgo.Status);

        // Not lapsed once it is no longer open.
        var closed = NewNegotiation(start, end);
        closed.Expire();
        Assert.False(closed.HasLapsed(end.AddDays(1)));
    }

    // E6
    [Fact]
    public void TD_ADM_178_E6_UpdateEndsAt_RefusedOnceClosedOrExpired()
    {
        var closed = NewNegotiation();
        Assert.True(closed.Close());
        Assert.False(closed.UpdateEndsAt(DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Null(closed.EndsAt);

        var expired = NewNegotiation();
        Assert.True(expired.Expire());
        Assert.False(expired.UpdateEndsAt(DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Null(expired.EndsAt);
    }

    // E7, E8
    [Fact]
    public void TD_ADM_178_E7_E8_ClosedAndExpiredAreFinal()
    {
        var expired = NewNegotiation(endsAt: DateTimeOffset.UtcNow.AddDays(7));
        Assert.True(expired.Expire());
        Assert.Equal(NegotiationStatus.Expired, expired.Status);
        Assert.False(expired.Expire());
        Assert.False(expired.Close());
        Assert.Equal(NegotiationStatus.Expired, expired.Status);

        var closed = NewNegotiation();
        Assert.True(closed.Close());
        Assert.False(closed.Expire());
        Assert.False(closed.Close());
        Assert.Equal(NegotiationStatus.Closed, closed.Status);

        // T13 spec §3.2 and §17.2 rule 7: Close accepts a Paused negotiation; Expire stays Open only.
        var pausedToClose = NewNegotiation();
        Assert.True(pausedToClose.Pause(DateTimeOffset.UtcNow));
        Assert.True(pausedToClose.Close());
        Assert.Equal(NegotiationStatus.Closed, pausedToClose.Status);

        var pausedToExpire = NewNegotiation(endsAt: DateTimeOffset.UtcNow.AddDays(7));
        Assert.True(pausedToExpire.Pause(DateTimeOffset.UtcNow));
        Assert.False(pausedToExpire.Expire());
        Assert.Equal(NegotiationStatus.Paused, pausedToExpire.Status);
    }

    // E12
    [Fact]
    public void TD_ADM_178_E12_Cancel_OnlyFromOpen_LeavesWhatWasSent()
    {
        var offer = NewOffer();
        Assert.True(offer.Cancel());
        Assert.Equal(OfferStatus.Cancelled, offer.Status);
        Assert.False(offer.Cancel());

        Assert.Equal(12.50m, offer.Amount);
        Assert.Equal("USD", offer.Currency);
        Assert.Equal("as sent", offer.Terms);

        var accepted = NewOffer();
        Assert.True(accepted.Accept("participant:b"));
        Assert.False(accepted.Cancel());
        Assert.Equal(OfferStatus.Accepted, accepted.Status);
    }

    [Fact]
    public void TD_ADM_081_MarkEdited_NextVersionAndTheGivenTimeInUtc()
    {
        var at = new DateTimeOffset(2026, 11, 26, 14, 30, 0, TimeSpan.FromHours(2));

        var participant = Participant.Create("Ada");
        Assert.Equal(0u, participant.Version);
        Assert.Null(participant.UpdatedAt);
        participant.MarkEdited(at);
        participant.MarkEdited(at);
        Assert.Equal(2u, participant.Version);
        Assert.Equal(at, participant.UpdatedAt);
        Assert.Equal(TimeSpan.Zero, participant.UpdatedAt!.Value.Offset);

        var artifact = Artifact.Create("participant:a", [SubjectEntity.Create("N", "D")], "sell");
        artifact.MarkEdited(at);
        Assert.Equal(1u, artifact.Version);
        Assert.Equal(at, artifact.UpdatedAt);

        var negotiation = NewNegotiation();
        negotiation.MarkEdited(at);
        Assert.Equal(1u, negotiation.Version);
        Assert.Equal(at, negotiation.UpdatedAt);

        var offer = NewOffer();
        offer.MarkEdited(at);
        Assert.Equal(1u, offer.Version);
        Assert.Equal(at, offer.UpdatedAt);
    }

    /// <summary>
    /// The engine's party paths are as they were: none of them moves
    /// <c>Version</c>. That is why an admin write is checked against the
    /// status and time it was prepared against, not against Version alone.
    /// </summary>
    [Fact]
    public void PartyActions_DoNotMoveVersion()
    {
        var accepted = NewOffer();
        accepted.Accept("participant:b");
        var declined = NewOffer();
        declined.Decline("participant:b");
        var withdrawn = NewOffer();
        withdrawn.Withdraw("participant:a");
        var superseded = NewOffer();
        superseded.Supersede();
        var cancelled = NewOffer();
        cancelled.Cancel();
        Assert.All(new[] { accepted, declined, withdrawn, superseded, cancelled }, o => Assert.Equal(0u, o.Version));
        Assert.Null(cancelled.UpdatedAt);

        var negotiation = NewNegotiation();
        negotiation.Close();
        Assert.Equal(0u, negotiation.Version);

        var participant = Participant.Create("Ada");
        participant.UpdateDisplayName("Ada L.");
        Assert.Equal(0u, participant.Version);
    }
}
