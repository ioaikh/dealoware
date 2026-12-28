using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Prohibited;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.ProhibitedTestSupport;
using Accepts = Dealoware.Api.Tests.WaitingAcceptSupport;
using DoorMoves = Dealoware.Api.Tests.DoorwayMoveSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-20 to T23-25, T23-29, T23-32, T23-36, T23-41, T23-42, T23-44, T23-45 and T23-61 (E1.6, task
/// document 3.2, 3.7 to 3.9), as far as they need no photo of a real check: the prohibited list on a
/// listing's create and edit and on the operator's edit, through the real routes; every doubt on the
/// one hold, a photo's by the call the photo worker makes; what a release covers; and the two events,
/// also on a listing that stays Paused. Runs on SQLite, and in the PostgreSQL CI job, which runs this
/// class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingProhibitedListTests : IClassFixture<ProhibitedListHost>, IAsyncLifetime
{
    private const string Block = ProhibitedOutcome.Block;
    private const string Hold = ProhibitedOutcome.Hold;

    private readonly ProhibitedListHost _host;

    public ListingProhibitedListTests(ProhibitedListHost host)
    {
        _host = host;
    }

    public async Task InitializeAsync()
    {
        await FieldCheckTestSupport.ResetAsync(_host);
        await ProhibitedTestSupport.ResetAsync(_host);
    }

    public Task DisposeAsync() => InitializeAsync();

    private static Ev Held(Guid listing, string source = ListingHold.SourceProhibitedList)
        => new(EngineEvent.ListingHeld, null, null, listing, source, EngineEvent.ActorEngine);

    private static Ev Released(Guid listing) => new(EngineEvent.ListingReleased, null, null, listing, null, EngineEvent.ActorOperator);

    /// <summary>A listing with a text in every free-text field, the one at <paramref name="path"/> being <paramref name="text"/>.</summary>
    private static string Listing(string? path = null, string text = "", decimal amount = 450.25m, string name = "Road bike")
    {
        string At(string field, string usual) => field == path ? text : usual;
        return JsonSerializer.Serialize(new
        {
            entities = new[]
            {
                new
                {
                    name = At("name", name),
                    description = At("description", "A steel frame, 56 cm"),
                    properties = new[] { new { name = At("property.name", "color"), type = At("property.type", "string"), value = At("property.value", "green") } },
                    facts = new[] { "Serviced in May", At("fact", "Two new tires") }
                }
            },
            intent = At("intent", "sell"),
            values = new[] { new { amount, currency = At("currency", "USD") } },
            locations = new[] { At("location", "near the river") },
            location = new { city = At("city", "Austin"), state = "TX", zip = "78701" }
        });
    }

    /// <summary>The owner's edit at the version the listing has now.</summary>
    private async Task<JsonElement> EditNowAsync(HttpClient owner, Guid listing, string json)
        => await EditOkAsync(owner, listing, json, (await ListingAsync(_host, listing)).Version);

    private Task<int> ListingsOfAsync(string sub)
        => ReadAsync(_host, db => db.Artifacts.IgnoreQueryFilters().CountAsync(a => a.OwnerParticipantId == sub));

    private async Task<ListingHold> OnlyHoldAsync(Guid listing) => Assert.Single(await HoldsAsync(_host, listing));

    // ---- T23-20, T23-22: a block, in every field ---------------------------------------------------------

    /// <summary>Every checked field with the name an error gives it, and its kind.</summary>
    public static TheoryData<string, string, string> Fields => new()
    {
        { "name", "Entities[0]: Name", FieldKinds.Subject },
        { "description", "Entities[0]: Description", FieldKinds.Description },
        { "property.name", "Entities[0].Properties[0]: Name", FieldKinds.Property },
        { "property.type", "Entities[0].Properties[0]: Type", FieldKinds.Property },
        { "property.value", "Entities[0].Properties[0]: Value", FieldKinds.Property },
        { "fact", "Entities[0].Facts[1]", FieldKinds.Description },
        { "intent", "Intent", FieldKinds.Intent },
        { "currency", "Values[0]: Currency", FieldKinds.Value },
        { "location", "Location[0]", FieldKinds.Location },
        { "city", "Location city", FieldKinds.Location },
    };

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task T23_22_EveryFreeText_IsChecked_ABlockNamesTheFieldAndTheWord_AHoldTheKind(string path, string field, string kind)
    {
        var owner = await RegisterAsync(_host, "owner");
        using (var refused = await PostJsonAsync(owner.Client, "/artifacts", Listing(path, "pure cocaine")))
            await AssertInvalidAsync(refused, "errors", $"{field} cannot contain \"cocaine\" (Controlled substances).");
        Assert.Equal(0, await ListingsOfAsync(owner.Sub));

        var held = await CreateAsync(owner.Client, Listing(path, "two rifles"));
        Assert.Equal(("Held", true), StateOf(held));
        Assert.Equal([WordLine(kind, "rifle")], FindingsOf(held));
    }

    [Fact]
    public async Task T23_20_ABlockAtAnEdit_ChangesNothing_TheOffersUntouched_AndNoOutsideCallIsMade()
    {
        var services = new FakeServices();
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        using var client = ClientOf(copy, owner);

        using (var refused = await PostJsonAsync(client, "/artifacts", Listing("name", "Heroin")))
            await AssertInvalidAsync(refused, "errors", "Entities[0]: Name cannot contain \"heroin\" (Controlled substances).");
        Assert.Empty(services.Sent);

        // A listing that passes is asked about, as before.
        var listing = await CreateIdAsync(client, Listing());
        Assert.Single(services.Sent);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 400m));
        var rows = await ContentRowIdsAsync(_host, listing);

        using (var refused = await EditAsync(client, listing, Listing("fact", "with crystal meth", amount: 3m), Tag(0)))
            await AssertInvalidAsync(refused, "errors", "Entities[0].Facts[1] cannot contain \"crystal meth\" (Controlled substances).");

        Assert.Single(services.Sent);
        var stored = await ListingAsync(_host, listing);
        Assert.Equal((0u, ListingStatus.Active), (stored.Version, stored.Status));
        Assert.Equal(rows, await ContentRowIdsAsync(_host, listing));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, offer)).Status);
        Assert.Empty(await HoldsAsync(_host, listing));
        Assert.Empty(await EventsOfListingAsync(_host, listing, await MarkAsync(_host)));
    }

    // ---- T23-21, T23-24: a hold -----------------------------------------------------------------------------

    [Fact]
    public async Task T23_21_AListedWord_HoldsACreate_AndMovesAnActiveListingToHeldAtAnEdit_WithOneEvent()
    {
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        var tag = "TESTlist" + Guid.NewGuid().ToString("N")[..12];

        var created = await CreateAsync(owner.Client, Listing("description", "A rifle and a birth certificate", name: tag));
        var listing = created.GetProperty("id").GetGuid();
        string[] expected = [WordLine(FieldKinds.Description, "rifle"), WordLine(FieldKinds.Description, "birth certificate")];
        Assert.Equal(expected, FindingsOf(created));
        var hold = created.GetProperty("hold");
        Assert.Equal(
            ("prohibited-list", "description", "listed-word", 0),
            (hold.GetProperty("source").GetString(), hold.GetProperty("field").GetString(), hold.GetProperty("reason").GetString(), hold.GetProperty("findingsLeftOut").GetInt32()));
        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing));
        Assert.Empty(await ListingSearchFilterCalls.FindAsync(buyer.Client, tag, string.Empty));

        var stored = await OnlyHoldAsync(listing);
        Assert.Equal((ListingHold.SourceProhibitedList, FieldKinds.Description, ListingDoubt.ListedWord), (stored.Source, stored.Field, stored.Reason));
        Assert.Equal(
            ProhibitedListStart.Rows.Single(r => r.Text == "rifle").Id,
            stored.ReadFindings().Entries[0].EntryId);

        var active = await CreateIdAsync(owner.Client, Listing());
        var edited = await EditNowAsync(owner.Client, active, Listing("city", "Pistol"));
        Assert.Equal(("Held", true), StateOf(edited));
        Assert.Equal([WordLine(FieldKinds.Location, "pistol")], FindingsOf(edited));
        AssertEvents(await EventsOfListingAsync(_host, active), Held(active));
    }

    [Fact]
    public async Task T23_24_ABlockAndAHoldTogether_IsABlock_AndATermsOwnOutcomeCounts()
    {
        var category = await AddCategoryAsync(_host, "Kept things", Block);
        await AddWordAsync(_host, "zyxwheld", Hold, category.Id);
        await AddWordAsync(_host, "zyxwown", null, category.Id);
        var owner = await RegisterAsync(_host, "owner");

        using (var refused = await PostJsonAsync(owner.Client, "/artifacts", Listing("description", "zyxwheld and zyxwown", name: "A rifle")))
            await AssertInvalidAsync(refused, "errors", "Entities[0]: Description cannot contain \"zyxwown\" (Kept things).");
        Assert.Equal(0, await ListingsOfAsync(owner.Sub));
        Assert.Equal([WordLine(FieldKinds.Description, "zyxwheld")], FindingsOf(await CreateAsync(owner.Client, Listing("description", "zyxwheld"))));

        // The category itself matches nothing.
        Assert.Equal(("Active", false), StateOf(await CreateAsync(owner.Client, Listing("description", "Kept things"))));
    }

    // ---- T23-25: after a release ------------------------------------------------------------------------------

    /// <summary>A listing with this text on hold for it, then released.</summary>
    private async Task<(ListingParty Owner, Guid Listing)> ReleasedAsync(string text = "A rifle")
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing("description", text));
        await ReleaseOkAsync(_host, listing);
        var released = await OnlyHoldAsync(listing);
        Assert.Equal((ListingHold.EndedByOperator, ListingHold.ReleasedTextHashLength), (released.EndedBy, released.ReleasedTextHash?.Length));
        return (owner, listing);
    }

    [Fact]
    public async Task T23_25_AfterARelease_AnEditThatLeavesTheText_IsNotHeldAgain_OneThatChangesAnyTextIs()
    {
        var (owner, listing) = await ReleasedAsync();
        Assert.Equal(("Active", false), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "A rifle", amount: 5m))));
        // Written another way, the words are the same.
        Assert.Equal(("Active", false), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "a  RIFLE.", amount: 6m))));
        Assert.Single(await HoldsAsync(_host, listing));

        // Any other field changed: checked in full.
        Assert.Equal(("Held", true), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "A rifle", name: "Mountain bike"))));

        // The word moved to another field: checked in full.
        var (other, moved) = await ReleasedAsync();
        Assert.Equal([WordLine(FieldKinds.Subject, "rifle")], FindingsOf(await EditNowAsync(other.Client, moved, Listing("name", "A rifle"))));
    }

    [Fact]
    public async Task T23_25_AfterARelease_AWordAddedOrChangedSince_HoldsAgain_AndOneSetToBlockRefuses()
    {
        var category = await AddCategoryAsync(_host, "Kept things", Hold);
        var word = await AddWordAsync(_host, "zyxwword", null, category.Id);
        const string text = "A zyxwword with a zyxwlater";

        var (owner, listing) = await ReleasedAsync(text);
        Later(_host);
        await AddWordAsync(_host, "zyxwlater");
        Assert.Equal([WordLine(FieldKinds.Description, "zyxwlater")], FindingsOf(await EditNowAsync(owner.Client, listing, Listing("description", text, amount: 5m))));

        // Its category changed since, though the word itself did not.
        await ReleaseOkAsync(_host, listing);
        Assert.Equal(("Active", false), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", text, amount: 6m))));
        Later(_host);
        await SetOutcomeAsync(_host, category.Id, Block);
        await SetOutcomeAsync(_host, category.Id, Hold);
        Assert.Equal([WordLine(FieldKinds.Description, "zyxwword")], FindingsOf(await EditNowAsync(owner.Client, listing, Listing("description", text, amount: 7m))));

        await ReleaseOkAsync(_host, listing);
        await SetOutcomeAsync(_host, word.Id, Block);
        using var refused = await EditAsync(owner.Client, listing, Listing("description", text, amount: 8m), Tag((await ListingAsync(_host, listing)).Version));
        await AssertInvalidAsync(refused, "errors", "Entities[0]: Description cannot contain \"zyxwword\" (Kept things).");
    }

    /// <summary>The last release was of a hold for a photo only: the operator saw every listed word in the text then too.</summary>
    [Fact]
    public async Task T23_25_AReleaseOfAPhotosHold_CoversTheTextToo()
    {
        var (owner, listing) = await ReleasedAsync();
        await PhotoInDoubtAsync(_host, listing, Guid.NewGuid());
        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, listing)).Status);
        // While the photo waits, an edit of the price adds nothing about the text.
        Assert.Single(FindingsOf(await EditNowAsync(owner.Client, listing, Listing("description", "A rifle", amount: 5m))));
        await ReleaseOkAsync(_host, listing);
        Assert.Equal(("Active", false), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "A rifle", amount: 6m))));
    }

    /// <summary>The field check looks at every edit: the rule after a release is the list's alone (3.7).</summary>
    [Fact]
    public async Task T23_25_TheFieldChecksOwnDoubt_HoldsAgainAfterARelease()
    {
        var (owner, listing) = await ReleasedAsync();
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        Assert.Equal(["field-check subject not-sure"], FindingsOf(await EditNowAsync(owner.Client, listing, Listing("description", "A rifle", amount: 5m))));
    }

    /// <summary>A release by the release before T23 keeps no hash, so the next edit is checked in full.</summary>
    [Fact]
    public async Task T23_25_AReleaseWithoutAHash_CoversNothing()
    {
        var (owner, listing) = await ReleasedAsync();
        await ReadAsync(_host, db => db.ListingHolds.Where(h => h.ArtifactId == listing).ExecuteUpdateAsync(s => s.SetProperty(h => h.ReleasedTextHash, (string?)null)));
        Assert.Equal(("Held", true), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "A rifle", amount: 5m))));
    }

    // ---- T23-29, T23-36: every doubt on the one hold -------------------------------------------------------------

    [Fact]
    public async Task T23_29_ThreeSources_OnOneHold_AnEditClearsTheTexts_AndADecidedPhotoItsOwn()
    {
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing("description", "A rifle"));
        var photo = Guid.NewGuid();
        var version = (await ListingAsync(_host, listing)).Version;
        await PhotoInDoubtAsync(_host, listing, photo);

        // The photo's doubt moves the listing's version, so what the operator read before it is stale.
        Assert.Equal(version + 1, (await ListingAsync(_host, listing)).Version);
        var answer = await ReadListingAsync(owner.Client, listing);
        Assert.Equal(
            [PhotoLine(photo), WordLine(FieldKinds.Description, "rifle"), "field-check subject not-sure"],
            FindingsOf(answer));
        Assert.Equal("photo-check", answer.GetProperty("hold").GetProperty("source").GetString());
        Assert.Equal(FieldCheckReasons.NotListed, (await OnlyHoldAsync(listing)).ReadFindings().Entries[2].Reason);

        // An edit that clears the word keeps the other two.
        var cleared = await EditNowAsync(owner.Client, listing, Listing());
        Assert.Equal(["field-check subject not-sure", PhotoLine(photo)], FindingsOf(cleared));
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Allow);
        Assert.Equal([PhotoLine(photo)], FindingsOf(await EditNowAsync(owner.Client, listing, Listing(amount: 5m))));

        // The photo decided: nothing matches any more, and the listing still waits for the operator.
        version = (await ListingAsync(_host, listing)).Version;
        Assert.False(await PhotoSettledAsync(_host, listing, Guid.NewGuid()));
        Assert.Equal(version, (await ListingAsync(_host, listing)).Version);
        Assert.True(await PhotoSettledAsync(_host, listing, photo));
        Assert.Equal(version + 1, (await ListingAsync(_host, listing)).Version);
        answer = await ReadListingAsync(owner.Client, listing);
        Assert.Equal(("Held", true), StateOf(answer));
        Assert.Empty(FindingsOf(answer));

        AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing));
        await ReleaseOkAsync(_host, listing);
        Assert.Equal(("Active", false), StateOf(await ReadListingAsync(owner.Client, listing)));
        Assert.False(await PhotoSettledAsync(_host, listing, photo));
    }

    /// <summary>A hold made before T23 reads as one entry, and one that release renewed as one more, for the owner too.</summary>
    [Fact]
    public async Task T23_29_AHoldOfTheReleaseBefore_IsRead_AndRenewedByIt()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing());
        await SetStatusAsync(_host, listing, ListingStatus.Held);
        await SeedOldHoldAsync(_host, listing);
        Assert.Equal(["field-check subject not-sure"], FindingsOf(await ReadListingAsync(owner.Client, listing)));

        await EditNowAsync(owner.Client, listing, Listing("description", "A rifle"));
        await ReadAsync(_host, db => db.ListingHolds.Where(h => h.ArtifactId == listing).ExecuteUpdateAsync(s => s
            .SetProperty(h => h.Source, ListingHold.SourceFieldCheck).SetProperty(h => h.Field, FieldKinds.Location).SetProperty(h => h.Reason, FieldCheckReasons.NotListed)));
        Assert.Equal(["field-check location not-sure", WordLine(FieldKinds.Description, "rifle")], FindingsOf(await ReadListingAsync(owner.Client, listing)));
    }

    [Fact]
    public async Task T23_36_AListingFullOfListedWords_KeepsFifty_InTheRowAndTheOwnersAnswer_AndTheLogNamesFifty()
    {
        foreach (var i in Enumerable.Range(0, 60))
            await AddWordAsync(_host, $"zyxw{i}");
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        var owner = await RegisterAsync(_host, "owner");
        var words = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"zyxw{i} zyxw{i}"));
        _host.LogCollector.Clear();

        var created = await CreateAsync(owner.Client, Listing("description", words));
        var listing = created.GetProperty("id").GetGuid();
        var photo = Guid.NewGuid();
        await PhotoInDoubtAsync(_host, listing, photo);

        string[] expected = [PhotoLine(photo), .. Enumerable.Range(0, 50).Select(i => WordLine(FieldKinds.Description, $"zyxw{i}")), "field-check subject not-sure"];
        var answer = await ReadListingAsync(owner.Client, listing);
        Assert.Equal(expected, FindingsOf(answer));
        Assert.Equal(10, answer.GetProperty("hold").GetProperty("findingsLeftOut").GetInt32());
        var findings = (await OnlyHoldAsync(listing)).ReadFindings();
        Assert.Equal((52, 10), (findings.Entries.Count, findings.LeftOut));

        // 3.13: the listing, the outcome and at most fifty rows, with the number left out, and no word.
        var line = Assert.Single(_host.LogCollector.Lines, l => l.Contains("[Prohibited]", StringComparison.Ordinal));
        Assert.Contains($"Listing {listing}: hold, entries ", line, StringComparison.Ordinal);
        Assert.EndsWith(", left out 10", line.TrimEnd('|'), StringComparison.Ordinal);
        Assert.Equal(50, System.Text.RegularExpressions.Regex.Matches(line[line.IndexOf("entries", StringComparison.Ordinal)..], "[0-9a-f]{8}-[0-9a-f-]{27}").Count);
        Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains("zyxw", StringComparison.OrdinalIgnoreCase));

        // A word that blocks refuses after the fiftieth match too.
        await AddWordAsync(_host, "zyxwblock", Block);
        using var refused = await PostJsonAsync(owner.Client, "/artifacts", Listing("description", words + " zyxwblock"));
        await AssertInvalidAsync(refused, "errors", "Entities[0]: Description cannot contain \"zyxwblock\".");
        Assert.Contains(_host.LogCollector.Lines, l => l.Contains("[Prohibited] New listing: block, entries ", StringComparison.Ordinal));
        Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains("zyxw", StringComparison.OrdinalIgnoreCase));
    }

    // ---- T23-32, T23-44: the events, also on a Paused listing ------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T23_32_AHoldOnAPausedListing_IsToldAtOnce_NotAgainAtTheResume_AndItsReleaseToo(bool byAPhoto)
    {
        var source = byAPhoto ? ListingHold.SourcePhotoCheck : ListingHold.SourceProhibitedList;
        var owner = await RegisterAsync(_host, "owner");

        async Task<Guid> PausedOnHoldAsync()
        {
            var listing = await CreateIdAsync(owner.Client, Listing());
            await PauseOkAsync(owner.Client, listing);
            if (byAPhoto)
                await PhotoInDoubtAsync(_host, listing, Guid.NewGuid());
            else
                await EditNowAsync(owner.Client, listing, Listing("description", "A rifle"));
            Assert.Equal(("Paused", true), StateOf(await ReadListingAsync(owner.Client, listing)));
            AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing, source));
            return listing;
        }

        // Resumed: Held at once, and no second event.
        var resumed = await PausedOnHoldAsync();
        Assert.Equal(("Held", true), StateOf(await ResumeOkAsync(owner.Client, resumed)));
        AssertEvents(await EventsOfListingAsync(_host, resumed), Held(resumed, source));
        await ReleaseOkAsync(_host, resumed);
        AssertEvents(await EventsOfListingAsync(_host, resumed), Held(resumed, source), Released(resumed));

        // Released: it stays Paused, and its owner is told.
        var released = await PausedOnHoldAsync();
        await ReleaseOkAsync(_host, released);
        Assert.Equal(("Paused", false), StateOf(await ReadListingAsync(owner.Client, released)));
        AssertEvents(await EventsOfListingAsync(_host, released), Held(released, source), Released(released));
    }

    /// <summary>
    /// A hold opened before T23 on a Paused listing was not told: its event goes at the resume, also
    /// after an edit that adds nothing, or with the first doubt added here; its release without either
    /// sends nothing.
    /// </summary>
    [Theory]
    [InlineData("resume")]
    [InlineData("edit-then-resume")]
    [InlineData("word")]
    [InlineData("photo")]
    [InlineData("release")]
    [InlineData("edit-then-release")]
    public async Task T23_32_AHoldOpenedBeforeT23_OnAPausedListing_IsToldOnce(string how)
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing());
        await PauseOkAsync(owner.Client, listing);
        await SeedOldHoldAsync(_host, listing);

        switch (how)
        {
            case "resume":
            case "edit-then-resume":
                if (how != "resume")
                    Assert.Empty(FindingsOf(await EditNowAsync(owner.Client, listing, Listing(amount: 5m))));
                Assert.Empty(await EventsOfListingAsync(_host, listing));
                Assert.Equal(("Held", true), StateOf(await ResumeOkAsync(owner.Client, listing)));
                AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing, ListingHold.SourceFieldCheck));
                await ReleaseOkAsync(_host, listing);
                AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing, ListingHold.SourceFieldCheck), Released(listing));
                break;
            case "word":
            case "photo":
                var source = how == "word" ? ListingHold.SourceProhibitedList : ListingHold.SourcePhotoCheck;
                if (how == "word")
                    await EditNowAsync(owner.Client, listing, Listing("description", "A rifle"));
                else
                    await PhotoInDoubtAsync(_host, listing, Guid.NewGuid());
                AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing, source));
                Assert.Equal(("Held", true), StateOf(await ResumeOkAsync(owner.Client, listing)));
                AssertEvents(await EventsOfListingAsync(_host, listing), Held(listing, source));
                break;
            default:
                if (how != "release")
                    await EditNowAsync(owner.Client, listing, Listing(amount: 5m));
                await ReleaseOkAsync(_host, listing);
                Assert.Equal(("Paused", false), StateOf(await ReadListingAsync(owner.Client, listing)));
                Assert.Empty(await EventsOfListingAsync(_host, listing));
                break;
        }
    }

    [Theory]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T23_32_AReservedOrCompletedListing_TakesNoHold(ListingStatus status)
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing());
        await SetStatusAsync(_host, listing, status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PhotoInDoubtAsync(_host, listing, Guid.NewGuid()));
        Assert.Empty(await HoldsAsync(_host, listing));
    }

    // ---- T23-41, T23-42: while the hold is open ------------------------------------------------------------------------

    [Fact]
    public async Task T23_41_OnAHeldListing_TheTalkGoesOn_NoStart_NoPause_AndAnEditWithoutTheWordStaysHeld()
    {
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        var late = await RegisterAsync(_host, "late");
        var listing = await CreateIdAsync(owner.Client, Listing());
        var side = await NegotiationDealHelper.SideAsync(owner, buyer, listing);
        await EditNowAsync(owner.Client, listing, Listing("location", "a rifle range"));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, side.Offer)).Status);

        using (var start = await StartAsync(late.Client, listing))
            await NegotiationStartHelper.AssertErrorAsync(start, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
        var counter = await CreatedIdAsync(CounterAsync(buyer.Client, side.Offer, 450m));
        await OkAsync(DeclineAsync(owner.Client, counter));
        await CreatedIdAsync(PlaceAsync(buyer.Client, side.Negotiation, 460m));
        foreach (var move in new[] { PauseAsync(owner.Client, listing), ResumeAsync(owner.Client, listing) })
        {
            using var refused = await move;
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }

        var edited = await EditNowAsync(owner.Client, listing, Listing());
        Assert.Equal(("Held", true), StateOf(edited));
        Assert.Empty(FindingsOf(edited));
        await ReleaseOkAsync(_host, listing);
        Assert.Equal(("Active", false), StateOf(await ReadListingAsync(owner.Client, listing)));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task T23_42_NoAccept_WhileAHoldOfTheTwoSourcesIsOpen_AndAcceptedAfterTheRelease(bool repeatable, bool paused, bool byAPhoto)
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client, repeatable ? RepeatableBody() : Body());
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await DoorMoves.CopyAsync(buyer, negotiation, Accepts.FreeOriginal);
        var offer = await Accepts.OfferByHandAsync(owner, negotiation, 100m);
        if (paused)
            await PauseOkAsync(owner.Client, listing);
        if (byAPhoto)
            await PhotoInDoubtAsync(_host, listing, Guid.NewGuid());
        else
            await EditNowAsync(owner.Client, listing, WithLocation("a rifle range", repeatable));
        Assert.Equal(paused ? ListingStatus.Paused : ListingStatus.Held, (await ListingAsync(_host, listing)).Status);

        using (var refused = await AcceptAsync(buyer.Client, offer))
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);
        await DoorMoves.AssertMoveRefusedAsync(Accepts.AcceptAsync(buyer, offer), HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, offer)).Status);

        await ReleaseOkAsync(_host, listing);
        await OkAsync(AcceptAsync(buyer.Client, offer));
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_host, offer)).Status);
    }

    // ---- T23-45: who reads the findings --------------------------------------------------------------------------------

    [Fact]
    public async Task T23_45_TheFindings_AreTheOwnersAlone_AndNoEventHoldsAWord()
    {
        await AddWordAsync(_host, "zyxwsecret");
        var tag = "TESTfind" + Guid.NewGuid().ToString("N")[..12];
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Listing(name: tag));
        var side = await NegotiationDealHelper.SideAsync(owner, buyer, listing);
        await EditNowAsync(owner.Client, listing, Listing("location", "zyxwsecret", name: tag));
        Assert.Equal([WordLine(FieldKinds.Location, "zyxwsecret")], FindingsOf(await ReadListingAsync(owner.Client, listing)));

        using (var others = await buyer.Client.GetAsync($"/artifacts/{listing}"))
            Assert.Equal(HttpStatusCode.NotFound, others.StatusCode);
        foreach (var path in new[] { $"/search/artifacts?q={tag}", $"/negotiations/{side.Negotiation}", $"/negotiations/{side.Negotiation}/offers" })
        {
            var text = await (await buyer.Client.GetAsync(path)).Content.ReadAsStringAsync();
            foreach (var hidden in new[] { "zyxwsecret", "prohibited-list", "listed-word", "findings" })
                Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);
        }

        await ReleaseOkAsync(_host, listing);
        var events = (await EventsOfListingAsync(_host, listing)).Where(e => e.Type is EngineEvent.ListingHeld or EngineEvent.ListingReleased).ToList();
        AssertEvents(events, Held(listing), Released(listing));
        Assert.All(events, e =>
        {
            Assert.True(e.IsListingEvent);
            Assert.DoesNotContain("zyxwsecret", JsonSerializer.Serialize(e), StringComparison.OrdinalIgnoreCase);
        });
    }

    // ---- T23-61: a changed list -------------------------------------------------------------------------------------------

    [Fact]
    public async Task T23_61_AChangeOfTheList_CountsFromTheNextWrite_AndAListingNobodyEditsStays()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing("description", "zyxwnew"));
        var word = await AddWordAsync(_host, "zyxwnew");
        Assert.Equal(("Active", false), StateOf(await ReadListingAsync(owner.Client, listing)));
        Assert.Equal(("Held", true), StateOf(await CreateAsync(owner.Client, Listing("description", "zyxwnew"))));
        // An edit that changes nothing is not checked.
        Assert.Equal(("Active", false), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "zyxwnew"))));
        Assert.Equal(("Held", true), StateOf(await EditNowAsync(owner.Client, listing, Listing("description", "zyxwnew", amount: 5m))));

        await DeleteAsync(_host, word.Id);
        Assert.Equal(("Active", false), StateOf(await CreateAsync(owner.Client, Listing("description", "zyxwnew"))));
    }

    // ---- The operator's own edit (3.7) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TheOperatorsEdit_IsCheckedForWhatItChanges_ABlockIsAFixedSentence_AHoldPasses()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing());
        var session = await AdminSessionAsync(_host);

        async Task<HttpResponseMessage> PatchAsync(object body) => await AdminSendAsync(
            _host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session, JsonSerializer.Serialize(body), await AdminETagAsync(_host, session, listing));

        using (var refused = await PatchAsync(new { name = "cocaine and heroin", description = "a pipe bomb" }))
        {
            Assert.Equal(
                new Dictionary<string, string> { ["name"] = AdminEditCopy.TextHasProhibitedWord, ["description"] = AdminEditCopy.TextHasProhibitedWord },
                await FieldsAsync(refused));
        }

        Assert.Equal(0u, (await ListingAsync(_host, listing)).Version);
        using (var held = await PatchAsync(new { name = "A rifle" }))
            Assert.True(held.StatusCode == HttpStatusCode.OK, await held.Content.ReadAsStringAsync());
        Assert.Equal(("Active", false), StateOf(await ReadListingAsync(owner.Client, listing)));

        // A stored text that the list has come to block is not read again when another field is edited.
        await AddWordAsync(_host, "steel frame", Block);
        using (var renamed = await PatchAsync(new { name = "Two lamps", description = "A steel frame, 56 cm" }))
            Assert.True(renamed.StatusCode == HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
    }
}
