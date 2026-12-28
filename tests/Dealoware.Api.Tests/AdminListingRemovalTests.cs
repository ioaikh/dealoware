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
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-52, T23-53 and T23-54 for the removal (A2, task document 3.10): the operator removes a listing
/// from its own address, on hold or not, in the two steps T24's removal from a report has: what it
/// will end and a confirm token, then the removal with a reason the owner reads. The same rows end,
/// the same reports are settled and the same audit rows are written; a token of one address is
/// refused at the other. Runs on both databases; in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class AdminListingRemovalTests : IClassFixture<SuspensionDealTests.Host>
{
    /// <summary>A name no audit row may repeat.</summary>
    private const string ListingName = "TESTname kept out of the log";

    private readonly PlatformTestHost _host;

    public AdminListingRemovalTests(SuspensionDealTests.Host host)
    {
        _host = host.Engine;
    }

    private static string PathOf(Guid listing, string step) => $"{AdminListingRemovalEndpoints.BasePath}/{listing}/{step}";

    private Task<HttpResponseMessage> SendAsync(Guid session, Guid listing, string step, object? body, string? etag, string? token = null)
        => AdminSendAsync(
            _host, HttpMethod.Post, PathOf(listing, step), session,
            body is null ? null : body as string ?? JsonSerializer.Serialize(body), etag,
            token is null ? null : new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });

    /// <summary>The first step: what the operator was shown, the confirm token, and the listing's edit token.</summary>
    private async Task<Intent> AskAsync(Guid session, Guid listing)
    {
        var etag = await AdminETagAsync(_host, session, listing);
        using var response = await SendAsync(session, listing, "removal-intent", null, etag);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"intent: {(int)response.StatusCode} {text}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var shown = JsonDocument.Parse(text).RootElement.Clone();
        return new Intent(shown, shown.GetProperty("confirmToken").GetString()!, etag);
    }

    private Task<HttpResponseMessage> RemoveAsync(Guid session, Guid listing, Intent intent, string reason = WhyRemoved)
        => SendAsync(session, listing, "remove", new { reason }, intent.ETag, intent.Token);

    /// <summary>An owner's listing with one buyer's negotiation and the owner's open offer in it.</summary>
    private async Task<Deal> DealAsync(string? json = null)
    {
        var owner = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client, json ?? ListingTestHarness.Body(ListingName));
        return new Deal(owner, listing, await SideAsync(owner, await PlatformPartyAsync(_host), listing));
    }

    // ---- T23-52, T23-54: the removal ------------------------------------------------------------------------

    /// <summary>A listing on hold because of a listed word, with an open offer and two reports; and one not on hold.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T23_52_TheRemoval_EndsWhatAReportsRemovalEnds_SettlesTheReports_AndTheOwnerReadsTheReason(bool onHold)
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var deal = await DealAsync();
        var (first, second) = (await PlatformPartyAsync(_host), await PlatformPartyAsync(_host));
        var reports = new[] { await MadeAsync(ReportListingAsync(first.Client, deal.Listing)), await MadeAsync(ReportListingAsync(second.Client, deal.Listing)) };
        var ofPerson = await MadeAsync(ReportPersonAsync(first.Client, deal.Owner.Sub));
        if (onHold)
            await HoldByEditAsync(_host, deal.Owner.Client, deal.Listing, name: ListingName);
        Assert.Equal(onHold ? ListingStatus.Held : ListingStatus.Active, (await ListingAsync(_host, deal.Listing)).Status);
        // What an edit does to the offers is T10's matter: the owner makes one on the listing as it is now.
        if ((await OffersOfListingAsync(_host, deal.Listing)).All(o => o.Status != OfferStatus.Open))
            await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 455m));
        var open = (await OffersOfListingAsync(_host, deal.Listing)).Where(o => o.Status == OfferStatus.Open).Select(o => o.Id).ToList();
        Assert.NotEmpty(open);
        var before = await ListingAsync(_host, deal.Listing);
        var mark = await MarkAsync(_host);
        var had = (await AuditOfAsync(_host, [deal.Listing, deal.Negotiation, ofPerson, .. reports, .. open])).Select(a => a.Id).ToHashSet();

        var intent = await AskAsync(session, deal.Listing);
        Assert.Equal(["id", "negotiationsEnded", "offersCancelled", "dealsKept", "confirmToken", "expiresAt"], intent.Shown.EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            (deal.Listing, 1, open.Count, 0),
            (intent.Shown.GetProperty("id").GetGuid(), intent.Shown.GetProperty("negotiationsEnded").GetInt32(), intent.Shown.GetProperty("offersCancelled").GetInt32(), intent.Shown.GetProperty("dealsKept").GetInt32()));
        // Asking changes nothing, and is no row of the audit log.
        Assert.Equal(mark, await MarkAsync(_host));

        var answer = await OkBodyAsync(RemoveAsync(session, deal.Listing, intent, "  " + OddReason + "\n"));
        Assert.Equal((deal.Listing, true, true), (
            answer.GetProperty("id").GetGuid(),
            answer.GetProperty("deletedAt").ValueKind == JsonValueKind.String,
            answer.GetProperty("hold").ValueKind == JsonValueKind.Null));

        var listing = await ListingAsync(_host, deal.Listing);
        Assert.Equal((OddReason, before.Version + 1), (listing.RemovalReason, listing.Version));
        Assert.NotNull(listing.DeletedAt);
        Assert.Equal(NegotiationStatus.Closed, Assert.Single(await NegotiationsOfListingAsync(_host, deal.Listing)).Status);
        Assert.All((await OffersOfListingAsync(_host, deal.Listing)).Where(o => open.Contains(o.Id)), o => Assert.Equal(OfferStatus.Cancelled, o.Status));
        var hold = await HoldsAsync(_host, deal.Listing);
        Assert.Equal(onHold ? [ListingHold.EndedByRemoval] : [], hold.Select(h => h.EndedBy));
        Assert.Contains(await EventsOfListingAsync(_host, deal.Listing, mark), e => e.Type == EngineEvent.ListingRemoved && e.ActorKind == EngineEvent.ActorOperator);

        // T24's rule: every open report about the listing, and no other.
        foreach (var id in reports)
            Assert.Equal(Report.Removed, await ReportStatusAsync(_host, id));
        Assert.Equal(Report.Open, await ReportStatusAsync(_host, ofPerson));

        // One audit row for each record that changed, no other, tied by one correlation ID, with no text of the listing.
        var audit = (await AuditOfAsync(_host, [deal.Listing, deal.Negotiation, ofPerson, .. reports, .. open])).Where(a => !had.Contains(a.Id)).ToList();
        var correlation = Assert.Single(audit.Select(a => a.CorrelationId).Distinct());
        Assert.NotNull(correlation);
        Assert.Equal(new[] { deal.Listing, deal.Negotiation }.Concat(reports).Concat(open).Order(), audit.Select(a => a.EntityId!.Value).Order());
        Assert.Equal(audit.Count, await ReadAsync(_host, db => db.AdminAuditLog.CountAsync(a => a.CorrelationId == correlation)));
        foreach (var id in reports)
            await AssertSettledRowAsync(_host, Assert.Single(audit, a => a.EntityId == id), id, Report.Removed, correlation);
        var ofListing = Assert.Single(audit, a => a.EntityId == deal.Listing);
        Assert.Equal((AdminAuditActions.EntityDelete, "Artifact", TestCoreOwner.Email), (ofListing.Action, ofListing.EntityType, ofListing.ActorEmail));
        Assert.Equal(["EntityVersion", "ListingRemovalReason", "SoftDeletedAt"], FieldsOf(ofListing.AfterSnapshot));
        Assert.Equal((null, OddReason), (ValueOf(ofListing.BeforeSnapshot, "ListingRemovalReason"), ValueOf(ofListing.AfterSnapshot, "ListingRemovalReason")));
        Assert.All(audit, a => Assert.DoesNotContain("TESTname", a.BeforeSnapshot + a.AfterSnapshot, StringComparison.Ordinal));

        // The owner alone reads the reason.
        using (var read = await deal.Owner.Client.GetAsync($"/artifacts/{deal.Listing}"))
            Assert.Equal((HttpStatusCode.NotFound, SuspensionTestSupport.Body("This listing was removed by the operator.", OddReason)), (read.StatusCode, await read.Content.ReadAsStringAsync()));
        using (var read = await deal.Buyer.Client.GetAsync($"/artifacts/{deal.Listing}"))
            Assert.Equal((HttpStatusCode.NotFound, string.Empty), (read.StatusCode, await read.Content.ReadAsStringAsync()));

        // Once more: there is no such listing now, at either step.
        await AssertStatusAsync(SendAsync(session, deal.Listing, "removal-intent", null, intent.ETag), HttpStatusCode.NotFound);
        await AssertStatusAsync(RemoveAsync(session, deal.Listing, intent), HttpStatusCode.NotFound);
    }

    // ---- T23-52: the reason and the token ------------------------------------------------------------------------

    [Fact]
    public async Task T23_52_WithoutAReasonOrAToken_OrWithATokenOfAnotherAddress_ItIsRefused_AndNothingChanges()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var deal = await DealAsync();
        var another = await CreateIdAsync(deal.Owner.Client);
        var reporter = await PlatformPartyAsync(_host);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, deal.Listing));
        var before = await SnapshotAsync(_host, deal.Listing);
        var mark = await MarkAsync(_host);

        async Task AssertNothingChangedAsync()
        {
            Assert.Equal(before, await SnapshotAsync(_host, deal.Listing));
            Assert.Equal(mark, await MarkAsync(_host));
            Assert.Equal(Report.Open, await ReportStatusAsync(_host, report));
            Assert.Empty(await AuditOfAsync(_host, deal.Listing, deal.Negotiation, deal.Offer, report));
        }

        Task AssertInvalidAsync(Task<HttpResponseMessage> sending) => AssertConflictAsync(sending, AdminReportCopy.TokenInvalid, AdminDeleteCopy.TokenInvalidError);
        object why = new { reason = WhyRemoved };

        // No token, one that is no token, and one nobody was given.
        var intent = await AskAsync(session, deal.Listing);
        await AssertStatusAsync(SendAsync(session, deal.Listing, "remove", why, intent.ETag), HttpStatusCode.PreconditionRequired);
        await AssertStatusAsync(SendAsync(session, deal.Listing, "remove", why, intent.ETag, "abc"), HttpStatusCode.BadRequest);
        await AssertInvalidAsync(SendAsync(session, deal.Listing, "remove", why, intent.ETag, new string('0', 64)));

        // No reason, an empty one, one too long, one that cannot be stored: the sentence of each.
        foreach (var (body, message) in new (object, string)[]
                 {
                     (new { }, AdminEditCopy.ReasonRequired),
                     (new { reason = " \n " }, AdminEditCopy.ReasonRequired),
                     (new { reason = new string('r', 501) }, AdminEditCopy.ReasonTooLong),
                     (new { reason = "a\0b" }, AdminEditCopy.ReasonHasNul)
                 })
        {
            using var response = await SendAsync(session, deal.Listing, "remove", body, intent.ETag, intent.Token);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
            var only = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject());
            Assert.Equal(("reason", message), (only.Name, only.Value.GetString()));
        }

        await AssertNothingChangedAsync();

        // A token for a report about the listing is refused here, and one made here at the report; so is
        // one of another listing, and one of another session.
        var ofReport = await IntentAsync(_host, session, report);
        await AssertInvalidAsync(SendAsync(session, deal.Listing, "remove", why, intent.ETag, ofReport.Token));
        await AssertInvalidAsync(ActAsync(_host, session, report, "remove", why, ofReport.ETag, intent.Token));
        await AssertInvalidAsync(SendAsync(session, deal.Listing, "remove", why, intent.ETag, (await AskAsync(session, another)).Token));
        await AssertInvalidAsync(SendAsync(await ListingTestHarness.AdminSessionAsync(_host), deal.Listing, "remove", why, intent.ETag, intent.Token));
        await AssertNothingChangedAsync();

        // None of these used either token up; a second intent replaces the first one's.
        var next = await AskAsync(session, deal.Listing);
        await AssertInvalidAsync(RemoveAsync(session, deal.Listing, intent));
        await OkBodyAsync(RemoveAsync(session, deal.Listing, next));
        Assert.Equal(Report.Removed, await ReportStatusAsync(_host, report));
    }

    // ---- T23-53: the edit token ----------------------------------------------------------------------------------

    [Fact]
    public async Task T23_53_WithoutIfMatch_428_AListingEditedSinceItWasOpened_409_AndOneThatIsNotThere_404()
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var deal = await DealAsync();
        var intent = await AskAsync(session, deal.Listing);
        object why = new { reason = WhyRemoved };
        await AssertStatusAsync(SendAsync(session, deal.Listing, "removal-intent", null, etag: null), HttpStatusCode.PreconditionRequired);
        await AssertStatusAsync(SendAsync(session, deal.Listing, "remove", why, etag: null, intent.Token), HttpStatusCode.PreconditionRequired);
        await AssertStatusAsync(SendAsync(session, deal.Listing, "removal-intent", null, "\"0\""), HttpStatusCode.BadRequest);

        await EditOkAsync(deal.Owner.Client, deal.Listing, ListingTestHarness.Body("Another item"), (await ListingAsync(_host, deal.Listing)).Version);
        await AssertConflictAsync(SendAsync(session, deal.Listing, "removal-intent", null, intent.ETag), AdminEditCopy.Conflict);
        await AssertConflictAsync(RemoveAsync(session, deal.Listing, intent), AdminEditCopy.Conflict);

        await AssertStatusAsync(SendAsync(session, Guid.NewGuid(), "removal-intent", null, intent.ETag), HttpStatusCode.NotFound);
        await AssertStatusAsync(SendAsync(session, Guid.NewGuid(), "remove", why, intent.ETag, intent.Token), HttpStatusCode.NotFound);
        Assert.Null((await ListingAsync(_host, deal.Listing)).DeletedAt);
        Assert.Empty(await AuditOfAsync(_host, deal.Listing, deal.Negotiation, deal.Offer));
    }

    /// <summary>What the operator was shown changed after the intent, or after the removal's own checks: refused, and asked again it goes through.</summary>
    [Theory]
    [InlineData("offer", false)]
    [InlineData("offer", true)]
    [InlineData("edit", true)]
    public async Task T23_53_AMoveAboutTheListing_AfterTheNumbersWereShown_IsRefused_AndNothingIsRemoved(string move, bool afterTheChecks)
    {
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var deal = await DealAsync();
        var intent = await AskAsync(session, deal.Listing);
        async Task MoveAsync()
        {
            if (move == "offer")
                await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 410m));
            else
                await EditOkAsync(deal.Owner.Client, deal.Listing, ListingTestHarness.Body("Another item"), (await ListingAsync(_host, deal.Listing)).Version);
        }

        if (afterTheChecks)
        {
            await using var hooked = WithAdminBeforeWrite(_host, MoveAsync);
            await AssertConflictAsync(
                AdminSendAsync(
                    hooked, HttpMethod.Post, PathOf(deal.Listing, "remove"), session, JsonSerializer.Serialize(new { reason = WhyRemoved }), intent.ETag,
                    new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = intent.Token }),
                AdminReportCopy.RemovalChanged);
        }
        else
        {
            await MoveAsync();
            await AssertConflictAsync(RemoveAsync(session, deal.Listing, intent), AdminReportCopy.RemovalChanged);
        }

        Assert.Null((await ListingAsync(_host, deal.Listing)).DeletedAt);
        Assert.Empty(await AuditOfAsync(_host, deal.Listing, deal.Negotiation, deal.Offer));
        await OkBodyAsync(RemoveAsync(session, deal.Listing, await AskAsync(session, deal.Listing)));
        Assert.NotNull((await ListingAsync(_host, deal.Listing)).DeletedAt);
    }
}
