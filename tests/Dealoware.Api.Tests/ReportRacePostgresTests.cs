using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.ReportTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-20, T24-21, T24-29 and T24-30 (E8.1, A3, task document 3.7, 3.8): two equal reports at once give
/// one row; different ones at the limit, and different blocks, give one more and no more; the operator's
/// removal against an accept, against the owner's own removal and against another action of
/// the operator gives one outcome, with no half state and no audit row for the one refused. These need
/// row locks: PostgreSQL only, in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class ReportRacePostgresTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public ReportRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T24-21: two equal reports ------------------------------------------------------------------

    [PostgresOnlyFact]
    public async Task T24_21_TheSecondOfTwoEqualReports_WaitsForTheFirst_AndIsAnsweredWithIt()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var reporter = await RegisterAsync(_factory, "reporter");
        var listing = await CreateIdAsync(owner.Client);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithEngineWriteHooks(_factory, PostEndingWith("/reports"), afterWrite: async () =>
        {
            second = ReportListingAsync(reporter.Client, listing, "The second");
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ClientOf(host, reporter);

        using var first = await ReportListingAsync(client, listing, "The first");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.NotNull(second);
        using var repeated = await second;
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await repeated.Content.ReadAsStringAsync());
        Assert.Equal("The first", Assert.Single(await ReportsOfAsync(_factory, reporter.Sub)).Reason);
    }

    [PostgresOnlyFact]
    public async Task T24_21_EqualReports_AndEqualBlocks_SentTogether_GiveOneRowEach()
    {
        var owner = await RegisterAsync(_factory, "owner");
        for (var round = 0; round < 5; round++)
        {
            var reporter = await RegisterAsync(_factory, "reporter");
            var listing = await CreateIdAsync(owner.Client);
            foreach (var send in new Func<Task<HttpResponseMessage>>[]
                     {
                         () => ReportListingAsync(reporter.Client, listing),
                         () => ReportPersonAsync(reporter.Client, owner.Sub),
                         () => reporter.Client.PostAsJsonAsync("/blocks", new { participantId = owner.Sub }),
                     })
            {
                var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => send()));
                Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
                Assert.Equal(5, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
                Assert.Single((await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync()))).Distinct());
                foreach (var answer in answers)
                    answer.Dispose();
            }

            Assert.Equal(2, (await ReportsOfAsync(_factory, reporter.Sub)).Count);
            Assert.Equal(1, await ReadAsync(_factory, db => db.ParticipantBlocks.CountAsync(b => b.OwnerSub == reporter.Sub)));
        }
    }

    // ---- T24-20 and T24-30: different targets at the limit ---------------------------------------------

    /// <summary>
    /// One place left and five sent, each about another target: the first is held after its write, not yet
    /// committed, until the other four wait for the person's row. So a count read before that row is held
    /// reads one too few in all four, and this fails.
    /// </summary>
    private async Task AssertOneMoreAsync(
        ListingParty person, string path, IReadOnlyList<Func<HttpClient, Task<HttpResponseMessage>>> sends, string tooMany)
    {
        var others = new List<Task<HttpResponseMessage>>();
        await using var host = WithEngineWriteHooks(_factory, PostEndingWith(path), afterWrite: async () =>
        {
            others.AddRange(sends.Skip(1).Select(send => send(person.Client)));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory, atLeast: others.Count);
            Assert.DoesNotContain(others, o => o.IsCompleted);
        });
        using var client = ClientOf(host, person);

        await AssertStatusAsync(sends[0](client), HttpStatusCode.Created);

        Assert.Equal(4, others.Count);
        foreach (var other in others)
        {
            using var refused = await other;
            Assert.Equal(
                (HttpStatusCode.Conflict, JsonSerializer.Serialize(new { error = tooMany })),
                (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        }
    }

    [PostgresOnlyFact]
    public async Task T24_20_AtTheLimit_ReportsAboutDifferentListings_SentTogether_MakeExactlyOneMore()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var reporter = await RegisterAsync(_factory, "reporter");
        var sends = new List<Func<HttpClient, Task<HttpResponseMessage>>>();
        for (var i = 0; i < 5; i++)
        {
            var listing = await CreateIdAsync(owner.Client);
            sends.Add(client => ReportListingAsync(client, listing));
        }

        var now = DateTimeOffset.UtcNow;
        await StoreAsync(_factory, Enumerable.Range(0, Report.MostOpenPerReporter - 1)
            .Select(_ => Report.OfListing(reporter.Sub, Guid.NewGuid(), owner.Sub, WhyReported, now)));
        try
        {
            await AssertOneMoreAsync(reporter, "/reports", sends, ReportEndpoints.TooMany);
            Assert.Equal(Report.MostOpenPerReporter, (await ReportsOfAsync(_factory, reporter.Sub)).Count(r => r.Status == Report.Open));
        }
        finally
        {
            // The operator's queue is one for all, and other classes read it in this database.
            await ReadAsync(_factory, db => db.Reports.Where(r => r.ReporterSub == reporter.Sub).ExecuteDeleteAsync());
        }
    }

    [PostgresOnlyFact]
    public async Task T24_30_AtTheLimit_BlocksOfDifferentPeople_SentTogether_MakeExactlyOneMore()
    {
        var person = await RegisterAsync(_factory, "person");
        var sends = new List<Func<HttpClient, Task<HttpResponseMessage>>>();
        for (var i = 0; i < 5; i++)
        {
            var other = await RegisterAsync(_factory, "other");
            sends.Add(client => client.PostAsJsonAsync("/blocks", new { participantId = other.Sub }));
        }

        var now = DateTimeOffset.UtcNow;
        await StoreAsync(_factory, Enumerable.Range(0, ParticipantBlock.MostPerParticipant - 1)
            .Select(_ => ParticipantBlock.Create(person.Sub, $"participant:{Guid.NewGuid()}", now)));

        await AssertOneMoreAsync(person, "/blocks", sends, BlockEndpoints.TooMany);
        Assert.Equal(
            ParticipantBlock.MostPerParticipant,
            await ReadAsync(_factory, db => db.ParticipantBlocks.CountAsync(b => b.OwnerSub == person.Sub && b.RemovedAt == null)));
    }

    // ---- T24-29: the operator's removal and another write of the same listing --------------------------

    /// <summary>An owner's listing with one buyer's open offer to accept, two people's reports of it, and the operator's session.</summary>
    private sealed record Scene(Deal Deal, Guid Report, Guid Twin, Guid Session);

    private async Task<Scene> SceneAsync(bool repeatable = false, Guid? session = null)
    {
        var deal = await DealAsync(_factory, repeatable);
        var (first, second) = (await RegisterAsync(_factory, "reporter"), await RegisterAsync(_factory, "reporter"));
        return new Scene(
            deal,
            await MadeAsync(ReportListingAsync(first.Client, deal.Listing)),
            await MadeAsync(ReportListingAsync(second.Client, deal.Listing)),
            session ?? await AdminSessionAsync(_factory));
    }

    private Task<List<AdminAuditEntry>> AuditAsync(Scene s)
        => AuditOfAsync(_factory, s.Deal.Listing, s.Deal.Negotiation, s.Deal.Offer, s.Report, s.Twin);

    /// <summary>The removal was refused: both reports open, no reason, no audit row, and its token not used up.</summary>
    private async Task AssertNoRemovalFromTheQueueAsync(Scene s)
    {
        Assert.Null((await ListingAsync(_factory, s.Deal.Listing)).RemovalReason);
        foreach (var report in new[] { s.Report, s.Twin })
            Assert.Equal(Report.Open, await ReportStatusAsync(_factory, report));
        Assert.Empty(await AuditAsync(s));
        Assert.DoesNotContain(await EventTestSupport.EventsOfListingAsync(_factory, s.Deal.Listing), e => e.ActorKind == EngineEvent.ActorOperator);
        Assert.Null((await ReadAsync(_factory, db => db.AdminDeleteConfirmTokens.AsNoTracking().SingleAsync(t => t.EntityId == s.Report))).ConsumedAt);
    }

    /// <summary>The removal went through: the listing, its negotiation, its offer and both reports, one audit row each.</summary>
    private async Task AssertRemovedFromTheQueueAsync(Scene s)
    {
        var listing = await ListingAsync(_factory, s.Deal.Listing);
        Assert.NotNull(listing.DeletedAt);
        Assert.Equal(WhyRemoved, listing.RemovalReason);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, s.Deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, s.Deal.Offer)).Status);
        foreach (var report in new[] { s.Report, s.Twin })
            Assert.Equal(Report.Removed, await ReportStatusAsync(_factory, report));
        var audit = await AuditAsync(s);
        Assert.Equal(new[] { s.Deal.Listing, s.Deal.Negotiation, s.Deal.Offer, s.Report, s.Twin }.Order(), audit.Select(a => a.EntityId!.Value).Order());
        Assert.NotNull(Assert.Single(audit.Select(a => a.CorrelationId).Distinct()));
    }

    /// <summary>
    /// The accept holds the listing: the removal waits, then finds what it was shown changed: on a single
    /// item by the listing's own version, on a repeatable one, whose row the accept leaves, by the deal.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T24_29_TheAcceptHoldsFirst_TheRemovalWaits_ThenIs409_AndTheDealStands()
    {
        foreach (var repeatable in new[] { false, true })
        {
            var s = await SceneAsync(repeatable);
            var intent = await IntentAsync(_factory, s.Session, s.Report);
            Task<HttpResponseMessage>? removing = null;
            await using var host = WithEngineWriteHooks(_factory, PostEndingWith("/accept"), afterWrite: async () =>
            {
                removing = RemoveFromAsync(_factory, s.Session, s.Report, intent);
                await WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(removing.IsCompleted);
            });
            using var buyer = ClientOf(host, s.Deal.Buyer);

            await OkAsync(AcceptAsync(buyer, s.Deal.Offer));

            Assert.NotNull(removing);
            await AssertConflictAsync(removing, AdminReportCopy.RemovalChanged);
            Assert.Null((await ListingAsync(_factory, s.Deal.Listing)).DeletedAt);
            Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, s.Deal.Negotiation)).Status);
            Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, s.Deal.Offer)).Status);
            await AssertNoRemovalFromTheQueueAsync(s);

            // Asked again, it shows the deal that stays, and removes the listing.
            var again = await IntentAsync(_factory, s.Session, s.Report);
            Assert.Equal(1, again.Shown.GetProperty("dealsKept").GetInt32());
            await OkBodyAsync(RemoveFromAsync(_factory, s.Session, s.Report, again));
            Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, s.Deal.Negotiation)).Status);
        }
    }

    [PostgresOnlyFact]
    public async Task T24_29_TheRemovalHoldsFirst_TheAcceptWaits_ThenIsRefused_AndNoDealIsMade()
    {
        foreach (var repeatable in new[] { false, true })
        {
            var s = await SceneAsync(repeatable);
            var intent = await IntentAsync(_factory, s.Session, s.Report);
            Task<HttpResponseMessage>? accepting = null;
            await using var host = WithAdminAfterClaim(_factory, async () =>
            {
                accepting = AcceptAsync(s.Deal.Buyer.Client, s.Deal.Offer);
                await WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(accepting.IsCompleted);
            });

            await OkBodyAsync(RemoveFromAsync(host, s.Session, s.Report, intent));

            Assert.NotNull(accepting);
            await AssertStatusAsync(accepting, HttpStatusCode.Conflict);
            await AssertRemovedFromTheQueueAsync(s);
            Assert.Empty(await ReservationsAsync(_factory, s.Deal.Listing));
            Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, s.Deal.Negotiation));
        }
    }

    [PostgresOnlyFact]
    public async Task T24_29_TheOwnersRemovalHoldsFirst_TheOperatorsWaits_ThenIs409_WithNoReasonStored()
    {
        var s = await SceneAsync();
        var intent = await IntentAsync(_factory, s.Session, s.Report);
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithEngineWriteHooks(_factory, c => HttpMethods.IsDelete(c.Request.Method), afterWrite: async () =>
        {
            removing = RemoveFromAsync(_factory, s.Session, s.Report, intent);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });
        using var owner = ClientOf(host, s.Deal.Owner);

        await RemoveOkAsync(owner, s.Deal.Listing);

        Assert.NotNull(removing);
        await AssertConflictAsync(removing, AdminReportCopy.RemovalChanged);
        Assert.NotNull((await ListingAsync(_factory, s.Deal.Listing)).DeletedAt);
        await AssertNoRemovalFromTheQueueAsync(s);
    }

    [PostgresOnlyFact]
    public async Task T24_29_TheOperatorsRemovalHoldsFirst_TheOwnersWaits_ThenIsRefused_AndTheReasonStands()
    {
        var s = await SceneAsync();
        var intent = await IntentAsync(_factory, s.Session, s.Report);
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithAdminAfterClaim(_factory, async () =>
        {
            removing = RemoveAsync(s.Deal.Owner.Client, s.Deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });

        await OkBodyAsync(RemoveFromAsync(host, s.Session, s.Report, intent));

        Assert.NotNull(removing);
        using (var refused = await removing)
            await AssertEngineWriteConflictAsync(refused);
        await AssertRemovedFromTheQueueAsync(s);
        // One event of the removal, the operator's.
        Assert.Equal(EngineEvent.ActorOperator, Assert.Single(
            await EventTestSupport.EventsOfListingAsync(_factory, s.Deal.Listing), e => e.Type == EngineEvent.ListingRemoved).ActorKind);
    }

    /// <summary>One confirm token, sent twice at once: one removal, and the other answer is a refusal.</summary>
    [PostgresOnlyFact]
    public async Task T24_29_OneTokenSentTwiceAtOnce_RemovesOnce()
    {
        for (var round = 0; round < 5; round++)
        {
            var s = await SceneAsync();
            var intent = await IntentAsync(_factory, s.Session, s.Report);
            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => RemoveFromAsync(_factory, s.Session, s.Report, intent)));
            Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
            Assert.Equal(2, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
            await AssertRemovedFromTheQueueAsync(s);
        }
    }

    /// <summary>
    /// Many times over, in one round of three with the removal's rows held before the others come, in the
    /// rest with no order arranged: the operator's removal from two reports in two sessions, a
    /// suspension of the owner from a third, a dismissal, the owner's own removal, an accept, a decline,
    /// a start and one more report. Each answer is a success or a refusal; the listing, its negotiation,
    /// its offer, the reports and the audit log agree with the answers; and PostgreSQL ends no
    /// transaction for a deadlock.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T24_29_EveryWriteAboutAReportedListing_SentTogether_GivesOneOutcome_AndNeverDeadlocks()
    {
        var (sessionA, sessionB) = (await AdminSessionAsync(_factory), await AdminSessionAsync(_factory));
        var before = await SuspensionTestSupport.DeadlocksAsync(_factory);
        var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var round = 0; round < 15; round++)
        {
            var s = await SceneAsync(repeatable: round % 2 == 1, session: sessionA);
            var ownerId = await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == s.Deal.Owner.Sub).Select(p => p.Id).SingleAsync());
            var third = await RegisterAsync(_factory, "third");
            var ofOwner = await MadeAsync(ReportPersonAsync(third.Client, s.Deal.Owner.Sub));
            var other = await CreatedIdAsync(PlaceAsync(s.Deal.Buyer.Client, s.Deal.Negotiation, 410m));
            var (first, twin) = (await IntentAsync(_factory, sessionA, s.Report), await IntentAsync(_factory, sessionB, s.Twin));
            var ownerTag = (await OpenAsync(_factory, sessionA, ofOwner)).ETag;

            // Another one comes first each round, a little earlier than the rest.
            var sent = new Dictionary<string, Func<Task<HttpResponseMessage>>>(StringComparer.Ordinal)
            {
                ["remove"] = () => RemoveFromAsync(_factory, sessionA, s.Report, first),
                ["twin"] = () => RemoveFromAsync(_factory, sessionB, s.Twin, twin),
                ["suspend"] = () => ActAsync(_factory, sessionA, ofOwner, "suspend", new { reason = SuspensionTestSupport.Reason, participantId = s.Deal.Owner.Sub }, ownerTag),
                ["dismiss"] = () => ActAsync(_factory, sessionB, s.Report, "dismiss", null, first.ETag),
                ["owner"] = () => RemoveAsync(s.Deal.Owner.Client, s.Deal.Listing),
                ["accept"] = () => AcceptAsync(s.Deal.Buyer.Client, s.Deal.Offer),
                ["decline"] = () => DeclineAsync(s.Deal.Owner.Client, other),
                ["start"] = () => StartAsync(third.Client, s.Deal.Listing),
                ["report"] = () => ReportListingAsync(third.Client, s.Deal.Listing),
            };
            var names = sent.Keys.ToList();
            names = [.. names.Skip(round % names.Count), .. names.Take(round % names.Count)];
            var sending = new Dictionary<string, Task<HttpResponseMessage>>(StringComparer.Ordinal);
            if (round % 3 == 0)
            {
                // The removal has its rows when all the others come: they wait for it, and for each other.
                await using var holding = WithAdminAfterClaim(_factory, async () =>
                {
                    foreach (var name in names.Where(n => n != "remove"))
                        sending[name] = sent[name]();
                    await WaitUntilARequestWaitsOnARowLockAsync(_factory, atLeast: 3);
                });
                var removed = await RemoveFromAsync(holding, sessionA, s.Report, first);
                sending["remove"] = Task.FromResult(removed);
                Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
                await Task.WhenAll(sending.Values);
            }
            else
            {
                foreach (var name in names)
                {
                    sending[name] = sent[name]();
                    if (sending.Count == 1)
                        await Task.Delay(round);
                }
            }

            var status = new Dictionary<string, HttpStatusCode>(StringComparer.Ordinal);
            foreach (var (name, task) in sending)
            {
                using var response = await task;
                status[name] = response.StatusCode;
                var refused = name is "remove" or "twin" or "suspend" or "dismiss"
                    ? response.StatusCode == HttpStatusCode.Conflict
                    : response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized;
                Assert.True(refused || response.IsSuccessStatusCode, $"round {round}, {name}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                if (response.IsSuccessStatusCode)
                    outcomes[name] = outcomes.GetValueOrDefault(name) + 1;
            }

            bool Did(string name) => (int)status[name] < 300;
            var shown = $"round {round}: {string.Join(", ", status.Select(p => $"{p.Key} {(int)p.Value}"))}";
            var byOperator = new[] { "remove", "twin" }.Count(Did);
            Assert.True(byOperator + (Did("owner") ? 1 : 0) <= 1, shown);
            Assert.False(Did("dismiss") && Did("remove"), shown);

            // The listing and what is about it.
            var listing = await ListingAsync(_factory, s.Deal.Listing);
            Assert.True(listing.DeletedAt is not null == (byOperator + (Did("owner") ? 1 : 0) == 1), shown);
            Assert.Equal(byOperator == 1 ? WhyRemoved : null, listing.RemovalReason);
            var negotiation = (await NegotiationAsync(_factory, s.Deal.Negotiation)).Status;
            Assert.True(
                negotiation == (Did("accept") ? NegotiationStatus.Agreed : listing.DeletedAt is not null ? NegotiationStatus.Closed : NegotiationStatus.Open),
                $"{shown}; {negotiation}");
            Assert.Equal(Did("accept"), (await OfferAsync(_factory, s.Deal.Offer)).Status == OfferStatus.Accepted);
            if (listing.DeletedAt is not null)
            {
                Assert.All(await NegotiationsOfListingAsync(_factory, s.Deal.Listing), n => Assert.NotEqual(NegotiationStatus.Open, n.Status));
                Assert.All(await OffersOfListingAsync(_factory, s.Deal.Listing), o => Assert.NotEqual(OfferStatus.Open, o.Status));
            }

            // The reports: each settled by the action that answered so.
            var expected = byOperator == 1 ? Report.Removed : Report.Open;
            Assert.Equal(Did("dismiss") ? Report.Dismissed : expected, await ReportStatusAsync(_factory, s.Report));
            Assert.Equal(expected, await ReportStatusAsync(_factory, s.Twin));
            Assert.Equal(Did("suspend") ? Report.Suspended : Report.Open, await ReportStatusAsync(_factory, ofOwner));
            Assert.Equal(!Did("suspend"), await ReadAsync(_factory, db => db.Participants.Where(p => p.Id == ownerId).Select(p => p.IsActive).SingleAsync()));

            // The audit log: rows of the actions that went through, and of no other.
            Assert.Equal(byOperator, (await AuditOfAsync(_factory, s.Deal.Listing)).Count);
            Assert.Equal(byOperator + (Did("dismiss") ? 1 : 0), (await AuditOfAsync(_factory, s.Report)).Count);
            Assert.Equal(byOperator, (await AuditOfAsync(_factory, s.Twin)).Count);
            Assert.Equal(Did("suspend") ? 1 : 0, (await AuditOfAsync(_factory, ownerId)).Count);
            Assert.Equal(Did("suspend") ? 1 : 0, (await AuditOfAsync(_factory, ofOwner)).Count);
        }

        // Both kinds of round were there: the removal first, and an accept first, which it does not undo.
        Assert.True(outcomes.GetValueOrDefault("remove") >= 5 && outcomes.GetValueOrDefault("accept") > 0, string.Join(", ", outcomes));
        Assert.Equal(before, await SuspensionTestSupport.DeadlocksAsync(_factory));
        Assert.DoesNotContain(_factory.LogCollector.Lines, l => l.Contains("40P01", StringComparison.Ordinal));
    }
}
