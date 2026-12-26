using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Reports;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-27 and T24-28 (A3, ADM-2, task document 3.8): the operator removes a listing from a report, in
/// two steps: what it will end and a confirm token, then the removal with a reason. It ends what the
/// owner's own removal ends, by the operator; the owner alone reads the reason; and every refusal of
/// the token leaves everything as it was. Runs on both databases; in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class AdminReportRemovalTests : IClassFixture<SuspensionDealTests.Host>
{
    private readonly PlatformTestHost _host;

    public AdminReportRemovalTests(SuspensionDealTests.Host host)
    {
        _host = host.Engine;
    }

    /// <summary>An owner's listing with one buyer's negotiation and the owner's open offer in it, everyone made by the Platform.</summary>
    private async Task<Deal> DealAsync(bool repeatable = false)
    {
        var owner = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client, repeatable ? RepeatableBody() : ListingTestHarness.Body());
        return new Deal(owner, listing, await SideAsync(owner, await PlatformPartyAsync(_host), listing));
    }

    private async Task<Side> AnotherSideAsync(Deal deal, decimal amount)
        => await SideAsync(deal.Owner, await PlatformPartyAsync(_host), deal.Listing, amount);

    // ---- T24-27: the removal ------------------------------------------------------------------------

    [Fact]
    public async Task T24_27_TheRemoval_EndsTheNegotiations_CancelsTheOffers_LeavesTheDeal_ByTheOperator_AuditedAsOne()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        // A repeatable listing: one buyer's deal; two Open negotiations, one of them past its time; one paused.
        var deal = await DealAsync(repeatable: true);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var open = await AnotherSideAsync(deal, 470m);
        var lapsed = await AnotherSideAsync(deal, 480m);
        await SetEndsAtAsync(_host, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
        var paused = await AnotherSideAsync(deal, 490m);
        await SetNegotiationStatusAsync(_host, paused.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        var declined = await AnotherSideAsync(deal, 460m);
        await OkAsync(DeclineAsync(declined.Buyer.Client, declined.Offer));
        // Another listing of the same owner is not touched.
        var elsewhere = await CreateIdAsync(deal.Owner.Client);
        await SideAsync(deal.Owner, open.Buyer, elsewhere);

        var (first, second) = (await PlatformPartyAsync(_host), await PlatformPartyAsync(_host));
        var reports = new List<Guid> { await MadeAsync(ReportListingAsync(first.Client, deal.Listing)), await MadeAsync(ReportListingAsync(second.Client, deal.Listing)) };
        var others = new List<Guid> { await MadeAsync(ReportListingAsync(first.Client, elsewhere)), await MadeAsync(ReportPersonAsync(first.Client, deal.Owner.Sub)) };
        var ended = new[] { open.Negotiation, lapsed.Negotiation, paused.Negotiation, declined.Negotiation };
        var cancelled = new[] { open.Offer, lapsed.Offer, paused.Offer };
        var negotiationsBefore = (await NegotiationsOfListingAsync(_host, deal.Listing)).ToDictionary(n => n.Id);
        var offersBefore = (await OffersOfListingAsync(_host, deal.Listing)).ToDictionary(o => o.Id);
        var untouched = await SnapshotAsync(_host, elsewhere);
        var listingBefore = await ListingAsync(_host, deal.Listing);
        var mark = await MarkAsync(_host);

        var intent = await IntentAsync(_host, session, reports[0]);
        Assert.Equal(["id", "negotiationsEnded", "offersCancelled", "dealsKept", "confirmToken", "expiresAt"], intent.Shown.EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            (reports[0], 4, 3, 1),
            (intent.Shown.GetProperty("id").GetGuid(), intent.Shown.GetProperty("negotiationsEnded").GetInt32(), intent.Shown.GetProperty("offersCancelled").GetInt32(), intent.Shown.GetProperty("dealsKept").GetInt32()));
        // Asking changes nothing, and is no row of the audit log.
        Assert.Equal(mark, await MarkAsync(_host));
        Assert.Empty(await AuditOfAsync(_host, [deal.Listing, .. reports, .. ended, .. cancelled]));

        var answer = await OkBodyAsync(RemoveFromAsync(_host, session, reports[0], intent, "  " + OddReason + "\n"));
        Assert.Equal(("removed", 1, "Removed", 0), (answer.GetProperty("status").GetString(), answer.GetProperty("version").GetInt32(), answer.GetProperty("target").GetProperty("state").GetString(), answer.GetProperty("openReports").GetInt32()));

        // The rows.
        var listing = await ListingAsync(_host, deal.Listing);
        Assert.NotNull(listing.DeletedAt);
        Assert.Equal((OddReason, listingBefore.Version + 1, listingBefore.StoredStatus), (listing.RemovalReason, listing.Version, listing.StoredStatus));
        var negotiations = (await NegotiationsOfListingAsync(_host, deal.Listing)).ToDictionary(n => n.Id);
        foreach (var id in ended)
            Assert.Equal((id == lapsed.Negotiation ? NegotiationStatus.Expired : NegotiationStatus.Closed, negotiationsBefore[id].Version + 1), (negotiations[id].Status, negotiations[id].Version));
        Assert.Equal((NegotiationStatus.Agreed, negotiationsBefore[deal.Negotiation].Version), (negotiations[deal.Negotiation].Status, negotiations[deal.Negotiation].Version));
        var offers = (await OffersOfListingAsync(_host, deal.Listing)).ToDictionary(o => o.Id);
        foreach (var id in cancelled)
            Assert.Equal((OfferStatus.Cancelled, offersBefore[id].Version + 1), (offers[id].Status, offers[id].Version));
        Assert.Equal((OfferStatus.Accepted, OfferStatus.Declined), (offers[deal.Offer].Status, offers[declined.Offer].Status));
        Assert.Equal(untouched, await SnapshotAsync(_host, elsewhere));
        // The deal is still read by both.
        Assert.Equal(("Agreed", "Agreed"), (await StatusReadAsync(deal.Buyer.Client, deal.Negotiation), await StatusReadAsync(deal.Owner.Client, deal.Negotiation)));

        // The events of the owner's own removal, made by the operator.
        const string by = EngineEvent.ActorOperator;
        AssertEvents(
            await EventsOfListingAsync(_host, deal.Listing, mark),
            new Ev(EngineEvent.NegotiationExpired, lapsed.Negotiation, null, null, null, EngineEvent.ActorEngine),
            new Ev(EngineEvent.NegotiationClosed, open.Negotiation, null, null, EngineEvent.ReasonListingRemoved, by),
            new Ev(EngineEvent.NegotiationClosed, paused.Negotiation, null, null, EngineEvent.ReasonListingRemoved, by),
            new Ev(EngineEvent.NegotiationClosed, declined.Negotiation, null, null, EngineEvent.ReasonListingRemoved, by),
            new Ev(EngineEvent.OfferCancelled, open.Negotiation, open.Offer, null, EngineEvent.ReasonListingRemoved, by, 470m, "USD"),
            new Ev(EngineEvent.OfferCancelled, lapsed.Negotiation, lapsed.Offer, null, EngineEvent.ReasonListingRemoved, by, 480m, "USD"),
            new Ev(EngineEvent.OfferCancelled, paused.Negotiation, paused.Offer, null, EngineEvent.ReasonListingRemoved, by, 490m, "USD"),
            new Ev(EngineEvent.ListingRemoved, null, null, deal.Listing, null, by));

        // One audit row for each record that changed, no other, tied by one correlation ID.
        var audit = await AuditOfAsync(_host, [deal.Listing, deal.Negotiation, deal.Offer, declined.Offer, .. reports, .. others, .. ended, .. cancelled]);
        var correlation = Assert.Single(audit.Select(a => a.CorrelationId).Distinct());
        Assert.NotNull(correlation);
        Assert.Equal(audit.Count, await ReadAsync(_host, db => db.AdminAuditLog.CountAsync(a => a.CorrelationId == correlation)));
        Assert.Equal(
            new[] { deal.Listing }.Concat(ended).Concat(cancelled).Concat(reports).Order(),
            audit.Select(a => a.EntityId!.Value).Order());
        Assert.All(audit, a => Assert.Equal(TestCoreOwner.Email, a.ActorEmail));

        var ofListing = Assert.Single(audit, a => a.EntityId == deal.Listing);
        Assert.Equal((AdminAuditActions.EntityDelete, "Artifact"), (ofListing.Action, ofListing.EntityType));
        Assert.Equal(["EntityVersion", "ListingRemovalReason", "SoftDeletedAt"], FieldsOf(ofListing.AfterSnapshot));
        Assert.Equal((null, null, $"{listingBefore.Version}"), (ValueOf(ofListing.BeforeSnapshot, "ListingRemovalReason"), ValueOf(ofListing.BeforeSnapshot, "SoftDeletedAt"), ValueOf(ofListing.BeforeSnapshot, "EntityVersion")));
        Assert.Equal((OddReason, $"{listing.Version}"), (ValueOf(ofListing.AfterSnapshot, "ListingRemovalReason"), ValueOf(ofListing.AfterSnapshot, "EntityVersion")));
        Assert.Equal(listing.DeletedAt, DateTimeOffset.Parse(ValueOf(ofListing.AfterSnapshot, "SoftDeletedAt")!, System.Globalization.CultureInfo.InvariantCulture));

        void AssertMoved(AdminAuditEntry row, string type, string field, string from, string to, uint before, uint after)
        {
            Assert.Equal((AdminAuditActions.EntityEdit, type), (row.Action, row.EntityType));
            Assert.Equal(["EntityVersion", field], FieldsOf(row.BeforeSnapshot).Order(StringComparer.Ordinal));
            Assert.Equal((from, $"{before}"), (ValueOf(row.BeforeSnapshot, field), ValueOf(row.BeforeSnapshot, "EntityVersion")));
            Assert.Equal((to, $"{after}"), (ValueOf(row.AfterSnapshot, field), ValueOf(row.AfterSnapshot, "EntityVersion")));
        }

        foreach (var id in ended)
            AssertMoved(Assert.Single(audit, a => a.EntityId == id), "Negotiation", "NegotiationStatus",
                negotiationsBefore[id].Status.ToString(), negotiations[id].Status.ToString(), negotiationsBefore[id].Version, negotiations[id].Version);
        foreach (var id in cancelled)
            AssertMoved(Assert.Single(audit, a => a.EntityId == id), "Offer", "OfferStatus", "Open", "Cancelled", offersBefore[id].Version, offers[id].Version);
        foreach (var id in reports)
            await AssertSettledRowAsync(_host, Assert.Single(audit, a => a.EntityId == id), id, Report.Removed, correlation);
        // The reports about the owner's other listing and about the owner stay.
        foreach (var id in others)
            Assert.Equal(Report.Open, await ReportStatusAsync(_host, id));
    }

    [Fact]
    public async Task T24_27_TheOwnersRead_ShowsTheReason_NobodyElsesDoes_NorAfterTheirOwnRemoval()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var owner = await PlatformPartyAsync(_host);
        var buyer = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        var side = await SideAsync(owner, buyer, listing);
        var own = await CreateIdAsync(owner.Client);
        await RemoveOkAsync(owner.Client, own);
        var bot = await CreateBotAsync(_host, owner.Sub, scope: "assistant");
        using var assistant = KeyClient(_host, bot.ApiKey);
        using var nobody = _host.ClientFrom();

        async Task<string> GetAsync(HttpClient client, Guid id, HttpStatusCode expected)
        {
            using var response = await client.GetAsync($"/artifacts/{id}");
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
            return text;
        }

        var (byBuyer, byAssistant, byNobody) = (await GetAsync(buyer.Client, own, HttpStatusCode.NotFound), await GetAsync(assistant, own, HttpStatusCode.Forbidden), await GetAsync(nobody, own, HttpStatusCode.Unauthorized));
        await RemovedFromAsync(_host, session, await MadeAsync(ReportListingAsync(reporter.Client, listing)), OddReason);

        // The owner, with their key and through their pass: byte for byte.
        var expected = SuspensionTestSupport.Body("This listing was removed by the operator.", OddReason);
        using (var read = await owner.Client.GetAsync($"/artifacts/{listing}"))
        {
            Assert.Equal((HttpStatusCode.NotFound, "application/json"), (read.StatusCode, read.Content.Headers.ContentType?.MediaType));
            Assert.Equal(expected, await read.Content.ReadAsStringAsync());
        }

        using (var read = await WithPassAsync(_host, await IssuePassAsync(_host, owner.Sub, NewSession()), HttpMethod.Get, $"/artifacts/{listing}"))
            Assert.Equal((HttpStatusCode.NotFound, expected), (read.StatusCode, await read.Content.ReadAsStringAsync()));

        // Everyone else: as for any listing that is not there.
        Assert.Equal(string.Empty, byBuyer);
        foreach (var client in new[] { buyer.Client, reporter.Client })
            Assert.Equal(byBuyer, await GetAsync(client, listing, HttpStatusCode.NotFound));
        Assert.Equal(byAssistant, await GetAsync(assistant, listing, HttpStatusCode.Forbidden));
        Assert.Equal(byNobody, await GetAsync(nobody, listing, HttpStatusCode.Unauthorized));
        // The owner's own removal has no reason to read, nor has an unknown listing.
        Assert.Equal(string.Empty, await GetAsync(owner.Client, own, HttpStatusCode.NotFound));
        Assert.Equal(string.Empty, await GetAsync(owner.Client, Guid.NewGuid(), HttpStatusCode.NotFound));

        // No other answer to either party has it.
        foreach (var (client, path) in new[] { (owner.Client, "/artifacts"), (owner.Client, $"/negotiations/{side.Negotiation}"), (buyer.Client, $"/negotiations/{side.Negotiation}"), (buyer.Client, $"/offers/{side.Offer}") })
        {
            using var read = await client.GetAsync(path);
            var text = await read.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.DoesNotContain("kopiert", text, StringComparison.Ordinal);
        }

        // Every other call of the owner on it: the empty 404.
        foreach (var call in new[] { RemoveAsync(owner.Client, listing), PauseAsync(owner.Client, listing), ResumeAsync(owner.Client, listing) })
            using (var response = await call)
                Assert.Equal((HttpStatusCode.NotFound, string.Empty), (response.StatusCode, await response.Content.ReadAsStringAsync()));
        Assert.Equal("Closed", await StatusReadAsync(buyer.Client, side.Negotiation));
    }

    /// <summary>A listing with nothing about it, of a suspended owner, is removed too; the reason's own limits.</summary>
    [Fact]
    public async Task T24_27_AListingWithNoNegotiation_OfASuspendedOwner_IsRemoved_WithTheLongestReason_KeptWholeInItsAuditRow()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, listing));
        await SuspendAsync(_host, owner.Sub);
        var intent = await IntentAsync(_host, session, report);
        Assert.Equal((0, 0, 0), (intent.Shown.GetProperty("negotiationsEnded").GetInt32(), intent.Shown.GetProperty("offersCancelled").GetInt32(), intent.Shown.GetProperty("dealsKept").GetInt32()));

        async Task AssertReasonAsync(object body, string message)
        {
            using var response = await ActAsync(_host, session, report, "remove", body, intent.ETag, intent.Token);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
            var only = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject());
            Assert.Equal(("reason", message), (only.Name, only.Value.GetString()));
        }

        foreach (object body in new object[] { new { }, new { reason = (string?)null }, new { reason = " \n " } })
            await AssertReasonAsync(body, AdminEditCopy.ReasonRequired);
        await AssertReasonAsync(new { reason = new string('r', 501) }, AdminEditCopy.ReasonTooLong);
        await AssertReasonAsync(new { reason = "a\0b" }, AdminEditCopy.ReasonHasNul);
        foreach (var body in new[] { string.Empty, "[]", """{"reason":5}""", """{"reason":"Why","participantId":"x"}""" })
            await AssertStatusAsync(ActAsync(_host, session, report, "remove", body, intent.ETag, intent.Token), HttpStatusCode.BadRequest);

        // None of these used the token up.
        var longest = string.Concat(Enumerable.Repeat("ß«»\n🚲", 84))[..500];
        await OkBodyAsync(RemoveFromAsync(_host, session, report, intent, longest));
        Assert.Equal(longest, (await ListingAsync(_host, listing)).RemovalReason);
        Assert.Equal(longest, ValueOf(Assert.Single(await AuditOfAsync(_host, listing)).AfterSnapshot, "ListingRemovalReason"));
    }

    /// <summary>The listing's own rule: a reason of 1 to 500 characters that can be stored, set by the operator's removal alone, once.</summary>
    [Fact]
    public void T24_27_AListingKeepsAReason_OnlyFromTheOperatorsRemoval_AndOnlyOnce()
    {
        var now = DateTimeOffset.UtcNow;
        static Artifact New() => Artifact.Create("participant:owner", [SubjectEntity.Create("A listed item", null)], "sell");
        var listing = New();
        foreach (var bad in new[] { string.Empty, "  \n", " untrimmed", new string('r', 501), "a\0b" })
            Assert.ThrowsAny<ArgumentException>(() => listing.MarkRemovedByOperator(bad, now));
        Assert.Equal((null, null), (listing.DeletedAt, listing.RemovalReason));

        Assert.True(listing.MarkRemovedByOperator("Why\nso", now));
        Assert.Equal((now, "Why\nso"), (listing.DeletedAt, listing.RemovalReason));
        Assert.False(listing.MarkRemovedByOperator("Another", now.AddMinutes(1)));
        Assert.False(listing.MarkRemoved(now.AddMinutes(1)));
        Assert.Equal((now, "Why\nso"), (listing.DeletedAt, listing.RemovalReason));

        var byOwner = New();
        Assert.True(byOwner.MarkRemoved(now));
        Assert.False(byOwner.MarkRemovedByOperator("Too late", now));
        Assert.Null(byOwner.RemovalReason);
    }

    // ---- T24-28: the token -----------------------------------------------------------------------------

    [Fact]
    public async Task T24_28_ATokenThatIsMissing_Used_Expired_OfAnotherSession_OrOfAnotherReport_IsRefused_AndNothingChanges()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var deal = await DealAsync();
        var reporter = await PlatformPartyAsync(_host);
        var another = await PlatformPartyAsync(_host);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, deal.Listing));
        var twin = await MadeAsync(ReportListingAsync(another.Client, deal.Listing));
        var ofPerson = await MadeAsync(ReportPersonAsync(reporter.Client, deal.Owner.Sub));
        var before = await SnapshotAsync(_host, deal.Listing);
        var mark = await MarkAsync(_host);

        async Task AssertNothingChangedAsync()
        {
            Assert.Equal(before, await SnapshotAsync(_host, deal.Listing));
            Assert.Null((await ListingAsync(_host, deal.Listing)).RemovalReason);
            Assert.Equal(mark, await MarkAsync(_host));
            foreach (var id in new[] { report, twin, ofPerson })
                Assert.Equal((Report.Open, 0u), ((await ReportAsync(_host, id)).Status, (await ReportAsync(_host, id)).Version));
            Assert.Empty(await AuditOfAsync(_host, deal.Listing, deal.Negotiation, deal.Offer, report, twin, ofPerson));
        }

        async Task AssertInvalidAsync(string token, string etag, Guid? by = null, Guid? on = null)
            => await AssertConflictAsync(
                ActAsync(_host, by ?? session, on ?? report, "remove", new { reason = WhyRemoved }, etag, token), AdminReportCopy.TokenInvalid, AdminDeleteCopy.TokenInvalidError);

        // None, one that is no token, an unknown one, and a report that is about no listing.
        var (_, etag) = await OpenAsync(_host, session, report);
        await AssertStatusAsync(ActAsync(_host, session, report, "remove", new { reason = WhyRemoved }, etag), HttpStatusCode.PreconditionRequired);
        await AssertStatusAsync(ActAsync(_host, session, report, "remove", new { reason = WhyRemoved }, etag, "abc"), HttpStatusCode.BadRequest);
        await AssertStatusAsync(ActAsync(_host, session, report, "remove", new { reason = WhyRemoved }, etag: null, new string('0', 64)), HttpStatusCode.PreconditionRequired);
        await AssertInvalidAsync(new string('0', 64), etag);
        await AssertStatusAsync(ActAsync(_host, session, ofPerson, "removal-intent", null, (await OpenAsync(_host, session, ofPerson)).ETag), HttpStatusCode.BadRequest);
        await AssertStatusAsync(ActAsync(_host, session, ofPerson, "remove", new { reason = WhyRemoved }, (await OpenAsync(_host, session, ofPerson)).ETag, new string('0', 64)), HttpStatusCode.BadRequest);
        await AssertNothingChangedAsync();

        // Of another session, and of another report about the same listing.
        var intent = await IntentAsync(_host, session, report);
        var otherSession = await ListingTestHarness.AdminSessionAsync(_host);
        await AssertInvalidAsync(intent.Token, intent.ETag, by: otherSession);
        await AssertInvalidAsync(intent.Token, (await OpenAsync(_host, session, twin)).ETag, on: twin);
        await AssertNothingChangedAsync();

        // A second intent replaces the first one's.
        var second = await IntentAsync(_host, session, report);
        Assert.NotEqual(intent.Token, second.Token);
        await AssertInvalidAsync(intent.Token, intent.ETag);
        await AssertNothingChangedAsync();

        // Run out.
        await ReadAsync(_host, db => db.AdminDeleteConfirmTokens.Where(t => t.EntityId == report)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UnixEpoch)));
        await AssertInvalidAsync(second.Token, second.ETag);
        await AssertNothingChangedAsync();

        // Used.
        var third = await IntentAsync(_host, session, report);
        await ReadAsync(_host, db => db.AdminDeleteConfirmTokens.Where(t => t.EntityId == report)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, DateTimeOffset.UtcNow)));
        await AssertInvalidAsync(third.Token, third.ETag);
        await AssertNothingChangedAsync();

        // One that is good, and once more after it: the report is decided.
        var good = await IntentAsync(_host, session, report);
        await OkBodyAsync(RemoveFromAsync(_host, session, report, good));
        await AssertConflictAsync(RemoveFromAsync(_host, session, report, good), AdminReportCopy.Decided);
        Assert.Equal(Report.Removed, await ReportStatusAsync(_host, twin));
        Assert.Single(await AuditOfAsync(_host, deal.Listing));
    }

    /// <summary>
    /// What the operator was shown has changed since: an offer, a start, a move of a negotiation; made
    /// after the intent, and made after the removal's own checks. The token is not used up by it.
    /// </summary>
    [Theory]
    [InlineData("offer", false)]
    [InlineData("offer", true)]
    [InlineData("decline", false)]
    [InlineData("decline", true)]
    [InlineData("start", false)]
    [InlineData("start", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    [InlineData("edit", false)]
    [InlineData("edit", true)]
    public async Task T24_28_ATokenMadeStale_ByAMoveAboutTheListing_IsRefused_AndNothingIsRemoved(string move, bool afterTheChecks)
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var deal = await DealAsync();
        var reporter = await PlatformPartyAsync(_host);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, deal.Listing));
        var intent = await IntentAsync(_host, session, report);
        var after = string.Empty;
        async Task MoveAsync()
        {
            switch (move)
            {
                case "offer":
                    await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 410m));
                    break;
                case "decline":
                    await OkAsync(DeclineAsync(deal.Buyer.Client, deal.Offer));
                    break;
                case "start":
                    await StartIdAsync(reporter.Client, deal.Listing);
                    break;
                case "close":
                    await OkAsync(CloseAsync(deal.Buyer.Client, deal.Negotiation));
                    break;
                default:
                    await EditOkAsync(deal.Owner.Client, deal.Listing, ListingTestHarness.Body("Another item"), 0);
                    break;
            }

            after = await SnapshotAsync(_host, deal.Listing);
        }

        // An edit moves the listing's own version, which the report's edit token covers as well.
        if (afterTheChecks)
        {
            await using var hooked = WithAdminBeforeWrite(_host, MoveAsync);
            await AssertConflictAsync(RemoveFromAsync(hooked, session, report, intent), AdminReportCopy.RemovalChanged);
        }
        else
        {
            await MoveAsync();
            await AssertConflictAsync(RemoveFromAsync(_host, session, report, intent), move == "edit" ? AdminReportCopy.Changed : AdminReportCopy.RemovalChanged);
        }

        Assert.NotEqual(string.Empty, after);
        Assert.Equal(after, await SnapshotAsync(_host, deal.Listing));
        Assert.Null((await ListingAsync(_host, deal.Listing)).DeletedAt);
        Assert.Equal(Report.Open, await ReportStatusAsync(_host, report));
        Assert.Empty(await AuditOfAsync(_host, deal.Listing, deal.Negotiation, deal.Offer, report));
        Assert.Null((await ReadAsync(_host, db => db.AdminDeleteConfirmTokens.AsNoTracking().SingleAsync(t => t.EntityId == report))).ConsumedAt);

        // Asked again, it goes through.
        await RemovedFromAsync(_host, session, report);
        Assert.NotNull((await ListingAsync(_host, deal.Listing)).DeletedAt);
    }

    [Fact]
    public async Task T24_28_AListingRemovedMeanwhile_Is409_AtBothSteps_AndTheReportIsDismissed()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, listing));
        var intent = await IntentAsync(_host, session, report);
        await RemoveOkAsync(owner.Client, listing);

        await AssertConflictAsync(RemoveFromAsync(_host, session, report, intent), AdminReportCopy.Changed);
        var (_, etag) = await OpenAsync(_host, session, report);
        await AssertConflictAsync(ActAsync(_host, session, report, "removal-intent", null, etag), AdminReportCopy.ListingRemoved);
        await AssertConflictAsync(ActAsync(_host, session, report, "remove", new { reason = WhyRemoved }, etag, intent.Token), AdminReportCopy.ListingRemoved);
        Assert.Null((await ListingAsync(_host, listing)).RemovalReason);
        Assert.Empty(await AuditOfAsync(_host, listing, report));

        await OkBodyAsync(DismissAsync(_host, session, report));
    }
}
