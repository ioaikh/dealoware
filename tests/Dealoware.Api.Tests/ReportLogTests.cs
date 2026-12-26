using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using Dealoware.Api.Endpoints;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-32 (task document 3.10), the logs of reports and blocks: one Information line for a report made,
/// a report decided, a block made and a block lifted, with IDs and the outcome; and no line of any
/// category with a report's text, the operator's reason, an email, or a sub of anyone in it, over every
/// path that reads or writes them.
/// </summary>
[Collection("WebAppTests")]
public sealed class ReportLogTests
{
    private const string Made = ReportEndpoints.LogCategory + "|Information|";
    private const string Decided = "Dealoware.Infrastructure.Admin.ReportSettlement|Information|";
    private const string Suspended = "Dealoware.Infrastructure.Admin.ParticipantSuspension|Information|";
    private const string Blocks = BlockEndpoints.LogCategory + "|Information|";

    [Fact]
    public async Task T24_32_EachReport_EachDecision_AndEachBlock_LogOneLine_AndNoLineHoldsAReasonOrAPerson()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var emails = new List<string>();
        var parties = new List<ListingParty>();
        for (var i = 0; i < 4; i++)
        {
            emails.Add(NewEmail());
            parties.Add(await PlatformPartyAsync(host, emails[i]));
        }

        var (owner, buyer, reporter, second) = (parties[0], parties[1], parties[2], parties[3]);
        var (listing, kept) = (await CreateIdAsync(owner.Client), await CreateIdAsync(owner.Client));
        await SideAsync(owner, buyer, listing);
        var ownerId = await ReadAsync(host, db => Task.FromResult(db.Participants.Single(p => p.Sub == owner.Sub).Id));
        const string report = "REPORTED-BECAUSE-ß of «three» copies";
        const string removal = "REMOVED-BECAUSE-ß of a «copy»";
        const string suspension = "SUSPENDED-BECAUSE-ß of «copies»";
        host.LogCollector.Clear();

        // Made: a listing's, a person's. A repeat and every refusal log no line of their own.
        var ofListing = await MadeAsync(ReportListingAsync(reporter.Client, listing, report));
        var twin = await MadeAsync(ReportListingAsync(second.Client, listing, report));
        var ofKept = await MadeAsync(ReportListingAsync(reporter.Client, kept, report));
        var ofOwner = await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub, report));
        await AssertStatusAsync(ReportListingAsync(reporter.Client, listing, report), HttpStatusCode.OK);
        await AssertStatusAsync(ReportListingAsync(owner.Client, listing, report), HttpStatusCode.BadRequest);
        await AssertStatusAsync(ReportListingAsync(reporter.Client, Guid.NewGuid(), report), HttpStatusCode.NotFound);
        Assert.Equal(
            [$"{Made}Report {ofListing} of a listing made||", $"{Made}Report {twin} of a listing made||", $"{Made}Report {ofKept} of a listing made||", $"{Made}Report {ofOwner} of a participant made||"],
            Lines(host, ReportEndpoints.LogCategory));

        // Read, and decided each way; a refused action logs none.
        await QueueAsync(host, session, "?status=open,dismissed,removed,suspended");
        await AssertStatusAsync(ActAsync(host, session, ofListing, "dismiss", null, "\"0-0000000000000000\""), HttpStatusCode.Conflict);
        await OkBodyAsync(DismissAsync(host, session, ofKept));
        await RemovedFromAsync(host, session, ofListing, removal);
        await OkBodyAsync(SuspendFromAsync(host, session, ofOwner, owner.Sub, suspension));
        var decided = Lines(host, "Dealoware.Infrastructure.Admin.ReportSettlement");
        Assert.Equal($"{Decided}Report {ofKept} decided by the operator: dismissed||", decided[0]);
        Assert.Equal(
            new[] { $"{Decided}Report {ofListing} decided by the operator: removed||", $"{Decided}Report {twin} decided by the operator: removed||" }.Order(),
            decided.Skip(1).Take(2).Order());
        Assert.Equal([$"{Decided}Report {ofOwner} decided by the operator: suspended||"], decided.Skip(3));
        Assert.Equal([$"{Suspended}Participant {ownerId} suspended by the operator||"], Lines(host, "Dealoware.Infrastructure.Admin.ParticipantSuspension"));

        // The blocks.
        using (var made = await reporter.Client.PostAsJsonAsync("/blocks", new { participantId = second.Sub }))
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        using (var again = await reporter.Client.PostAsJsonAsync("/blocks", new { participantId = second.Sub }))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await AssertStatusAsync(reporter.Client.GetAsync("/blocks"), HttpStatusCode.OK);
        var block = await ReadAsync(host, db => Task.FromResult(db.ParticipantBlocks.Single().Id));
        Assert.Equal([$"{Blocks}Block {block} made||"], Lines(host, BlockEndpoints.LogCategory));

        // Every path so far, and those that read a stored text back.
        foreach (var path in new[] { PathOf(ofListing), PathOf(ofOwner), "/admin/audit", $"/admin/participants/{ownerId}" })
            await AssertStatusAsync(AdminSendAsync(host, HttpMethod.Get, path, session), HttpStatusCode.OK);
        var lines = host.LogCollector.Lines;
        Assert.True(lines.Count > 20, $"{lines.Count} lines were captured");
        foreach (var hidden in new[] { report, removal, suspension, "BECAUSE", JavaScriptEncoder.Default.Encode(report) }.Concat(emails).Concat(parties.Select(p => p.Sub)))
            Assert.DoesNotContain(lines, l => l.Contains(hidden, StringComparison.OrdinalIgnoreCase));

        // Lifted: the person is in the address, so only the engine's own line is looked at.
        for (var i = 0; i < 2; i++)
            await AssertStatusAsync(reporter.Client.DeleteAsync($"/blocks/{second.Sub}"), HttpStatusCode.NoContent);
        Assert.Equal([$"{Blocks}Block {block} made||", $"{Blocks}Block {block} lifted||"], Lines(host, BlockEndpoints.LogCategory));
    }

    private static List<string> Lines(PlatformTestHost host, string category)
        => host.LogCollector.Lines.Where(l => l.StartsWith(category + "|", StringComparison.Ordinal)).ToList();
}
