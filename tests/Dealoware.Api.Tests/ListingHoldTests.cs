using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using Accepts = Dealoware.Api.Tests.WaitingAcceptSupport;
using DoorMoves = Dealoware.Api.Tests.DoorwayMoveSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-11 and T61-12 (E1.4, E1.6, task document 2.6, 3.2, 3.3): a doubtful listing on hold, through
/// the real routes: at its create, at an edit of an Active, a Paused and a Held one; what it means
/// for a search, a start and an accept, by hand, at the doorway and at the approval of a waiting
/// accept; and the operator's release. The races are in <see cref="ListingHoldRacePostgresTests"/>.
/// Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingHoldTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private static Ev Held(Guid listing) => new(EngineEvent.ListingHeld, null, null, listing, ListingHold.SourceFieldCheck, EngineEvent.ActorEngine);

    private static Ev Released(Guid listing) => new(EngineEvent.ListingReleased, null, null, listing, null, EngineEvent.ActorOperator);

    private readonly FieldCheckHost _host;

    public ListingHoldTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    private async Task<JsonElement> ReadListingAsync(HttpClient owner, Guid listing)
    {
        using var response = await owner.GetAsync($"/artifacts/{listing}");
        return await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> MoveAsync(HttpClient owner, Guid listing, string move)
        => owner.PostAsync($"/artifacts/{listing}/{move}", null);

    /// <summary>The owner's answer: this status, and <c>hold</c> as the open hold is, or null for no hold.</summary>
    private static void AssertAnswer(JsonElement answer, string status, ListingHold? hold)
    {
        Assert.Equal(status, answer.GetProperty("status").GetString());
        var shown = answer.GetProperty("hold");
        if (hold is null)
        {
            Assert.Equal(JsonValueKind.Null, shown.ValueKind);
            return;
        }

        // T23 (task document 3.4): and every doubt, here the field check's one, or none after an edit without a doubt.
        Assert.Equal(["source", "field", "reason", "since", "findings", "findingsLeftOut"], shown.EnumerateObject().Select(p => p.Name));
        Assert.Equal(0, shown.GetProperty("findingsLeftOut").GetInt32());
        Assert.Equal(
            hold.ReadFindings().Entries.Select(e => $$"""{"source":"field-check","field":"{{e.Field}}","reason":"not-sure","word":null}"""),
            shown.GetProperty("findings").EnumerateArray().Select(f => f.GetRawText()));
        Assert.Equal(
            ("field-check", hold.Field, "not-sure"),
            (shown.GetProperty("source").GetString(), shown.GetProperty("field").GetString(), shown.GetProperty("reason").GetString()));
        Assert.Equal(hold.HeldAt, shown.GetProperty("since").GetDateTimeOffset());
    }

    /// <summary>The listing's one hold, open, about this kind, with this reason code.</summary>
    private async Task<ListingHold> OpenHoldAsync(Guid listing, string kind, string reason = FieldCheckReasons.NotListed)
    {
        var hold = Assert.Single(await HoldsAsync(_host, listing));
        Assert.Equal((ListingHold.SourceFieldCheck, kind, reason), (hold.Source, hold.Field, hold.Reason));
        Assert.Null(hold.EndedAt);
        Assert.Null(hold.EndedBy);
        return hold;
    }

    // ---- T61-11: into Held ---------------------------------------------------------------------------

    [Fact]
    public async Task T61_11_ADoubtfulCreate_IsStoredHeld_NotFound_TakesNoStart_AndItsOwnerIsToldWhy()
    {
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold);
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        var word = "TESTheld" + Guid.NewGuid().ToString("N")[..12];

        var created = await CreateAsync(owner.Client, Body(word));
        var listing = created.GetProperty("id").GetGuid();
        var hold = await OpenHoldAsync(listing, FieldKinds.Description);

        AssertAnswer(created, "Held", hold);
        AssertAnswer(await ReadListingAsync(owner.Client, listing), "Held", hold);
        using (var list = await owner.Client.GetAsync("/artifacts"))
        {
            AssertAnswer(Assert.Single((await PlatformTestSupport.JsonOf(list, HttpStatusCode.OK)).EnumerateArray()), "Held", hold);
        }

        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing));

        // Not found by a search, and no start: as any listing that is not Active.
        Assert.Empty(await ListingSearchFilterCalls.FindAsync(buyer.Client, word, string.Empty));
        using (var start = await StartAsync(buyer.Client, listing))
            await NegotiationStartHelper.AssertErrorAsync(start, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);

        // Its owner can neither pause nor resume it out of the hold.
        foreach (var move in new[] { "pause", "resume" })
        {
            using var refused = await MoveAsync(owner.Client, listing, move);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }

        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, listing)).Status);

        // Released: found, and it takes a start.
        await ReleaseOkAsync(_host, listing);
        Assert.Equal([listing], await ListingSearchFilterCalls.FindAsync(buyer.Client, word, string.Empty));
        await StartIdAsync(buyer.Client, listing);
        AssertAnswer(await ReadListingAsync(owner.Client, listing), "Active", null);
    }

    [Fact]
    public async Task T61_11_ADoubtfulEditOfAnActiveListing_HoldsIt_TheRunningNegotiationGoesOn()
    {
        var deal = await OpenDealAsync(_host);
        var mark = await MarkAsync(_host);

        var answer = await HoldByEditAsync(_host, deal.Owner.Client, deal.Listing);

        var hold = await OpenHoldAsync(deal.Listing, FieldKinds.Location);
        AssertAnswer(answer, "Held", hold);
        AssertEvents(await EventsOfListingAsync(_host, deal.Listing, mark), Held(deal.Listing));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, deal.Offer)).Status);

        // Offers, counters, declines and a close go on as T13 built them.
        var counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m));
        await OkAsync(DeclineAsync(deal.Owner.Client, counter));
        await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 460m));
        await OkAsync(deal.Buyer.Client.PostAsync($"/negotiations/{deal.Negotiation}/close", null));
    }

    [Fact]
    public async Task T61_11_ADoubtfulEditOfAPausedListing_LeavesItPaused_ItsResumeMakesItHeldAtOnce()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await MoveOkAsync(owner.Client, listing, "pause");

        var edited = await HoldByEditAsync(_host, owner.Client, listing);
        var hold = await OpenHoldAsync(listing, FieldKinds.Location);
        AssertAnswer(edited, "Paused", hold);
        // T23 (task document 3.9): told when the hold opens, also on a listing that stays Paused; not again at the resume.
        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing));

        var before = (await ListingAsync(_host, listing)).Version;
        AssertAnswer(await MoveOkAsync(owner.Client, listing, "resume"), "Held", hold);
        var stored = await ListingAsync(_host, listing);
        Assert.Equal(ListingStatus.Held, stored.Status);
        Assert.True(stored.Version > before);
        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing));

        // The hold is the one the edit opened, and a listing without one resumes to Active.
        Assert.Equal(hold.Id, (await OpenHoldAsync(listing, FieldKinds.Location)).Id);
        await ReleaseOkAsync(_host, listing);
        await MoveOkAsync(owner.Client, listing, "pause");
        AssertAnswer(await MoveOkAsync(owner.Client, listing, "resume"), "Active", null);
    }

    [Fact]
    public async Task T61_11_AnEditOfAHeldListing_IsCheckedAsAnyOther_AndNeverEndsTheHold()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await HoldByEditAsync(_host, owner.Client, listing);
        var first = await OpenHoldAsync(listing, FieldKinds.Location);
        var version = (await ListingAsync(_host, listing)).Version;
        var mark = await MarkAsync(_host);

        // Refused text is refused.
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Refuse, "blue whale");
        using (var refused = await EditAsync(owner.Client, listing, Body("a blue whale"), Tag(version)))
            await AssertInvalidAsync(refused, "errors", "Entities[0]: Name cannot contain \"blue whale\".");

        // Text nobody doubts is stored, and the hold stays open with its start. T23 (task document 3.2)
        // changes what it names: the doubts about the old text are gone.
        var edited = await EditOkAsync(owner.Client, listing, Body("TEST renamed"), version);
        var kept = await OpenHoldAsync(listing, FieldKinds.Location);
        AssertAnswer(edited, "Held", kept);
        Assert.Equal((first.Id, first.HeldAt), (kept.Id, kept.HeldAt));
        Assert.Single(first.ReadFindings().Entries);
        Assert.Empty(kept.ReadFindings().Entries);

        // A new doubt is told by the same hold, which keeps its start.
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        await EditOkAsync(owner.Client, listing, Body("TEST renamed again"), version + 1);
        var renewed = await OpenHoldAsync(listing, FieldKinds.Subject);
        Assert.Equal((first.Id, first.HeldAt), (renewed.Id, renewed.HeldAt));
        Assert.True(renewed.UpdatedAt > first.UpdatedAt);

        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, listing)).Status);
        Assert.Empty(await EventsOfListingAsync(_host, listing, mark));
    }

    /// <summary>Refused wins over held: nothing is stored, so nothing is held.</summary>
    [Fact]
    public async Task T61_11_ARefusalAndADoubtInOneWrite_IsARefusal()
    {
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        await AddTermAsync(_host, FieldKinds.Description, FieldTermLists.Refuse, "listed");
        var owner = await RegisterAsync(_host, "owner");
        using (var refused = await PostJsonAsync(owner.Client, "/artifacts", Body()))
        {
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{(int)refused.StatusCode} {text}");
            Assert.DoesNotContain("Name", text, StringComparison.Ordinal);
        }

        Assert.Equal(0, await ReadAsync(_host, db => db.Artifacts.IgnoreQueryFilters().CountAsync(a => a.OwnerParticipantId == owner.Sub)));
    }

    /// <summary>
    /// A listing on hold takes no accept, so its reopen should find no hold; with one, seeded here,
    /// the listing becomes Held as at a resume.
    /// </summary>
    [Fact]
    public async Task T61_11_AReopenThatFindsAnOpenHold_MakesTheListingHeld()
    {
        var deal = await OpenDealAsync(_host);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        await SeedHoldAsync(deal.Listing);
        var hold = await OpenHoldAsync(deal.Listing, FieldKinds.Subject);
        var mark = await MarkAsync(_host);

        AssertAnswer(await MoveOkAsync(deal.Owner.Client, deal.Listing, "reopen"), "Held", hold);

        var events = await EventsOfListingAsync(_host, deal.Listing, mark);
        Assert.Equal(
            [EngineEvent.ListingReopened, EngineEvent.ListingHeld],
            events.Where(e => e.Type is EngineEvent.ListingReopened or EngineEvent.ListingHeld).Select(e => e.Type));
    }

    private Task SeedHoldAsync(Guid listing) => SeedOldHoldAsync(_host, listing);

    /// <summary>
    /// The release before T61 knows no holds: a Paused listing with an open one, resumed by it, comes
    /// back to this release Active, or Reserved or Completed after a deal made there. Its owner is told
    /// of the hold in each status, by the read and by the list, as the accept is refused for it, until
    /// the operator's release.
    /// </summary>
    [Fact]
    public async Task T61_11_AnOpenHold_OnAnActiveListing_IsToldToTheOwner_AndTheAcceptIsRefused()
    {
        var deal = await OpenDealAsync(_host);
        await SeedHoldAsync(deal.Listing);
        var hold = await OpenHoldAsync(deal.Listing, FieldKinds.Subject);

        await AssertToldAsync(deal.Owner.Client, deal.Listing, "Active", hold);
        using (var refused = await AcceptAsync(deal.Buyer.Client, deal.Offer))
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);

        await ReleaseOkAsync(_host, deal.Listing);
        await AssertToldAsync(deal.Owner.Client, deal.Listing, "Active", null);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
    }

    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T61_11_AnOpenHold_IsToldToTheOwner_InEveryStatus(ListingStatus status)
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_host, listing, status);
        await SeedHoldAsync(listing);
        await AssertToldAsync(owner.Client, listing, status.ToString(), await OpenHoldAsync(listing, FieldKinds.Subject));
    }

    /// <summary>The owner's read and his list, which has this listing only, both say so.</summary>
    private async Task AssertToldAsync(HttpClient owner, Guid listing, string status, ListingHold? hold)
    {
        AssertAnswer(await ReadListingAsync(owner, listing), status, hold);
        using var list = await owner.GetAsync("/artifacts");
        AssertAnswer(Assert.Single((await PlatformTestSupport.JsonOf(list, HttpStatusCode.OK)).EnumerateArray()), status, hold);
    }

    /// <summary>The listing's removal, by its owner and by the operator, ends its hold.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T61_11_ARemoval_EndsTheHold(bool byTheOperator)
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await HoldByEditAsync(_host, owner.Client, listing);

        if (byTheOperator)
        {
            var session = await AdminSessionAsync(_host);
            await AdminDeleteAsync(session, listing);
        }
        else
        {
            using var removed = await owner.Client.DeleteAsync($"/artifacts/{listing}");
            Assert.True(removed.IsSuccessStatusCode, $"{(int)removed.StatusCode}");
        }

        var ended = Assert.Single(await HoldsAsync(_host, listing));
        Assert.Equal(ListingHold.EndedByRemoval, ended.EndedBy);
        Assert.NotNull(ended.EndedAt);
    }

    /// <summary>The console's two-step delete of a listing: the intent's token, then the delete.</summary>
    private async Task AdminDeleteAsync(Guid session, Guid listing)
    {
        string token;
        using (var intent = await AdminSendAsync(_host, HttpMethod.Post, $"/admin/api/artifacts/{listing}/delete-intent", session))
            token = (await PlatformTestSupport.JsonOf(intent, HttpStatusCode.OK)).GetProperty("confirmToken").GetString()!;
        using var deleted = await AdminSendAsync(
            _host, HttpMethod.Delete, $"/admin/api/artifacts/{listing}", session,
            headers: new Dictionary<string, string> { [Dealoware.Api.Admin.AdminDeleteEndpoints.ConfirmTokenHeader] = token });
        Assert.True(deleted.IsSuccessStatusCode, $"{(int)deleted.StatusCode}");
    }

    // ---- T61-11 beside T24: the owner suspended, the listing reported ----------------------------------

    /// <summary>
    /// The operator suspends the owner of a listing on hold: the hold stays, and still refuses the
    /// other side's accept. The release works meanwhile: the accept goes through, and the listing is
    /// Active but not shown, and takes no start, as any listing of a suspended owner. After the
    /// reinstatement a search finds it, and its owner reads no hold.
    /// </summary>
    [Fact]
    public async Task T61_11_AHeldListingOfASuspendedOwner_StaysHeld_AndIsShownOnlyOnceReleasedAndReinstated()
    {
        var word = "TESTheldsuspended" + Guid.NewGuid().ToString("N")[..12];
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body(word, extra: "\"kind\": \"repeatable\""));
        var side = await NegotiationDealHelper.SideAsync(owner, buyer, listing);
        await HoldByEditAsync(_host, owner.Client, listing, repeatable: true, name: word);

        await SuspensionTestSupport.SuspendAsync(_host, owner.Sub);
        await SuspensionTestSupport.AssertSuspendedAsync(owner.Client.GetAsync($"/artifacts/{listing}"));
        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, listing)).Status);
        var hold = await OpenHoldAsync(listing, FieldKinds.Location);
        using (var refused = await AcceptAsync(buyer.Client, side.Offer))
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);

        // Lifted and set again: neither touches the hold, which the owner reads in between.
        await SuspensionTestSupport.ReinstateAsync(_host, owner.Sub);
        AssertAnswer(await ReadListingAsync(owner.Client, listing), "Held", hold);
        Assert.Empty(await ListingSearchFilterCalls.FindAsync(buyer.Client, word, string.Empty));
        await SuspensionTestSupport.SuspendAsync(_host, owner.Sub);

        await ReleaseOkAsync(_host, listing);
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_host, listing)).Status);
        Assert.Empty(await ListingSearchFilterCalls.FindAsync(buyer.Client, word, string.Empty));
        var other = await RegisterAsync(_host, "other");
        using (var start = await StartAsync(other.Client, listing))
            await NegotiationStartHelper.AssertErrorAsync(start, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));

        await SuspensionTestSupport.ReinstateAsync(_host, owner.Sub);
        Assert.Equal([listing], await ListingSearchFilterCalls.FindAsync(buyer.Client, word, string.Empty));
        AssertAnswer(await ReadListingAsync(owner.Client, listing), "Active", null);
    }

    /// <summary>
    /// A listing on hold can be reported, and the queue shows its status. A dismissal and a suspension
    /// from its report leave the hold as it is; a release makes a removal prepared before it stale; the
    /// removal from the queue ends the hold, as its owner's own does.
    /// </summary>
    [Theory]
    [InlineData(false, "Held")]
    [InlineData(true, "Paused")]
    public async Task T61_11_AReportedListingOnHold_KeepsItsHold_UntilARemovalFromTheQueueEndsIt(bool paused, string status)
    {
        var owner = await RegisterAsync(_host, "owner");
        var reporter = await RegisterAsync(_host, "reporter");
        var listing = await CreateIdAsync(owner.Client);
        if (paused)
            await OkAsync(MoveAsync(owner.Client, listing, "pause"));
        await HoldByEditAsync(_host, owner.Client, listing);
        var session = await AdminSessionAsync(_host);

        var dismissed = await ReportTestSupport.MadeAsync(ReportTestSupport.ReportListingAsync(reporter.Client, listing));
        var (shown, _) = await ReportTestSupport.OpenAsync(_host, session, dismissed);
        Assert.Equal(status, shown.GetProperty("target").GetProperty("state").GetString());
        await ReportTestSupport.OkBodyAsync(ReportTestSupport.DismissAsync(_host, session, dismissed));
        await OpenHoldAsync(listing, FieldKinds.Location);

        var suspended = await ReportTestSupport.MadeAsync(ReportTestSupport.ReportListingAsync(reporter.Client, listing));
        await ReportTestSupport.OkBodyAsync(ReportTestSupport.SuspendFromAsync(_host, session, suspended, owner.Sub));
        await OpenHoldAsync(listing, FieldKinds.Location);
        await SuspensionTestSupport.ReinstateAsync(_host, owner.Sub);

        // A release between the removal's two steps: what the operator was shown no longer holds.
        var removed = await ReportTestSupport.MadeAsync(ReportTestSupport.ReportListingAsync(reporter.Client, listing));
        var intent = await ReportTestSupport.IntentAsync(_host, session, removed);
        await ReleaseOkAsync(_host, listing);
        await ReportTestSupport.AssertStatusAsync(ReportTestSupport.RemoveFromAsync(_host, session, removed, intent), HttpStatusCode.Conflict);
        Assert.Null((await ListingAsync(_host, listing)).DeletedAt);

        await HoldByEditAsync(_host, owner.Client, listing);
        Assert.Equal([ListingHold.EndedByOperator, null], (await HoldsAsync(_host, listing)).Select(h => h.EndedBy));
        await ReportTestSupport.RemovedFromAsync(_host, session, removed);

        var holds = await HoldsAsync(_host, listing);
        Assert.Equal([ListingHold.EndedByOperator, ListingHold.EndedByRemoval], holds.Select(h => h.EndedBy));
        Assert.All(holds, h => Assert.NotNull(h.EndedAt));
        // The owner reads why it was removed, and nothing of a hold; there is nothing left to release.
        using (var gone = await owner.Client.GetAsync($"/artifacts/{listing}"))
        {
            var text = await gone.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            Assert.Equal(SuspensionTestSupport.Body("This listing was removed by the operator.", ReportTestSupport.WhyRemoved), text);
        }

        using var release = await ReleaseAsync(_host, session, listing, "\"7-0123456789abcdef\"");
        Assert.Equal(HttpStatusCode.NotFound, release.StatusCode);
    }

    // ---- T61-11: no accept while a hold is open -------------------------------------------------------

    /// <summary>
    /// On a single and on a repeatable listing, Held and Paused with an open hold: the accept by hand,
    /// at the doorway, and the approval of an accept that waited since before the hold, are each the
    /// same 409, with nothing changed; after the release the same offer is accepted.
    /// </summary>
    [Theory]
    [InlineData(false, false, "hand")]
    [InlineData(false, false, "doorway")]
    [InlineData(false, false, "approval")]
    [InlineData(false, true, "hand")]
    [InlineData(false, true, "doorway")]
    [InlineData(false, true, "approval")]
    [InlineData(true, false, "hand")]
    [InlineData(true, false, "doorway")]
    [InlineData(true, false, "approval")]
    [InlineData(true, true, "hand")]
    [InlineData(true, true, "doorway")]
    [InlineData(true, true, "approval")]
    public async Task T61_11_NoAccept_WhileAHoldIsOpen_AndAcceptedAfterTheRelease(bool repeatable, bool paused, string by)
    {
        await Accepts.SetEveryAcceptWaitsAsync(_host, on: by == "approval");
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client, repeatable ? RepeatableBody() : Body());
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await DoorMoves.CopyAsync(buyer, negotiation, Accepts.FreeOriginal);
        var offer = await Accepts.OfferByHandAsync(owner, negotiation, 100m);
        var waiting = by == "approval" ? await DoorMoves.WaitsOkAsync(buyer.Assistant, offer) : Guid.Empty;

        if (paused)
            await MoveOkAsync(owner.Client, listing, "pause");
        await HoldByEditAsync(_host, owner.Client, listing, repeatable);
        Assert.Equal(paused ? ListingStatus.Paused : ListingStatus.Held, (await ListingAsync(_host, listing)).Status);
        var before = await NegotiationDealHelper.SnapshotAsync(_host, listing);

        for (var i = 0; i < 2; i++)
        {
            switch (by)
            {
                case "hand":
                    using (var refused = await AcceptAsync(buyer.Client, offer))
                        await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);
                    break;
                case "doorway":
                    await DoorMoves.AssertMoveRefusedAsync(Accepts.AcceptAsync(buyer, offer), HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);
                    break;
                default:
                    using (var refused = await Accepts.ApproveAsync(buyer.Client, waiting))
                        await Accepts.AssertConflictAsync(refused, OfferEndpoints.ListingOnHold);
                    break;
            }
        }

        Assert.Equal(before, await NegotiationDealHelper.SnapshotAsync(_host, listing));
        Assert.Equal(by == "approval" ? 1 : 0, (await Accepts.RowsOfOfferAsync(_host, offer)).Count);

        await ReleaseOkAsync(_host, listing);
        Assert.Equal(paused ? ListingStatus.Paused : ListingStatus.Active, (await ListingAsync(_host, listing)).Status);
        switch (by)
        {
            case "hand":
                await OkAsync(AcceptAsync(buyer.Client, offer));
                break;
            case "doorway":
                using (var accepted = await Accepts.AcceptAsync(buyer, offer))
                    await Accepts.AcceptedAsync(accepted);
                break;
            default:
                await OkAsync(Accepts.ApproveAsync(buyer.Client, waiting));
                break;
        }

        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_host, offer)).Status);
    }

    /// <summary>
    /// At the doorway an accept that would wait for its owner is refused too while the listing is on
    /// hold: no owner is asked to approve what the engine would then refuse.
    /// </summary>
    [Fact]
    public async Task T61_11_ADoorwayAcceptThatWouldWait_IsRefused_WhileAHoldIsOpen()
    {
        await Accepts.SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await Accepts.OfferToBuyerAsync(_host);
        await HoldByEditAsync(_host, deal.Owner.Client, deal.Listing);
        var mark = await MarkAsync(_host);

        await DoorMoves.AssertMoveRefusedAsync(Accepts.AcceptAsync(deal.Buyer, offer), HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);
        Assert.Empty(await Accepts.RowsOfOfferAsync(_host, offer));
        Assert.Empty(await EventsOfListingAsync(_host, deal.Listing, mark));

        await ReleaseOkAsync(_host, deal.Listing);
        await DoorMoves.WaitsOkAsync(deal.Buyer.Assistant, offer);
    }

    /// <summary>
    /// The open hold decides, not the status: a listing Held with no hold row, which no route makes,
    /// answers T13's built refusal for a single one.
    /// </summary>
    [Fact]
    public async Task T61_11_HeldWithoutAHoldRow_KeepsTheBuiltRefusal()
    {
        var deal = await OpenDealAsync(_host);
        await SetStatusAsync(_host, deal.Listing, ListingStatus.Held);
        using var refused = await AcceptAsync(deal.Buyer.Client, deal.Offer);
        await NegotiationDealHelper.AssertRefusedAsync(refused, NegotiationDealHelper.CannotReserve);
        Assert.Equal(JsonValueKind.Null, (await ReadListingAsync(deal.Owner.Client, deal.Listing)).GetProperty("hold").ValueKind);
    }

    /// <summary>A hold that lands after the accept made its checks and before its first write is seen: the hold is read after the claim.</summary>
    [Fact]
    public async Task T61_11_AHoldThatLandsBeforeTheAcceptsClaim_IsSeen_409_NothingAccepted()
    {
        var deal = await OpenDealAsync(_host);
        var landed = 0;
        await using var host = WithAcceptHooks(_host, beforeFirstWrite: async () =>
        {
            landed++;
            await HoldByEditAsync(_host, deal.Owner.Client, deal.Listing);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        using (var refused = await AcceptAsync(buyer, deal.Offer))
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);

        Assert.Equal(1, landed);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, deal.Offer)).Status);
        Assert.Equal(0, await AcceptGrantCountAsync(_host, deal.Offer));
        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, deal.Listing)).Status);
    }

    /// <summary>
    /// The operator's release lands after the owner's resume read the listing: the resume's claim finds
    /// another version, 409 with nothing changed, and sent again it makes the listing Active. Never a
    /// Held listing whose hold is gone.
    /// </summary>
    [Fact]
    public async Task T61_12_AReleaseThatLandsBeforeTheResumesClaim_TheResume409_ThenActive()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await MoveOkAsync(owner.Client, listing, "pause");
        await HoldByEditAsync(_host, owner.Client, listing);
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(
            _host, NegotiationDealHelper.PostEndingWith("/resume"), beforeWrite: () => ReleaseOkAsync(_host, listing));
        using var resuming = ClientOf(host, owner);

        using (var resume = await MoveAsync(resuming, listing, "resume"))
            await AssertEngineWriteConflictAsync(resume);
        Assert.Equal(ListingStatus.Paused, (await ListingAsync(_host, listing)).Status);

        AssertAnswer(await MoveOkAsync(owner.Client, listing, "resume"), "Active", null);
        // T23 (task document 3.9): the hold told its owner when it opened on the Paused listing, and so does its release.
        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing), Released(listing));
    }

    // ---- T61-12: the operator's release ---------------------------------------------------------------

    /// <summary>
    /// A Held listing becomes Active, with its hold or without a row; a Paused or Reserved one with an
    /// open hold keeps its status and loses the hold. Each moves the version and the time, ends the
    /// hold by the operator and writes one audit row; the event is sent when the status moves. The holds
    /// here are as the release before T23 left them, of which a Paused listing's owner was not told.
    /// </summary>
    [Theory]
    [InlineData("Held", true, "Active")]
    [InlineData("Held", false, "Active")]
    [InlineData("Paused", true, "Paused")]
    [InlineData("Reserved", true, "Reserved")]
    public async Task T61_12_ARelease_EndsTheHold_AndMovesTheVersion_EachTime(string status, bool withHold, string after)
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_host, listing, Enum.Parse<ListingStatus>(status));
        if (withHold)
            await SeedHoldAsync(listing);
        var before = await ListingAsync(_host, listing);
        var session = await AdminSessionAsync(_host);

        using (var response = await ReleaseAsync(_host, session, listing))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        }

        var stored = await ListingAsync(_host, listing);
        Assert.Equal((after, before.Version + 1), (stored.Status.ToString(), stored.Version));
        Assert.NotEqual(before.UpdatedAt, stored.UpdatedAt);
        Assert.All(await HoldsAsync(_host, listing), h => Assert.Equal((ListingHold.EndedByOperator, stored.UpdatedAt), (h.EndedBy, h.EndedAt)));
        Assert.Equal(withHold ? 1 : 0, (await HoldsAsync(_host, listing)).Count);
        AssertAnswer(await ReadListingAsync(owner.Client, listing), after, null);
        AssertEvents(await EventsOfListingAsync(_host, listing), status == "Held" ? [Released(listing)] : []);

        var audit = Assert.Single(await AuditAsync(listing));
        Assert.Equal((AdminAuditActions.EntityEdit, "Artifact"), (audit.Action, audit.EntityType));
        AssertHoldSnapshot(audit.BeforeSnapshot, before.Version, status, withHold);
        AssertHoldSnapshot(audit.AfterSnapshot, stored.Version, after, false);

        // Neither Held nor on hold any more: 409, and nothing written.
        using (var again = await ReleaseAsync(_host, session, listing))
        {
            var text = await again.Content.ReadAsStringAsync();
            Assert.True(again.StatusCode == HttpStatusCode.Conflict, $"{(int)again.StatusCode} {text}");
            Assert.Equal("This listing is not on hold.", JsonDocument.Parse(text).RootElement.GetProperty("message").GetString());
        }

        Assert.Equal(before.Version + 1, (await ListingAsync(_host, listing)).Version);
        Assert.Single(await AuditAsync(listing));
    }

    private Task<List<AdminAuditEntry>> AuditAsync(Guid listing)
        => ReadAsync(_host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == listing).ToListAsync());

    /// <summary>The class ListingHold's field: the status and the hold's source, field and code; the version, as in every edit's row; and no text of the listing.</summary>
    private static void AssertHoldSnapshot(string? snapshot, uint version, string status, bool withHold)
    {
        Assert.NotNull(snapshot);
        var root = JsonDocument.Parse(snapshot).RootElement;
        Assert.Equal(["ListingHold", "EntityVersion"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(version, root.GetProperty("EntityVersion").GetUInt32());
        var value = root.GetProperty("ListingHold");
        // T23e: every finding too, each as its kind of field with its reason code (of a listed word, the entry's ID).
        Assert.Equal(["status", "source", "field", "reason", "findings", "leftOut"], value.EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            new[] { status, withHold ? "field-check" : null, withHold ? "subject" : null, withHold ? "not-listed" : null },
            value.EnumerateObject().Take(4).Select(p => p.Value.GetString()));
        Assert.Equal(withHold ? "[\"subject:not-listed\"]" : "null", value.GetProperty("findings").GetRawText());
        Assert.Equal(withHold ? "0" : "null", value.GetProperty("leftOut").GetRawText());
    }

    /// <summary>A stale token, and a listing that is not there or was removed.</summary>
    [Fact]
    public async Task T61_12_AStaleToken_409_AndNoListing_404_NothingWritten()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var session = await AdminSessionAsync(_host);
        var stale = await AdminETagAsync(_host, session, listing);
        await HoldByEditAsync(_host, owner.Client, listing);

        using (var response = await ReleaseAsync(_host, session, listing, stale))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await OpenHoldAsync(listing, FieldKinds.Location);
        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, listing)).Status);

        using (var none = await ReleaseAsync(_host, session, Guid.NewGuid(), stale))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        var current = await AdminETagAsync(_host, session, listing);
        await SetRemovedAsync(_host, listing);
        using (var removed = await ReleaseAsync(_host, session, listing, current))
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        Assert.Empty(await AuditAsync(listing));
    }

    /// <summary>After a release a later doubt opens a new hold; the ended one stays as it was.</summary>
    [Fact]
    public async Task T61_12_ADoubtAfterARelease_OpensANewHold()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await HoldByEditAsync(_host, owner.Client, listing);
        await ReleaseOkAsync(_host, listing);
        await HoldByEditAsync(_host, owner.Client, listing);

        var holds = await HoldsAsync(_host, listing);
        Assert.Equal([ListingHold.EndedByOperator, null], holds.Select(h => h.EndedBy));
        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing), Released(listing), Held(listing));
    }
}
