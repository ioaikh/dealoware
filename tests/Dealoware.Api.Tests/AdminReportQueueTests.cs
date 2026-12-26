using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Reports;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-24 to T24-26 (A3, A4, task document 3.8): the operator's queue of reports: what it shows and in
/// which order, a dismissal, and a suspension from a report, with every report each of them settles,
/// their audit rows, and every refusal, which writes nothing. Runs on both databases; in CI's
/// PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class AdminReportQueueTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static Task<Guid> IdOfAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());

    private static string[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToArray();

    // ---- T24-24: the queue ------------------------------------------------------------------------

    [Fact]
    public async Task T24_24_TheQueue_OpenOnly_OldestFirst_WithPagesAndTheFilter()
    {
        await using var host = new PlatformTestHost();
        await EmptyQueueAsync(host);
        var session = await ListingTestHarness.AdminSessionAsync(host);
        Assert.Equal(0, (await QueueAsync(host, session)).GetProperty("total").GetInt32());

        // Stored in another order than their times; two at the same instant come by their IDs.
        var open = new List<Report>();
        foreach (var minute in new[] { 5, 1, 3, 3, 2 })
            open.Add(Report.OfListing("participant:reporter", Guid.NewGuid(), "participant:owner", $"Open {minute}", Start.AddMinutes(minute)));
        Report Decided(int minute, string outcome)
        {
            var report = Report.OfListing("participant:reporter", Guid.NewGuid(), "participant:owner", $"Decided {minute}", Start.AddMinutes(minute));
            Assert.True(report.Decide(outcome, Start.AddHours(1)));
            return report;
        }

        var (dismissed, removed, suspended) = (Decided(0, Report.Dismissed), Decided(4, Report.Removed), Decided(-5, Report.Suspended));
        await StoreAsync(host, [.. open, dismissed, removed, suspended]);
        var order = open.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id.ToString("D"), StringComparer.Ordinal).Select(r => r.Id.ToString("D")).ToArray();

        // The default is the open ones.
        foreach (var query in new[] { "", "?status=", "?status=open", "?status=OPEN" })
        {
            var page = await QueueAsync(host, session, query);
            Assert.Equal((5, 5), (page.GetProperty("total").GetInt32(), page.GetProperty("items").GetArrayLength()));
            Assert.Equal(order, Ids(page));
        }

        // Page by page: the same order, none twice, none missing.
        var paged = new List<string>();
        for (var offset = 0; offset < 6; offset += 2)
        {
            var page = await QueueAsync(host, session, $"?limit=2&offset={offset}");
            Assert.Equal((5, offset, 2), (page.GetProperty("total").GetInt32(), page.GetProperty("offset").GetInt32(), page.GetProperty("limit").GetInt32()));
            paged.AddRange(Ids(page));
        }

        Assert.Equal(order, paged);

        // Each state, and several: the open ones first, then by time.
        Assert.Equal([dismissed.Id.ToString("D")], Ids(await QueueAsync(host, session, "?status=dismissed")));
        Assert.Equal([removed.Id.ToString("D")], Ids(await QueueAsync(host, session, "?status=removed")));
        Assert.Equal([suspended.Id.ToString("D")], Ids(await QueueAsync(host, session, "?status=suspended")));
        Assert.Equal(
            [.. order, suspended.Id.ToString("D"), dismissed.Id.ToString("D"), removed.Id.ToString("D")],
            Ids(await QueueAsync(host, session, "?status=dismissed,removed,suspended,open")));

        foreach (var query in new[] { "?status=closed", "?status=open,closed", "?limit=-1", "?limit=x", "?offset=-1" })
            await AssertStatusAsync(AdminSendAsync(host, HttpMethod.Get, AdminReportEndpoints.BasePath + query, session), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task T24_24_AnItem_HasTheTarget_ItsOwner_ItsStateNow_TheReporter_AndTheTargetsOpenReports()
    {
        await using var host = new PlatformTestHost();
        await EmptyQueueAsync(host);
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await PlatformPartyAsync(host);
        var (first, second) = (await PlatformPartyAsync(host), await PlatformPartyAsync(host));
        var listing = await CreateIdAsync(owner.Client, ListingTestHarness.Body("A \"red\" <b>bike</b> 🚲"));
        var ofListing = await MadeAsync(ReportListingAsync(first.Client, listing, "First line\n<script>alert(1)</script>"));
        await MadeAsync(ReportListingAsync(second.Client, listing));
        var ofOwner = await MadeAsync(ReportPersonAsync(first.Client, owner.Sub, "The person"));
        var (ownerId, firstId) = (await IdOfAsync(host, owner.Sub), await IdOfAsync(host, first.Sub));

        JsonElement Item(JsonElement page, Guid id) => page.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        void AssertPerson(JsonElement person, Guid id, string sub, string state)
        {
            Assert.Equal(["id", "participantId", "name", "state"], person.EnumerateObject().Select(p => p.Name));
            Assert.Equal((id, sub, "Seller", state), (person.GetProperty("id").GetGuid(), person.GetProperty("participantId").GetString(), person.GetProperty("name").GetString(), person.GetProperty("state").GetString()));
        }

        var page = await QueueAsync(host, session);
        var item = Item(page, ofListing);
        Assert.Equal(
            ["id", "kind", "status", "createdAt", "decidedAt", "target", "owner", "reason", "reporter", "openReports"],
            item.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("listing", "open"), (item.GetProperty("kind").GetString(), item.GetProperty("status").GetString()));
        Assert.Equal((await ReportAsync(host, ofListing)).CreatedAt, item.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("decidedAt").ValueKind);
        var target = item.GetProperty("target");
        Assert.Equal((listing, "A \"red\" <b>bike</b> 🚲", "Active"), (target.GetProperty("id").GetGuid(), target.GetProperty("name").GetString(), target.GetProperty("state").GetString()));
        AssertPerson(item.GetProperty("owner"), ownerId, owner.Sub, "Active");
        AssertPerson(item.GetProperty("reporter"), firstId, first.Sub, "Active");
        Assert.Equal("First line\n<script>alert(1)</script>", item.GetProperty("reason").GetString());
        // Two people reported the listing, one its owner: each target counted for itself.
        Assert.Equal(2, item.GetProperty("openReports").GetInt32());

        var person = Item(page, ofOwner);
        Assert.Equal(
            ["id", "kind", "status", "createdAt", "decidedAt", "target", "reason", "reporter", "openReports"],
            person.EnumerateObject().Select(p => p.Name));
        Assert.Equal("participant", person.GetProperty("kind").GetString());
        AssertPerson(person.GetProperty("target"), ownerId, owner.Sub, "Active");
        Assert.Equal(1, person.GetProperty("openReports").GetInt32());

        // One report: the same, with its version, and its token in ETag.
        var (detail, etag) = await OpenAsync(host, session, ofListing);
        Assert.Equal(0, detail.GetProperty("version").GetInt32());
        Assert.Equal(
            item.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText()),
            detail.EnumerateObject().Where(p => p.Name != "version").ToDictionary(p => p.Name, p => p.Value.GetRawText()));
        Assert.StartsWith("\"0-", etag, StringComparison.Ordinal);
        await AssertStatusAsync(AdminSendAsync(host, HttpMethod.Get, PathOf(Guid.NewGuid()), session), HttpStatusCode.NotFound);

        // The states are those of now. The listing changes hands: both owners.
        await PauseOkAsync(owner.Client, listing);
        await SuspendAsync(host, owner.Sub);
        await ReadAsync(host, db => db.Participants.Where(p => p.Sub == first.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));
        var later = Item(await QueueAsync(host, session), ofListing);
        Assert.Equal("Paused", later.GetProperty("target").GetProperty("state").GetString());
        AssertPerson(later.GetProperty("owner"), ownerId, owner.Sub, "Suspended");
        AssertPerson(later.GetProperty("reporter"), firstId, first.Sub, "Removed");
        Assert.False(later.TryGetProperty("ownerAtReport", out _));

        await ReinstateAsync(host, owner.Sub);
        using (var moved = await OwnerMoveAsync(host, listing, second.Sub, session))
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var given = Item(await QueueAsync(host, session), ofListing);
        AssertPerson(given.GetProperty("owner"), await IdOfAsync(host, second.Sub), second.Sub, "Active");
        AssertPerson(given.GetProperty("ownerAtReport"), ownerId, owner.Sub, "Active");

        await RemoveOkAsync(second.Client, listing);
        Assert.Equal("Removed", Item(await QueueAsync(host, session), ofListing).GetProperty("target").GetProperty("state").GetString());
    }

    // ---- T24-25: dismiss ----------------------------------------------------------------------------

    [Fact]
    public async Task T24_25_ADismissal_SettlesOnlyItsOwnReport_WithOneAuditRow_AndASecondOneIs409()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var reports = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            var reporter = await PlatformPartyAsync(host);
            reports.Add(await MadeAsync(ReportListingAsync(reporter.Client, listing)));
            reports.Add(await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub)));
        }

        var before = await SnapshotAsync(host, listing);
        var mark = await EventTestSupport.MarkAsync(host);
        var (_, etag) = await OpenAsync(host, session, reports[0]);

        // Without the token, with one that is none, and with an address that carries something: refused.
        await AssertStatusAsync(ActAsync(host, session, reports[0], "dismiss", null, etag: null), HttpStatusCode.PreconditionRequired);
        await AssertStatusAsync(ActAsync(host, session, reports[0], "dismiss", null, "0-abc"), HttpStatusCode.BadRequest);
        await AssertStatusAsync(ActAsync(host, session, reports[0], "dismiss?reason=x", null, etag), HttpStatusCode.BadRequest);
        await AssertConflictAsync(ActAsync(host, session, reports[0], "dismiss", null, "\"0-0000000000000000\""), AdminReportCopy.Changed);
        await AssertStatusAsync(ActAsync(host, session, Guid.NewGuid(), "dismiss", null, etag), HttpStatusCode.NotFound);
        Assert.Empty(await AuditOfAsync(host, [.. reports]));

        using (var response = await ActAsync(host, session, reports[0], "dismiss", null, etag))
        {
            var answer = await JsonAsync(response);
            Assert.Equal((HttpStatusCode.OK, "dismissed", 1), (response.StatusCode, answer.GetProperty("status").GetString(), answer.GetProperty("version").GetInt32()));
            Assert.Equal((await ReportAsync(host, reports[0])).DecidedAt, answer.GetProperty("decidedAt").GetDateTimeOffset());
            // Three were open about these two targets; the listing has one left.
            Assert.Equal(1, answer.GetProperty("openReports").GetInt32());
            Assert.NotEqual(etag, Assert.Single(response.Headers.GetValues("ETag")));
        }

        await AssertSettledRowAsync(host, Assert.Single(await AuditOfAsync(host, [.. reports])), reports[0], Report.Dismissed, correlationId: null);
        foreach (var other in reports.Skip(1))
            Assert.Equal(Report.Open, await ReportStatusAsync(host, other));

        // Decided: every action on it is refused, with the token it has now.
        var now = (await OpenAsync(host, session, reports[0])).ETag;
        await AssertConflictAsync(ActAsync(host, session, reports[0], "dismiss", null, now), AdminReportCopy.Decided);
        await AssertConflictAsync(ActAsync(host, session, reports[0], "dismiss", null, etag), AdminReportCopy.Decided);
        await AssertConflictAsync(ActAsync(host, session, reports[0], "suspend", new { reason = "Why", participantId = owner.Sub }, now), AdminReportCopy.Decided);
        await AssertConflictAsync(ActAsync(host, session, reports[0], "removal-intent", null, now), AdminReportCopy.Decided);
        await AssertConflictAsync(ActAsync(host, session, reports[0], "remove", new { reason = "Why" }, now, new string('0', 64)), AdminReportCopy.Decided);
        Assert.Single(await AuditOfAsync(host, [.. reports, listing, await IdOfAsync(host, owner.Sub)]));

        // Nothing else moved, and nobody was told.
        Assert.Equal(before, await SnapshotAsync(host, listing));
        Assert.Equal(mark, await EventTestSupport.MarkAsync(host));
        Assert.True((await RowAsync(host, owner.Sub)).IsActive);
    }

    // ---- T24-26: suspend from a report ------------------------------------------------------------------

    /// <summary>
    /// The owner of two listings, and reports by two people: about the owner, about each listing, and one
    /// about the owner that is decided already. Their IDs.
    /// </summary>
    private sealed record Scene(
        ListingParty Owner, Guid OwnerId, Guid Listing, Guid Other, List<Guid> OfOwner, List<Guid> OfListing, List<Guid> OfOther, Guid Decided)
    {
        public Guid[] Reports => [.. OfOwner, .. OfListing, .. OfOther, Decided];
    }

    private static async Task<Scene> SceneAsync(PlatformTestHost host, Guid session)
    {
        var owner = await PlatformPartyAsync(host);
        var (listing, other) = (await CreateIdAsync(owner.Client), await CreateIdAsync(owner.Client));
        var (ofOwner, ofListing, ofOther) = (new List<Guid>(), new List<Guid>(), new List<Guid>());
        Guid decided = default;
        for (var i = 0; i < 2; i++)
        {
            var reporter = await PlatformPartyAsync(host);
            if (i == 0)
            {
                decided = await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub));
                await OkBodyAsync(DismissAsync(host, session, decided));
            }

            ofOwner.Add(await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub)));
            ofListing.Add(await MadeAsync(ReportListingAsync(reporter.Client, listing)));
            ofOther.Add(await MadeAsync(ReportListingAsync(reporter.Client, other)));
        }

        return new Scene(owner, await IdOfAsync(host, owner.Sub), listing, other, ofOwner, ofListing, ofOther, decided);
    }

    /// <summary>
    /// The suspension as the edit page makes it (4.1), and the reports it settled: one audit row for the
    /// participant with the reason, one for each report, all with one correlation ID; the others open.
    /// </summary>
    private static async Task AssertSuspendedWithAsync(PlatformTestHost host, Scene s, string reason, IReadOnlyCollection<Guid> settled)
    {
        var row = await RowAsync(host, s.Owner.Sub);
        Assert.Equal((false, reason, 1u), (row.IsActive, row.SuspensionReason, row.Version));
        Assert.NotNull(row.SuspendedAt);
        // At once, though this copy kept their check.
        await AssertSuspendedAsync(s.Owner.Client.GetAsync("/profile"), reason);
        Assert.Single(await EventsAsync(host, s.Owner.Sub));

        var audit = await AuditOfAsync(host, [s.OwnerId, s.Listing, s.Other, .. s.Reports.Where(r => r != s.Decided)]);
        Assert.Equal(1 + settled.Count, audit.Count);
        var correlation = Assert.Single(audit.Select(a => a.CorrelationId).Distinct());
        Assert.NotNull(correlation);
        var person = Assert.Single(audit, a => a.EntityId == s.OwnerId);
        Assert.Equal((AdminAuditActions.EntityEdit, "Participant", TestCoreOwner.Email), (person.Action, person.EntityType, person.ActorEmail));
        Assert.Equal(["EntityVersion", "ParticipantActive", "ParticipantSuspensionReason"], FieldsOf(person.AfterSnapshot));
        Assert.Equal(("true", null, "0"), (ValueOf(person.BeforeSnapshot, "ParticipantActive"), ValueOf(person.BeforeSnapshot, "ParticipantSuspensionReason"), ValueOf(person.BeforeSnapshot, "EntityVersion")));
        Assert.Equal(("false", reason, "1"), (ValueOf(person.AfterSnapshot, "ParticipantActive"), ValueOf(person.AfterSnapshot, "ParticipantSuspensionReason"), ValueOf(person.AfterSnapshot, "EntityVersion")));
        foreach (var report in settled)
            await AssertSettledRowAsync(host, Assert.Single(audit, a => a.EntityId == report), report, Report.Suspended, correlation);

        foreach (var report in s.Reports.Except(settled).Where(r => r != s.Decided))
            Assert.Equal(Report.Open, await ReportStatusAsync(host, report));
        // Decided before: as it was.
        Assert.Equal((Report.Dismissed, 1u), ((await ReportAsync(host, s.Decided)).Status, (await ReportAsync(host, s.Decided)).Version));
        // The listings stay, with their status.
        foreach (var listing in new[] { s.Listing, s.Other })
        {
            var stored = await ListingAsync(host, listing);
            Assert.Equal((ListingStatus.Active, null, null), (stored.StoredStatus, stored.DeletedAt, stored.RemovalReason));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T24_26_ASuspension_FromAParticipantsReport_AndFromAListings_HasTheEditsEffects_AndSettlesItsReports(bool fromListing)
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var s = await SceneAsync(host, session);
        // Their check is kept on this copy.
        await AssertStatusAsync(s.Owner.Client.GetAsync("/profile"), HttpStatusCode.OK);
        var report = fromListing ? s.OfListing[1] : s.OfOwner[1];

        using (var response = await SuspendFromAsync(host, session, report, s.Owner.Sub, "  " + OddReason + "\n"))
        {
            var answer = await JsonAsync(response);
            Assert.Equal((HttpStatusCode.OK, "suspended"), (response.StatusCode, answer.GetProperty("status").GetString()));
            Assert.Equal("Suspended", answer.GetProperty(fromListing ? "owner" : "target").GetProperty("state").GetString());
            Assert.Equal(0, answer.GetProperty("openReports").GetInt32());
            Assert.NotEmpty(Assert.Single(response.Headers.GetValues("ETag")));
        }

        await AssertSuspendedWithAsync(host, s, OddReason, fromListing ? [.. s.OfOwner, .. s.OfListing] : s.OfOwner);

        // A report left open can still be acted on: the listing removed, though not its owner suspended again.
        var open = fromListing ? s.OfOther[0] : s.OfListing[0];
        await AssertConflictAsync(SuspendFromAsync(host, session, open, s.Owner.Sub), AdminReportCopy.ParticipantSuspended);
        Assert.Equal("removed", (await RemovedFromAsync(host, session, open)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task T24_26_ASuspensionOnTheEditPage_SettlesTheReportsAboutThePerson_AndLeavesThoseAboutTheirListings()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var s = await SceneAsync(host, session);

        await ConsoleAsync(host, s.OwnerId, active: false, OddReason, session);

        await AssertSuspendedWithAsync(host, s, OddReason, s.OfOwner);

        // A reinstatement settles nothing: one row, with no correlation ID.
        var later = await PlatformPartyAsync(host);
        var after = await MadeAsync(ReportPersonAsync(later.Client, s.Owner.Sub));
        var rows = (await AuditAsync(host, s.OwnerId)).Select(a => a.Id).ToHashSet();
        await ConsoleAsync(host, s.OwnerId, active: true, "Looked into, in order.", session);
        Assert.Null(Assert.Single(await AuditAsync(host, s.OwnerId), a => !rows.Contains(a.Id)).CorrelationId);
        Assert.Equal(Report.Open, await ReportStatusAsync(host, after));
    }

    [Fact]
    public async Task T24_26_EachFaultOfTheBody_AndEachTargetWithNothingToDo_IsRefused_AndNothingIsWritten()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var s = await SceneAsync(host, session);
        var report = s.OfOwner[0];
        var etag = (await OpenAsync(host, session, report)).ETag;

        async Task AssertReasonAsync(object body, string message)
        {
            using var response = await ActAsync(host, session, report, "suspend", body, etag);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
            var only = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject());
            Assert.Equal(("reason", message), (only.Name, only.Value.GetString()));
        }

        foreach (var none in new[] { null, string.Empty, " \r\n\t " })
            await AssertReasonAsync(new { reason = none, participantId = s.Owner.Sub }, AdminEditCopy.ReasonRequired);
        await AssertReasonAsync(new { participantId = s.Owner.Sub }, AdminEditCopy.ReasonRequired);
        await AssertReasonAsync(new { reason = new string('r', 501), participantId = s.Owner.Sub }, AdminEditCopy.ReasonTooLong);
        await AssertReasonAsync(new { reason = "a\0b", participantId = s.Owner.Sub }, AdminEditCopy.ReasonHasNul);
        // Not a body of this route: no person named, another member, a member twice, another kind.
        foreach (var body in new[]
                 {
                     string.Empty, "[]", "{", """{"reason":"Why"}""", """{"reason":"Why","participantId":""}""",
                     $$"""{"reason":"Why","participantId":"{{s.Owner.Sub}}","isActive":false}""",
                     $$"""{"reason":"Why","reason":"Why","participantId":"{{s.Owner.Sub}}"}""",
                     $$"""{"reason":5,"participantId":"{{s.Owner.Sub}}"}""",
                 })
            await AssertStatusAsync(ActAsync(host, session, report, "suspend", body, etag), HttpStatusCode.BadRequest);
        await AssertStatusAsync(ActAsync(host, session, report, "suspend", new { reason = "Why", participantId = s.Owner.Sub }, etag: null), HttpStatusCode.PreconditionRequired);
        // Another person than the one the report is about, though the token is right.
        var stranger = await PlatformPartyAsync(host);
        await AssertConflictAsync(ActAsync(host, session, report, "suspend", new { reason = "Why", participantId = stranger.Sub }, etag), AdminReportCopy.Changed);

        // A person who is removed: nothing left to do but dismiss.
        await ReadAsync(host, db => db.Participants.Where(p => p.Id == s.OwnerId).ExecuteUpdateAsync(x => x.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));
        foreach (var gone in new[] { report, s.OfListing[0] })
            await AssertConflictAsync(SuspendFromAsync(host, session, gone, s.Owner.Sub), AdminReportCopy.ParticipantRemoved);

        Assert.True((await RowAsync(host, s.Owner.Sub)).IsActive);
        Assert.Empty(await AuditOfAsync(host, [s.OwnerId, .. s.Reports.Where(r => r != s.Decided)]));
        await OkBodyAsync(DismissAsync(host, session, report));
    }

    /// <summary>The listing changed hands before the queue was read: the operator is shown the owner now, and only they can be suspended.</summary>
    [Fact]
    public async Task T24_26_TheOwnerChangedBeforeTheRead_TheOneAtTheReportIsRefused_TheOneNowIsSuspended()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var s = await SceneAsync(host, session);
        var heir = await PlatformPartyAsync(host);
        using (var moved = await OwnerMoveAsync(host, s.Listing, heir.Sub, session))
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        await AssertConflictAsync(SuspendFromAsync(host, session, s.OfListing[0], s.Owner.Sub), AdminReportCopy.Changed);
        Assert.True((await RowAsync(host, s.Owner.Sub)).IsActive);
        Assert.True((await RowAsync(host, heir.Sub)).IsActive);
        Assert.Empty(await AuditOfAsync(host, s.OfListing[0], s.OfListing[1]));

        await OkBodyAsync(SuspendFromAsync(host, session, s.OfListing[0], heir.Sub));
        Assert.True((await RowAsync(host, s.Owner.Sub)).IsActive);
        Assert.False((await RowAsync(host, heir.Sub)).IsActive);
        foreach (var report in s.OfListing)
            Assert.Equal(Report.Suspended, await ReportStatusAsync(host, report));
        foreach (var report in s.OfOwner)
            Assert.Equal(Report.Open, await ReportStatusAsync(host, report));
    }

    /// <summary>
    /// Each thing the edit token covers, changed by another request: after the operator's read, and
    /// after the action's own checks, before its transaction. Both ways 409, and nothing written.
    /// </summary>
    [Theory]
    [InlineData("owner", false)]
    [InlineData("owner", true)]
    [InlineData("listing", false)]
    [InlineData("listing", true)]
    [InlineData("person", false)]
    [InlineData("person", true)]
    [InlineData("suspended", false)]
    [InlineData("suspended", true)]
    [InlineData("removed", false)]
    [InlineData("removed", true)]
    [InlineData("report", false)]
    [InlineData("report", true)]
    public async Task T24_26_AChangeBetweenTheReadAndTheAction_Is409_AndNothingIsWritten(string what, bool afterTheChecks)
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var s = await SceneAsync(host, session);
        var report = s.OfListing[0];
        var heir = await PlatformPartyAsync(host);
        async Task ChangeAsync()
        {
            switch (what)
            {
                case "owner":
                    using (var moved = await OwnerMoveAsync(host, s.Listing, heir.Sub, session))
                        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
                    break;
                case "listing":
                    await PauseOkAsync(s.Owner.Client, s.Listing);
                    break;
                case "person":
                    using (var edited = await PatchAsync(host, session, s.OwnerId, new { listingLimitOverride = 7 }, await ETagAsync(host, session, s.OwnerId)))
                        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
                    break;
                case "suspended":
                    await ConsoleAsync(host, s.OwnerId, active: false, "By another tab", session);
                    break;
                case "removed":
                    await RemoveOkAsync(s.Owner.Client, s.Listing);
                    break;
                default:
                    await OkBodyAsync(DismissAsync(host, session, report));
                    break;
            }
        }

        var etag = (await OpenAsync(host, session, report)).ETag;
        var actions = new (string Action, object? Body)[] { ("suspend", new { reason = "From the report", participantId = s.Owner.Sub }), ("dismiss", null) };
        if (afterTheChecks)
        {
            await using var hooked = WithAdminBeforeWrite(host, ChangeAsync);
            await AssertConflictAsync(ActAsync(hooked, session, report, actions[0].Action, actions[0].Body, etag), AdminReportCopy.Changed);
        }
        else
        {
            await ChangeAsync();
            foreach (var (action, body) in actions)
                await AssertConflictAsync(ActAsync(host, session, report, action, body, etag), what == "report" ? AdminReportCopy.Decided : AdminReportCopy.Changed);
        }

        // Only the other request's change is there.
        var owner = await RowAsync(host, s.Owner.Sub);
        Assert.Equal((what != "suspended", what == "suspended" ? "By another tab" : null), (owner.IsActive, owner.SuspensionReason));
        Assert.Equal(what == "report" ? Report.Dismissed : Report.Open, await ReportStatusAsync(host, report));
        Assert.Equal(Report.Open, await ReportStatusAsync(host, s.OfListing[1]));
        Assert.DoesNotContain(await AuditOfAsync(host, [s.OwnerId, .. s.Reports]), a => a.AfterSnapshot!.Contains("From the report", StringComparison.Ordinal));
        Assert.Equal(what == "report" ? 1 : 0, (await AuditOfAsync(host, [.. s.OfListing])).Count);
    }
}
