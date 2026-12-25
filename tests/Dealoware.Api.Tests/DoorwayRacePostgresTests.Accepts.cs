using System.Net;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22f (task document 2.12; T22-23, the accept's races): the doorway accept, the owner's approval
/// and rejection, at the same moment as each other and as the moves they meet, on PostgreSQL. Each
/// race is sent together several times over; where the order is the point, a form with it forced.
/// </summary>
public partial class DoorwayRacePostgresTests
{
    /// <summary>The waiting accept's ID in a doorway accept's answer that waits; the test fails on any other.</summary>
    private static Guid WaitingIdOf((HttpStatusCode Status, string Body) answer, Guid offer)
    {
        Assert.True(answer.Status == HttpStatusCode.OK, answer.Body);
        var root = JsonDocument.Parse(answer.Body).RootElement;
        Assert.Equal("waits", root.GetProperty("outcome").GetString());
        var fields = ByName(root);
        Assert.Equal(offer, fields["offerId"].Value.GetGuid());
        return fields["waitingAcceptId"].Value.GetGuid();
    }

    private static string? ReasonOf(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("reason", out var reason) ? reason.GetString() : null;

    private static string? ErrorCodeOf(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("errorCode", out var code) ? code.GetString() : null;

    /// <summary>The party's copy on the negotiation edited by hand: <c>acceptNeedsOwner</c> set.</summary>
    private static Task<HttpResponseMessage> PatchCopyAsync(DoorwayParty party, Guid negotiation, bool acceptNeedsOwner)
        => party.Client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, $"/negotiations/{negotiation}/strategy")
        {
            Content = new StringContent(
                "{\"guardrails\":{\"acceptNeedsOwner\":" + (acceptNeedsOwner ? "true" : "false") + "}}", System.Text.Encoding.UTF8, "application/json"),
        });

    private Task<int> AcceptedEventsAsync(Guid negotiation)
        => ListingTestHarness.ReadAsync(_host, db => db.EngineEvents.CountAsync(e => e.NegotiationId == negotiation && e.Type == EngineEvent.OfferAccepted));

    /// <summary>The owner's offer to the buyer, the buyer's copy asking its owner (the neutral original), and the buyer's waiting accept.</summary>
    private async Task<(Deal Deal, Guid Offer, Guid Waiting)> WaitingAsync(string buyersOriginal = NeutralOriginal)
    {
        await SetRoundLimitAsync(_host, 20);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal);
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        return (deal, offer, waiting);
    }

    // ---- Two accepts of one offer -----------------------------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_TwoAcceptsOfOneOffer_OneWaitingRow_BothAnswerIt()
    {
        await SetRoundLimitAsync(_host, 20);
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, offer) = await OfferToBuyerAsync(_host, NeutralOriginal);
            var answers = await Task.WhenAll(
                AnswerOf(AcceptAsync(deal.Buyer, offer)),
                AnswerOf(AcceptAsync(deal.Buyer, offer)));
            var row = Assert.Single(await RowsOfOfferAsync(_host, offer));
            Assert.All(answers, a => Assert.Equal(row.Id, WaitingIdOf(a, offer)));
            Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalNeeded));
        }
    }

    [PostgresOnlyFact]
    public async Task T22_23_TwoAcceptsOfOneOffer_AfterAStop_OneWaitingRow_OneFinalMoveRow_TheSecondAnswersTheSameWait()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, owners) = await StoppedAsync();
            var answers = await Task.WhenAll(
                AnswerOf(AcceptAsync(deal.Buyer, owners)),
                AnswerOf(AcceptAsync(deal.Buyer, owners)));
            var row = Assert.Single(await RowsOfOfferAsync(_host, owners));
            Assert.True(row.Reasons.HasFlag(WaitingAcceptReasons.AfterStop));
            Assert.All(answers, a => Assert.Equal(row.Id, WaitingIdOf(a, owners)));
            var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
            Assert.Equal((DoorwaySide.A, DoorwayFinalMove.Accept), (final.Side, final.Move));
        }
    }

    // ---- The owner's rejection against a doorway accept -------------------------------------------

    /// <summary>
    /// The rejection sent together with a repeat of the accept that waits: the repeat answers the
    /// same wait (its first read finds the row) or, once the rejection committed, meets it.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T22_23_TheRejectionAgainstADoorwayAcceptThatWaits_NeverADealAfterTheRejection()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, offer, waiting) = await WaitingAsync();
            var answers = await Task.WhenAll(
                AnswerOf(RejectAsync(deal.Buyer.Client, waiting)),
                AnswerOf(AcceptAsync(deal.Buyer, offer)));
            var (rejected, accepted) = (answers[0], answers[1]);
            Assert.True(rejected.Status == HttpStatusCode.OK, rejected.Body);

            // The accept answered the same wait before the rejection, or met the rejection.
            if (accepted.Status == HttpStatusCode.OK)
                Assert.Equal(waiting, WaitingIdOf(accepted, offer));
            else
                Assert.True(accepted.Status == HttpStatusCode.Forbidden && ReasonOf(accepted.Body) == DoorwayAccepts.OwnerRejectedReason, accepted.Body);

            Assert.Equal(WaitingAccept.Rejected, (await RowAsync(_host, waiting)).Status);
            Assert.Single(await RowsOfOfferAsync(_host, offer));
            Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
            Assert.Equal(NegotiationStatus.Open, await NegotiationStatusAsync(_host, deal.Negotiation));
            Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));

            // After the rejection, the accept is refused.
            await AssertRefusedAsync(AcceptAsync(deal.Buyer, offer), DoorwayAccepts.OwnerRejectedReason, DoorwayAccepts.OwnerRejectedText);
        }
    }

    /// <summary>
    /// 2.12: the owner's rejection against a doorway accept that would take effect. The order
    /// forced: the accept's first read finds no waiting row, the setting off and a copy that asks no
    /// one, so it takes T13's path; before its transaction reads, the copy is tightened, a second
    /// accept waits and the owner rejects that wait. The decision read again inside the accept's
    /// transaction (the hook after the move to Agreed) finds the rejection: 403
    /// <c>ownerRejected</c>, the whole rolled back, no deal.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T22_23_TheRejectionAgainstADoorwayAcceptThatWouldTakeEffect_TheDecisionInItsTransactionReadsIt_NoDeal()
    {
        await SetRoundLimitAsync(_host, 20);
        await SetEveryAcceptWaitsAsync(_host, false);
        var (deal, offer) = await OfferToBuyerAsync(_host, FreeOriginal);

        Guid? rejected = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && !written && rejected is null)
            {
                using (var patch = await PatchCopyAsync(deal.Buyer, deal.Negotiation, true))
                    Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync());
                var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
                using (var reject = await RejectAsync(deal.Buyer.Client, waiting))
                    Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
                rejected = waiting;
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        await AssertRefusedAsync(InvokeAsync(client, "accept_offer", Offer(offer)), DoorwayAccepts.OwnerRejectedReason, DoorwayAccepts.OwnerRejectedText);
        Assert.NotNull(rejected);
        Assert.Equal(WaitingAccept.Rejected, (await RowAsync(_host, rejected.Value)).Status);
        Assert.Single(await RowsOfOfferAsync(_host, offer));
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
        Assert.Equal(NegotiationStatus.Open, await NegotiationStatusAsync(_host, deal.Negotiation));
        Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));
        Assert.Empty(await ListingTestHarness.ReadAsync(_host, db => db.ListingReservations.AsNoTracking().Where(r => r.NegotiationId == deal.Negotiation).ToListAsync()));
    }

    [PostgresOnlyFact]
    public async Task T22_23_TheRejectionFirst_TheAcceptWaitsOnTheHold_ThenReadsTheRejectedRow()
    {
        // The wait only for the setting, which is then turned off: the accept's first read sees
        // the waiting row, and with none it would take effect.
        await SetEveryAcceptWaitsAsync(_host, true);
        (Deal Deal, Guid Offer, Guid Waiting) waited;
        try
        {
            waited = await WaitingAsync(FreeOriginal);
        }
        finally
        {
            await SetEveryAcceptWaitsAsync(_host, false);
        }

        var (deal, offer, waiting) = waited;

        // The order forced: the rejection holds the negotiation's row after its write; the accept,
        // whose first read saw the row waiting, starts then and waits on the row. Its decision,
        // read again inside its transaction, meets the rejected row.
        Task<(HttpStatusCode Status, string Body)>? accept = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && written && accept is null)
            {
                accept = AnswerOf(AcceptAsync(deal.Buyer, offer));
                await WaitsOnTheRowAsync();
                Assert.False(accept.IsCompleted);
            }
        });

        using var client = hooked.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", deal.Buyer.Client.DefaultRequestHeaders.Authorization!.ToString());
        using (var rejected = await RejectAsync(client, waiting))
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.NotNull(accept);
        var (status, body) = await accept;
        Assert.True(status == HttpStatusCode.Forbidden && ReasonOf(body) == DoorwayAccepts.OwnerRejectedReason, body);
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
    }

    // ---- A copy tightened against a doorway accept -------------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_ACopyTightenedAgainstADoorwayAccept_TheDecisionReadAgainInsideTheTransaction_Waits()
    {
        await SetRoundLimitAsync(_host, 20);
        await SetEveryAcceptWaitsAsync(_host, false);
        var (deal, offer) = await OfferToBuyerAsync(_host, FreeOriginal);

        // The order forced: the accept's first read sees the loose copy (it would take effect);
        // the owner tightens the copy before the accept's transaction reads; the decision read
        // there sees the tightened copy, and the accept waits.
        var tightened = false;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && !written && !tightened)
            {
                tightened = true;
                using var patch = await PatchCopyAsync(deal.Buyer, deal.Negotiation, true);
                Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync());
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        var waiting = await WaitsOkAsync(client, offer);
        Assert.True(tightened);
        Assert.Equal(WaitingAcceptReasons.StrategyAsksOwner, (await RowAsync(_host, waiting)).Reasons);
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
        Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));
    }

    [PostgresOnlyFact]
    public async Task T22_23_ACopyTightenedAgainstADoorwayAccept_Together_TheAcceptTakesEffectOrWaits_NeverBoth()
    {
        await SetRoundLimitAsync(_host, 20);
        await SetEveryAcceptWaitsAsync(_host, false);
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, offer) = await OfferToBuyerAsync(_host, FreeOriginal);
            var answers = await Task.WhenAll(
                AnswerOf(AcceptAsync(deal.Buyer, offer)),
                AnswerOf(PatchCopyAsync(deal.Buyer, deal.Negotiation, true)));
            var accepted = answers[0];
            Assert.True(accepted.Status == HttpStatusCode.OK, accepted.Body);
            var outcome = JsonDocument.Parse(accepted.Body).RootElement.GetProperty("outcome").GetString();
            if (outcome == "done")
            {
                Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
                Assert.Empty(await RowsOfOfferAsync(_host, offer));
            }
            else
            {
                WaitingIdOf(accepted, offer);
                Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
                Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));
            }
        }
    }

    // ---- Approve against reject, and two approvals ------------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_ApproveAgainstReject_OneWins()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, offer, waiting) = await WaitingAsync();
            var answers = await Task.WhenAll(
                AnswerOf(ApproveAsync(deal.Buyer.Client, waiting)),
                AnswerOf(RejectAsync(deal.Buyer.Client, waiting)));
            var (approved, rejected) = (answers[0], answers[1]);
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
            var loser = Assert.Single(answers, a => a.Status != HttpStatusCode.OK);
            Assert.True(loser.Status == HttpStatusCode.Conflict, loser.Body);

            var row = await RowAsync(_host, waiting);
            if (approved.Status == HttpStatusCode.OK)
            {
                Assert.Equal(WaitingAccept.Approved, row.Status);
                Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
                Assert.Equal(1, await AcceptedEventsAsync(deal.Negotiation));
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, rejected.Status);
                Assert.Equal(WaitingAccept.Rejected, row.Status);
                Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
                Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));
            }

            Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalAnswered));
        }
    }

    [PostgresOnlyFact]
    public async Task T22_23_TwoApprovals_OneDeal()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, _, waiting) = await WaitingAsync();
            var answers = await Task.WhenAll(
                AnswerOf(ApproveAsync(deal.Buyer.Client, waiting)),
                AnswerOf(ApproveAsync(deal.Buyer.Client, waiting)));
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
            var loser = Assert.Single(answers, a => a.Status != HttpStatusCode.OK);
            Assert.True(loser.Status == HttpStatusCode.Conflict, loser.Body);

            Assert.Equal(WaitingAccept.Approved, (await RowAsync(_host, waiting)).Status);
            Assert.Equal(1, await AcceptedEventsAsync(deal.Negotiation));
            Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalAnswered));
        }
    }

    // ---- Approve against the other side's withdrawal, and against a doorway accept ----------------

    [PostgresOnlyFact]
    public async Task T22_23_ApproveAgainstTheOtherSidesWithdrawal_TheDealOrTheWithdrawal_NeverBoth()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, offer, waiting) = await WaitingAsync();
            var answers = await Task.WhenAll(
                AnswerOf(ApproveAsync(deal.Buyer.Client, waiting)),
                AnswerOf(deal.Owner.Client.PostAsync($"/offers/{offer}/withdraw", null)));
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
            var loser = Assert.Single(answers, a => a.Status != HttpStatusCode.OK);
            Assert.True(loser.Status == HttpStatusCode.Conflict, loser.Body);

            if (answers[0].Status == HttpStatusCode.OK)
            {
                Assert.Equal(OfferStatus.Accepted, await OfferStatusAsync(_host, offer));
                Assert.Equal(WaitingAccept.Approved, await StatusOfAsync(deal.Buyer.Client, waiting));
            }
            else
            {
                Assert.Equal(OfferStatus.Withdrawn, await OfferStatusAsync(_host, offer));
                Assert.Equal(WaitingAccept.Ended, await StatusOfAsync(deal.Buyer.Client, waiting));
                Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));
            }
        }
    }

    [PostgresOnlyFact]
    public async Task T22_23_ApproveAgainstADoorwayAccept_WithTheSettingTurnedOff_OneDeal()
    {
        await SetRoundLimitAsync(_host, 20);
        try
        {
            for (var round = 0; round < Rounds; round++)
            {
                // The wait only for the setting, which is then turned off: the accept would take
                // effect but for the waiting row.
                await SetEveryAcceptWaitsAsync(_host, true);
                var (deal, offer) = await OfferToBuyerAsync(_host, FreeOriginal);
                var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
                await SetEveryAcceptWaitsAsync(_host, false);

                var answers = await Task.WhenAll(
                    AnswerOf(ApproveAsync(deal.Buyer.Client, waiting)),
                    AnswerOf(AcceptAsync(deal.Buyer, offer)));
                var (approved, accepted) = (answers[0], answers[1]);
                Assert.True(approved.Status == HttpStatusCode.OK, approved.Body);
                if (accepted.Status == HttpStatusCode.OK)
                    Assert.Equal(waiting, WaitingIdOf(accepted, offer));
                else
                    Assert.True(accepted.Status == HttpStatusCode.Conflict && ErrorCodeOf(accepted.Body) == "MOVE_REFUSED", accepted.Body);

                Assert.Single(await RowsOfOfferAsync(_host, offer));
                Assert.Equal(1, await AcceptedEventsAsync(deal.Negotiation));
                var history = await HistoryAsync(_host, offer);
                var acceptedEntry = Assert.Single(history, h => h.Action == OfferHistoryEntry.Accepted);
                Assert.Null(acceptedEntry.DoorwayBotId);
            }
        }
        finally
        {
            await SetEveryAcceptWaitsAsync(_host, false);
        }
    }

    // ---- The approval against a move of the same side's assistant (question 14 (a)) ---------------

    [PostgresOnlyFact]
    public Task T22_23_TheApprovalAgainstACounterOfTheSameSidesAssistant_TheDealOrTheCounter_NeverBoth()
        => ApprovalAgainstAMoveAsync("counter_offer");

    [PostgresOnlyFact]
    public Task T22_23_TheApprovalAgainstADeclineOfTheSameSidesAssistant_TheDealOrTheDecline_NeverBoth()
        => ApprovalAgainstAMoveAsync("decline_offer");

    [PostgresOnlyFact]
    public Task T22_23_TheApprovalAgainstACloseOfTheSameSidesAssistant_TheDealOrTheClose_NeverBoth()
        => ApprovalAgainstAMoveAsync("close_negotiation");

    /// <summary>Either the deal or the move, never both; an approval that loses answers 409.</summary>
    private async Task ApprovalAgainstAMoveAsync(string move)
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, offer, waiting) = await WaitingAsync();
            object parameters = move switch
            {
                "counter_offer" => Counter(offer, 90m),
                "decline_offer" => Offer(offer),
                _ => Target(deal.Negotiation),
            };
            var answers = await Task.WhenAll(
                AnswerOf(ApproveAsync(deal.Buyer.Client, waiting)),
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, move, parameters)));
            var (approved, moved) = (answers[0], answers[1]);
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);

            if (approved.Status == HttpStatusCode.OK)
            {
                Assert.True(moved.Status == HttpStatusCode.Conflict && ErrorCodeOf(moved.Body) == "MOVE_REFUSED", moved.Body);
                Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
                Assert.Equal(1, await AcceptedEventsAsync(deal.Negotiation));
            }
            else
            {
                Assert.True(approved.Status == HttpStatusCode.Conflict, approved.Body);
                Assert.NotEqual(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
                Assert.NotEqual(OfferStatus.Open, await OfferStatusAsync(_host, offer));
                Assert.Equal(WaitingAccept.Ended, await StatusOfAsync(deal.Buyer.Client, waiting));
                Assert.Equal(0, await AcceptedEventsAsync(deal.Negotiation));
            }
        }
    }

    // ---- Two final moves of one stopped side: a decline against a wait ---------------------------

    [PostgresOnlyFact]
    public async Task T22_23_ADeclineAgainstAWait_AfterAStop_OneWaitsOrActs_TheOtherRefused_OneFinalMoveRow()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, owners) = await StoppedAsync();
            var answers = await Task.WhenAll(
                AnswerOf(AcceptAsync(deal.Buyer, owners)),
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(owners))));
            var (accepted, declined) = (answers[0], answers[1]);
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
            var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));

            if (accepted.Status == HttpStatusCode.OK)
            {
                // The wait first: the decline's guard reads its final-move row.
                var waiting = WaitingIdOf(accepted, owners);
                Assert.Equal(DoorwayFinalMove.Accept, final.Move);
                Assert.True(declined.Status == HttpStatusCode.Forbidden, declined.Body);
                Assert.Equal(DoorwayRefusals.PlatformLimitMadeText, JsonDocument.Parse(declined.Body).RootElement.GetProperty("errorMessage").GetString());
                Assert.Equal(WaitingAccept.Waiting, (await RowAsync(_host, waiting)).Status);
                Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, owners));
            }
            else
            {
                // The decline first: it ended the offer, so the accept meets its route's 409, or
                // the decline's final-move row and the last-move text.
                Assert.Equal(DoorwayFinalMove.Decline, final.Move);
                Assert.True(
                    (accepted.Status == HttpStatusCode.Conflict && ErrorCodeOf(accepted.Body) == "MOVE_REFUSED")
                    || (accepted.Status == HttpStatusCode.Forbidden
                        && JsonDocument.Parse(accepted.Body).RootElement.GetProperty("errorMessage").GetString() == DoorwayRefusals.PlatformLimitMadeText),
                    $"{(int)accepted.Status} {accepted.Body}");
                Assert.Empty(await RowsOfOfferAsync(_host, owners));
                Assert.Equal(OfferStatus.Declined, await OfferStatusAsync(_host, owners));
            }
        }
    }
}
