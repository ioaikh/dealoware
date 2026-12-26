using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Reports;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-20, T24-22 and T24-23 (E8.1, E6.3, task document 3.7): <c>POST /reports</c>. A signed-in person,
/// or their pass, reports a listing or a participant; every answer; the limit of open reports; and that
/// nothing outside the console says that a report exists. Runs on both databases; in CI's PostgreSQL
/// list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class ReportTests : IClassFixture<SuspensionDealTests.Host>
{
    private readonly PlatformTestHost _host;

    public ReportTests(SuspensionDealTests.Host host)
    {
        _host = host.Engine;
    }

    private static async Task<string> TextAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return text;
    }

    /// <summary>The 400 of a body: its <c>errors</c>, all of them and in order.</summary>
    private static async Task AssertFaultsAsync(Task<HttpResponseMessage> sending, params string[] faults)
    {
        var text = await TextAsync(sending, HttpStatusCode.BadRequest);
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors").GetProperty("errors");
        Assert.Equal(faults, errors.EnumerateArray().Select(e => e.GetString()));
    }

    // ---- T24-20: every answer -------------------------------------------------------------------

    [Fact]
    public async Task T24_20_AReport_OfAListing_AndOfAParticipant_Is201_StoredAsSent_AndSaysOnlyItsIdStatusAndTime()
    {
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        const string text = "Drei Bilder «kopiert» 🚲\nzweite <b>Zeile</b> & \"Ende\"";
        var from = DateTimeOffset.UtcNow.AddSeconds(-1);

        foreach (var (kind, sending) in new[]
                 {
                     (Report.KindListing, ReportListingAsync(reporter.Client, listing, "  " + text + "\n ")),
                     (Report.KindParticipant, ReportPersonAsync(reporter.Client, owner.Sub, "  " + text + "\n ")),
                 })
        {
            using var response = await sending;
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            // There is no route that reads it, so no address of it.
            Assert.Null(response.Headers.Location);
            var answer = await JsonAsync(response);
            Assert.Equal(["id", "status", "createdAt"], answer.EnumerateObject().Select(p => p.Name));
            Assert.Equal("open", answer.GetProperty("status").GetString());

            var stored = await ReportAsync(_host, answer.GetProperty("id").GetGuid());
            Assert.Equal(
                (reporter.Sub, kind, kind == Report.KindListing ? listing.ToString("D") : owner.Sub, kind == Report.KindListing ? owner.Sub : null),
                (stored.ReporterSub, stored.SubjectKind, stored.SubjectId, stored.SubjectOwnerSub));
            // Trimmed, its line break kept, and nothing in it changed.
            Assert.Equal((text, Report.Open, null, 0u), (stored.Reason, stored.Status, stored.DecidedAt, stored.Version));
            Assert.Equal(answer.GetProperty("createdAt").GetDateTimeOffset(), stored.CreatedAt);
            Assert.InRange(stored.CreatedAt, from, DateTimeOffset.UtcNow.AddSeconds(1));
        }

        Assert.Equal(2, (await ReportsOfAsync(_host, reporter.Sub)).Count);
    }

    [Fact]
    public async Task T24_20_ARepeat_Is200_WithTheSameBody_AndStoresNothing_UntilTheReportIsDecided()
    {
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var another = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);

        foreach (var send in new Func<ListingParty, string, Task<HttpResponseMessage>>[]
                 {
                     (who, why) => ReportListingAsync(who.Client, listing, why),
                     (who, why) => ReportPersonAsync(who.Client, owner.Sub, why),
                 })
        {
            var before = (await ReportsOfAsync(_host, reporter.Sub)).Count;
            var first = await TextAsync(send(reporter, "First words"), HttpStatusCode.Created);
            // Byte for byte, whatever the second one says; the first one's words stay.
            Assert.Equal(first, await TextAsync(send(reporter, "Second words"), HttpStatusCode.OK));
            var id = JsonDocument.Parse(first).RootElement.GetProperty("id").GetGuid();
            Assert.Equal("First words", (await ReportAsync(_host, id)).Reason);
            Assert.Equal(before + 1, (await ReportsOfAsync(_host, reporter.Sub)).Count);

            // Another person's report of the same target is one of its own, and says nothing of the first.
            Assert.NotEqual(id, await MadeAsync(send(another, "Their words")));

            // Once the operator has decided it, the same person may report again.
            await ReadAsync(_host, db => db.Reports.Where(r => r.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, Report.Dismissed)
                .SetProperty(r => r.DecidedAt, DateTimeOffset.UtcNow)));
            Assert.NotEqual(id, await MadeAsync(send(reporter, "Again")));
        }
    }

    [Fact]
    public async Task T24_20_YourOwnListing_AndYourself_Are400_AnUnknownOrRemovedTarget404_AndNothingIsStored()
    {
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var gone = await PlatformPartyAsync(_host);
        var own = await CreateIdAsync(reporter.Client);
        var removed = await CreateIdAsync(owner.Client);
        await RemoveOkAsync(owner.Client, removed);
        var ownRemoved = await CreateIdAsync(reporter.Client);
        await RemoveOkAsync(reporter.Client, ownRemoved);
        await ReadAsync(_host, db => db.Participants.Where(p => p.Sub == gone.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));

        await AssertFaultsAsync(ReportListingAsync(reporter.Client, own), ReportEndpoints.OwnListing);
        await AssertFaultsAsync(ReportPersonAsync(reporter.Client, reporter.Sub), ReportEndpoints.Yourself);
        foreach (var sending in new[]
                 {
                     ReportListingAsync(reporter.Client, Guid.NewGuid()),
                     ReportListingAsync(reporter.Client, removed),
                     ReportListingAsync(reporter.Client, ownRemoved),
                     ReportPersonAsync(reporter.Client, $"participant:{Guid.NewGuid()}"),
                     ReportPersonAsync(reporter.Client, "not a participant's ID"),
                     ReportPersonAsync(reporter.Client, gone.Sub),
                 })
            Assert.Equal(string.Empty, await TextAsync(sending, HttpStatusCode.NotFound));

        Assert.Empty(await ReportsOfAsync(_host, reporter.Sub));
    }

    /// <summary>A target that is not shown now can still be reported: a paused listing, a suspended owner's, and the suspended person.</summary>
    [Fact]
    public async Task T24_20_APausedListing_ASuspendedOwnersListing_AndASuspendedPerson_CanBeReported()
    {
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var paused = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, paused);
        await MadeAsync(ReportListingAsync(reporter.Client, paused));

        var active = await CreateIdAsync(owner.Client);
        await SuspensionTestSupport.SuspendAsync(_host, owner.Sub);
        await MadeAsync(ReportListingAsync(reporter.Client, active));
        await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub));
        Assert.Equal(3, (await ReportsOfAsync(_host, reporter.Sub)).Count);
    }

    [Fact]
    public async Task T24_20_EachFaultOfTheBody_IsNamed_AllTogether_AndNothingIsStored()
    {
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        const string id = "a3a0b0a2-55a5-4bb9-8f51-0b1c8f1f2a11";

        foreach (var (body, faults) in new (string, string[])[]
                 {
                     ("{}", [ReportEndpoints.OneTarget, ReportEndpoints.ReasonRequired]),
                     ("""{"reason":"Why"}""", [ReportEndpoints.OneTarget]),
                     ("""{"listingId":null,"participantId":null,"reason":"Why"}""", [ReportEndpoints.OneTarget]),
                     ($$"""{"listingId":"{{listing}}","participantId":"{{owner.Sub}}","reason":"Why"}""", [ReportEndpoints.OneTarget]),
                     ("""{"listingId":"bike","reason":"Why"}""", [ReportEndpoints.ListingIdFault]),
                     ("""{"listingId":"","reason":"Why"}""", [ReportEndpoints.ListingIdFault]),
                     ("""{"participantId":"  ","reason":"Why"}""", [ReportEndpoints.ParticipantIdBlank]),
                     ("""{"participantId":"participant:\u0000","reason":"Why"}""", [Dealoware.Domain.StoredText.NulFault("participantId")]),
                     ($$"""{"listingId":"{{listing}}"}""", [ReportEndpoints.ReasonRequired]),
                     ($$"""{"listingId":"{{listing}}","reason":" \r\n\t "}""", [ReportEndpoints.ReasonRequired]),
                     ($$"""{"listingId":"{{listing}}","reason":"{{new string('r', 1001)}}"}""", [ReportEndpoints.ReasonTooLong]),
                     ($$"""{"listingId":"{{listing}}","reason":"a\u0000b"}""", [Dealoware.Domain.StoredText.NulFault("reason")]),
                     ($$"""{"participantId":"{{reporter.Sub}}"}""", [ReportEndpoints.Yourself, ReportEndpoints.ReasonRequired]),
                     // A body's fault before the target: an unknown listing is not told.
                     ($$"""{"listingId":"{{id}}"}""", [ReportEndpoints.ReasonRequired]),
                 })
            await AssertFaultsAsync(PostJsonAsync(reporter.Client, "/reports", body), faults);

        // Not a body of this route at all.
        foreach (var body in new[] { string.Empty, "null", "[]", "\"text\"", """{"listingId":5,"reason":"Why"}""", $$"""{"listingId":"{{listing}}","reason":["Why"]}""" })
            await AssertStatusAsync(PostJsonAsync(reporter.Client, "/reports", body), HttpStatusCode.BadRequest);
        Assert.Empty(await ReportsOfAsync(_host, reporter.Sub));

        // 1,000 characters after the trim are taken.
        await MadeAsync(ReportListingAsync(reporter.Client, listing, " " + new string('r', 1000) + "\n"));

        // And nobody signed in: 401, whatever the body.
        using var nobody = _host.ClientFrom();
        await AssertStatusAsync(PostJsonAsync(nobody, "/reports", "{}"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task T24_20_TheHundredAndFirstOpenReport_Is409_ARepeatStillAnswers_AndADecisionMakesRoom()
    {
        var owner = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var last = await CreateIdAsync(owner.Client);
        var next = await CreateIdAsync(owner.Client);
        var now = DateTimeOffset.UtcNow.AddHours(-1);
        var decided = Enumerable.Range(0, 5).Select(_ => Report.OfListing(reporter.Sub, Guid.NewGuid(), owner.Sub, "Decided", now)).ToList();
        Assert.All(decided, d => Assert.True(d.Decide(Report.Dismissed, now)));
        await StoreAsync(_host, decided.Concat(Enumerable.Range(0, 99).Select(_ => Report.OfListing(reporter.Sub, Guid.NewGuid(), owner.Sub, "Open", now))));

        var hundredth = await TextAsync(ReportListingAsync(reporter.Client, last), HttpStatusCode.Created);
        Assert.Equal(
            """{"error":"You have 100 reports waiting to be looked at."}""",
            await TextAsync(ReportListingAsync(reporter.Client, next), HttpStatusCode.Conflict));
        await AssertStatusAsync(ReportPersonAsync(reporter.Client, owner.Sub), HttpStatusCode.Conflict);
        Assert.Equal(100, (await ReportsOfAsync(_host, reporter.Sub)).Count(r => r.Status == Report.Open));

        // The refusals of a target come first, and a repeat is answered.
        await AssertStatusAsync(ReportListingAsync(reporter.Client, Guid.NewGuid()), HttpStatusCode.NotFound);
        Assert.Equal(hundredth, await TextAsync(ReportListingAsync(reporter.Client, last), HttpStatusCode.OK));

        // The limit is the person's own, and only the open ones count.
        var another = await PlatformPartyAsync(_host);
        await MadeAsync(ReportListingAsync(another.Client, next));
        var id = JsonDocument.Parse(hundredth).RootElement.GetProperty("id").GetGuid();
        await ReadAsync(_host, db => db.Reports.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, Report.Dismissed)));
        await MadeAsync(ReportListingAsync(reporter.Client, next));
    }

    // ---- T24-22: nobody but the operator learns of it -------------------------------------------

    [Fact]
    public async Task T24_22_NothingTheReportedPersonOrAnyoneElseReads_SaysThatAReportExists_AndNoEventIsMade()
    {
        var owner = await PlatformPartyAsync(_host);
        var buyer = await PlatformPartyAsync(_host);
        var reporter = await PlatformPartyAsync(_host);
        var word = "w" + TestIds.Letters(12).ToLowerInvariant();
        var listing = await CreateIdAsync(owner.Client, ListingTestHarness.Body($"{word} bike"));
        var side = await SideAsync(owner, buyer, listing);

        async Task<string[]> ReadsAsync()
        {
            var reads = new List<string>();
            foreach (var path in new[] { "/profile", $"/artifacts/{listing}", "/artifacts", $"/negotiations/{side.Negotiation}", "/negotiations", $"/offers/{side.Offer}", "/blocks" })
                reads.Add($"{path}: {await ReadTextAsync(owner.Client, path)}");
            foreach (var client in new[] { buyer.Client, reporter.Client })
                foreach (var path in new[] { $"/search/artifacts?q={word}", $"/negotiations/{side.Negotiation}", $"/artifacts/{listing}", "/profile" })
                    reads.Add($"{path}: {await ReadTextAsync(client, path)}");
            return [.. reads];
        }

        var before = await ReadsAsync();
        Assert.Contains(before, r => r.StartsWith("/search/artifacts", StringComparison.Ordinal) && r.Contains(listing.ToString(), StringComparison.Ordinal));
        var mark = await MarkAsync(_host);
        var deliveries = await ReadAsync(_host, db => db.EventDeliveries.CountAsync());
        _host.LogCollector.Clear();
        var made = new List<Guid>
        {
            await MadeAsync(ReportListingAsync(reporter.Client, listing)),
            await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub)),
            await MadeAsync(ReportPersonAsync(reporter.Client, buyer.Sub)),
        };
        // Of the engine's own words, one line each, and none names who reported or whom.
        var lines = _host.LogCollector.Lines;
        Assert.Equal(3, lines.Count(l => l.StartsWith(ReportEndpoints.LogCategory + "|", StringComparison.Ordinal)));
        foreach (var hidden in new[] { WhyReported, reporter.Sub, owner.Sub, buyer.Sub })
            Assert.DoesNotContain(lines, l => l.Contains(hidden, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(before, await ReadsAsync());
        Assert.Equal(mark, await MarkAsync(_host));
        Assert.Equal(deliveries, await ReadAsync(_host, db => db.EventDeliveries.CountAsync()));

        // No route reads a report, not even for the person who made it.
        foreach (var client in new[] { reporter.Client, owner.Client })
        {
            await AssertStatusAsync(client.GetAsync("/reports"), HttpStatusCode.MethodNotAllowed);
            await AssertStatusAsync(client.GetAsync($"/reports/{made[0]}"), HttpStatusCode.NotFound);
            using var admin = await client.GetAsync($"/admin/api/reports/{made[0]}");
            Assert.True(admin.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound, $"{(int)admin.StatusCode}");
        }

        // The operator's decision tells nobody either.
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        foreach (var id in made)
            await OkBodyAsync(DismissAsync(_host, session, id));
        Assert.Equal(before, await ReadsAsync());
        Assert.Equal(mark, await MarkAsync(_host));
    }

    private static async Task<string> ReadTextAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
    }

    // ---- T24-23: who may ------------------------------------------------------------------------

    [Fact]
    public async Task T24_23_AnAssistantKey_Is403_AtReportsAndBlocks_AndStoresNothing_WhileAPassMayUseThem()
    {
        var person = await PlatformPartyAsync(_host);
        var other = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(other.Client);
        var bot = await CreateBotAsync(_host, person.Sub, scope: "assistant");
        using var assistant = KeyClient(_host, bot.ApiKey);

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Post, "/reports", new { listingId = listing, reason = WhyReported }),
                     (HttpMethod.Post, "/reports", new { participantId = other.Sub, reason = WhyReported }),
                     (HttpMethod.Post, "/blocks", new { participantId = other.Sub }),
                     (HttpMethod.Get, "/blocks", null),
                     (HttpMethod.Delete, $"/blocks/{other.Sub}", null),
                 })
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            await AssertStatusAsync(assistant.SendAsync(request), HttpStatusCode.Forbidden);
        }

        Assert.Empty(await ReportsOfAsync(_host, person.Sub));
        Assert.Empty(await ReadAsync(_host, db => db.ParticipantBlocks.Where(b => b.OwnerSub == person.Sub).ToListAsync()));

        // The pass is the person themselves, at every one of the four routes.
        var pass = await IssuePassAsync(_host, person.Sub, NewSession());
        await MadeAsync(WithPassAsync(_host, pass, HttpMethod.Post, "/reports", new { listingId = listing, reason = WhyReported }));
        Assert.Equal(person.Sub, Assert.Single(await ReportsOfAsync(_host, person.Sub)).ReporterSub);
        await AssertStatusAsync(WithPassAsync(_host, pass, HttpMethod.Post, "/blocks", new { participantId = other.Sub }), HttpStatusCode.Created);
        using (var list = await WithPassAsync(_host, pass, HttpMethod.Get, "/blocks"))
            Assert.Equal(other.Sub, Assert.Single((await JsonAsync(list)).EnumerateArray()).GetProperty("participantId").GetString());
        await AssertStatusAsync(WithPassAsync(_host, pass, HttpMethod.Delete, $"/blocks/{other.Sub}"), HttpStatusCode.NoContent);
        Assert.NotNull((await ReadAsync(_host, db => db.ParticipantBlocks.AsNoTracking().SingleAsync(b => b.OwnerSub == person.Sub))).RemovedAt);
    }
}
