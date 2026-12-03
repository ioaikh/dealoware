using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §5 (E1.2): the owner's edit, <c>PUT /artifacts/{id}</c>, through
/// the real calls. T10-04, T10-08 to T10-16 (T10-14 without its pause and
/// resume, which come with T10c), and the content-version part of T10-01.
/// Statuses that no T10b call reaches are set directly in the database.
/// <para>
/// Runs on SQLite, and in CI's PostgreSQL job, which runs this class by its
/// name: the length and size rules (T10-04) and the comparison of amounts
/// (T10-13) must give the same answer on both databases.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class ListingEditTests
{
    private const string IfMatchRequired = "Send If-Match with the listing's version from your last read.";
    private const string IfMatchMalformed = "If-Match must be one version, as the ETag gave it.";
    private const string IntentTooLong = "Intent exceeds maximum length of 256 characters.";
    private const string CurrencyTooLong = "Values[0]: Currency exceeds maximum length of 16 characters.";
    private const string AmountTooBig = "Values[0]: Amount must be smaller than 100,000,000,000,000 in size.";

    /// <summary>A listing with something in every field, and two of each list, so that a reorder can be tried.</summary>
    private const string Full = """
        {
          "entities": [
            {
              "name": "Road bike",
              "description": "Steel frame",
              "properties": [
                { "name": "color", "type": "string", "value": "green" },
                { "name": "size", "type": "cm", "value": "56" }
              ],
              "facts": [ "Serviced in May", "New tyres" ]
            },
            {
              "name": "Helmet",
              "description": "Size M",
              "properties": [
                { "name": "color", "type": "string", "value": "black" },
                { "name": "weight", "type": "g", "value": "300" }
              ],
              "facts": [ "Never dropped", "Has a visor" ]
            }
          ],
          "intent": "sell",
          "values": [ { "amount": 450.25, "currency": "USD" }, { "amount": 410, "currency": "EUR" } ],
          "locations": [ "Austin", "near the river" ],
          "timePeriods": [
            { "start": "2027-01-01T00:00:00+00:00", "end": "2027-02-01T00:00:00+00:00" },
            { "start": "2027-03-01T00:00:00+00:00", "end": "2027-04-01T00:00:00+00:00" }
          ],
          "kind": "single",
          "category": "goods",
          "location": { "state": "TX", "city": "Austin", "zip": "78701" }
        }
        """;

    private readonly IsolatedWebApplicationFactory _factory;

    public ListingEditTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T10-01, the content-version part: a create body of the previous release --------------

    [Fact]
    public async Task T10_01_APreviousReleaseBody_GivesContentVersionZero_InTheAnswerAndTheRow()
    {
        var owner = await RegisterAsync(_factory, "owner");

        using var response = await PostJsonAsync(owner.Client, "/artifacts", PreviousReleaseBody);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Number, body.GetProperty("contentVersion").ValueKind);
        Assert.Equal(0u, body.GetProperty("contentVersion").GetUInt32());
        Assert.Equal(0u, body.GetProperty("version").GetUInt32());
        var row = await ListingAsync(_factory, body.GetProperty("id").GetGuid());
        Assert.Equal(0u, row.ContentVersion);

        // The owner's read and list give it too.
        using var read = await owner.Client.GetAsync($"/artifacts/{row.Id}");
        Assert.Equal(0u, (await JsonAsync(read)).GetProperty("contentVersion").GetUInt32());
        using var list = await owner.Client.GetAsync("/artifacts");
        Assert.Equal(0u, Assert.Single((await JsonAsync(list)).EnumerateArray()).GetProperty("contentVersion").GetUInt32());
    }

    // ---- T10-04: the validator lined up with the database (spec §5.9) ------------------------

    public static TheoryData<string, string> TooBigForTheDatabase => new()
    {
        { "intent of 257", IntentTooLong },
        { "currency of 17", CurrencyTooLong },
        { "amount of 10^14", AmountTooBig },
        { "amount of minus 10^14", AmountTooBig },
        { "amount that rounds to 10^14", AmountTooBig },
    };

    private static string TooBig(string what) => With(b =>
    {
        switch (what)
        {
            case "intent of 257": b["intent"] = new string('i', 257); break;
            case "currency of 17": Value(b, 0)["currency"] = new string('C', 17); break;
            case "amount of 10^14": Value(b, 0)["amount"] = 100_000_000_000_000m; break;
            case "amount of minus 10^14": Value(b, 0)["amount"] = -100_000_000_000_000m; break;
            case "amount that rounds to 10^14": Value(b, 0)["amount"] = 99_999_999_999_999.99995m; break;
            default: throw new ArgumentOutOfRangeException(nameof(what));
        }
    });

    [Theory]
    [MemberData(nameof(TooBigForTheDatabase))]
    public async Task T10_04_OnCreate_WhatTheColumnCannotHold_Is400WithTheMessage_AndNothingIsStored(string what, string message)
    {
        var owner = await RegisterAsync(_factory, "owner");

        using var response = await PostJsonAsync(owner.Client, "/artifacts", TooBig(what));

        await AssertValidationAsync(response, message);
        Assert.Equal(0, await ReadAsync(_factory, db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == owner.Sub)));
    }

    [Theory]
    [MemberData(nameof(TooBigForTheDatabase))]
    public async Task T10_04_OnEdit_WhatTheColumnCannotHold_Is400WithTheMessage_AndNothingChanges(string what, string message)
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, TooBig(what), Tag(0));

        await AssertValidationAsync(response, message);
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    [Fact]
    public async Task T10_04_TheLargestValues_AreStoredAndReadBack_OnCreateAndOnEdit()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var intent = new string('i', 256);
        var currency = new string('C', 16);
        const decimal largest = 99_999_999_999_999.9999m;
        var largestBody = With(b =>
        {
            b["intent"] = intent;
            Value(b, 0)["amount"] = largest;
            Value(b, 1)["currency"] = currency;
        });

        // On create.
        var id = (await CreateAsync(owner.Client, largestBody)).GetProperty("id").GetGuid();
        await AssertLargestReadBackAsync(owner, id, intent, currency, largest);

        // On edit: back to the ordinary values, then to the largest again.
        await EditOkAsync(owner.Client, id, Full, 0);
        var answer = await EditOkAsync(owner.Client, id, largestBody, 1);
        Assert.Equal(2u, answer.GetProperty("version").GetUInt32());
        await AssertLargestReadBackAsync(owner, id, intent, currency, largest);
    }

    // The live engine accepts amounts with more than 4 decimal places; so does T10.
    [Fact]
    public async Task T10_04_AnAmountWithFiveDecimalPlaces_IsStillAccepted_OnCreateAndOnEdit()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var fifth = With(b => Value(b, 0)["amount"] = 10.12345m);

        var id = (await CreateAsync(owner.Client, fifth)).GetProperty("id").GetGuid();
        await EditOkAsync(owner.Client, id, With(b => Value(b, 0)["amount"] = 20.98765m), 0);

        var stored = (await ListingWithContentAsync(_factory, id)).Values.Single(v => v.Currency == "USD").Amount;
        Assert.Equal(20.9877m, decimal.Round(stored, 4, MidpointRounding.AwayFromZero));
    }

    // ---- T10-08: the edit with the right If-Match ---------------------------------------

    [Fact]
    public async Task T10_08_AnEditWithTheRightIfMatch_ReplacesEveryField_MovesTheVersion_AndAReadShowsTheSame()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = (await CreateAsync(owner.Client, Full)).GetProperty("id").GetGuid();
        var idsBefore = await ContentRowIdsAsync(_factory, id);
        const string replacement = """
            {
              "entities": [
                {
                  "name": "Sofa",
                  "description": "Three seats",
                  "properties": [ { "name": "fabric", "type": "string", "value": "linen" } ],
                  "facts": [ "No pets" ]
                }
              ],
              "intent": "rent",
              "values": [ { "amount": 1200.5, "currency": "CAD" } ],
              "locations": [ "Downtown" ],
              "timePeriods": [ { "start": "2028-05-01T00:00:00+00:00", "end": "2028-06-01T00:00:00+00:00" } ],
              "kind": "repeatable",
              "category": "property",
              "location": { "state": "CA", "city": "San Diego", "zip": "92101" }
            }
            """;

        using var response = await EditAsync(owner.Client, id, replacement, Tag(0));

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        Assert.Equal(Tag(1), response.Headers.ETag?.Tag);
        Assert.False(response.Headers.ETag!.IsWeak);
        var answer = JsonDocument.Parse(text).RootElement;
        AssertReplacement(answer, owner.Sub, id);
        Assert.Equal(1u, answer.GetProperty("version").GetUInt32());
        Assert.Equal(1u, answer.GetProperty("contentVersion").GetUInt32());

        // The content rows are new, and the answer gives their new ids.
        var idsAfter = await ContentRowIdsAsync(_factory, id);
        Assert.NotEqual(idsBefore, idsAfter);
        var stored = await ListingWithContentAsync(_factory, id);
        Assert.Equal(stored.Entities.Single().Id, answer.GetProperty("entities")[0].GetProperty("id").GetGuid());
        Assert.Equal(1, await ReadAsync(_factory, db => db.SubjectEntities.CountAsync(e => EF.Property<Guid?>(e, "ArtifactId") == id)));
        Assert.Equal(1, await ReadAsync(_factory, db => db.EntityProperties.CountAsync(p => db.SubjectEntities.Any(e => e.Id == EF.Property<Guid?>(p, "SubjectEntityId") && EF.Property<Guid?>(e, "ArtifactId") == id))));
        Assert.Equal(0, await ReadAsync(_factory, db => db.EntityProperties.CountAsync(p => EF.Property<Guid?>(p, "SubjectEntityId") == null)));

        // A read shows the same, with the new version in its ETag.
        using var read = await owner.Client.GetAsync($"/artifacts/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(Tag(1), read.Headers.ETag?.Tag);
        AssertReplacement(await JsonAsync(read), owner.Sub, id);
    }

    [Fact]
    public async Task T10_08_FieldsLeftOut_TakeTheirCreateDefaults()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = (await CreateAsync(owner.Client, Full)).GetProperty("id").GetGuid();

        var answer = await EditOkAsync(owner.Client, id, Body(name: "Only a name"), 0);

        Assert.Equal("Only a name", Assert.Single(answer.GetProperty("entities").EnumerateArray()).GetProperty("name").GetString());
        Assert.Empty(answer.GetProperty("values").EnumerateArray());
        Assert.Empty(answer.GetProperty("locations").EnumerateArray());
        Assert.Empty(answer.GetProperty("timePeriods").EnumerateArray());
        Assert.Equal("single", answer.GetProperty("kind").GetString());
        Assert.Equal("other", answer.GetProperty("category").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("location").ValueKind);

        var row = await ListingWithContentAsync(_factory, id);
        Assert.Empty(row.Values);
        Assert.Empty(row.TimePeriods);
        Assert.Empty(row.Locations);
        Assert.Equal(ListingKind.Single, row.Kind);
        Assert.Equal("other", row.Category);
        Assert.Null(row.LocationState);
        Assert.Null(row.LocationCity);
        Assert.Null(row.LocationZip);

        // No entities is refused, as on create.
        using var none = await EditAsync(owner.Client, id, """{ "intent": "sell" }""", Tag(1));
        await AssertValidationAsync(none, "At least one subject entity is required.");
    }

    // A W/ prefix, which a proxy may add to the ETag, is dropped, as the admin console allows.
    [Fact]
    public async Task T10_08_TheSameEdit_WithAWeakIfMatch_AlsoSucceeds()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), "W/\"0\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Tag(1), response.Headers.ETag?.Tag);
        Assert.Equal("Renamed", (await ListingWithContentAsync(_factory, id)).Entities.Single().Name);
    }

    // ---- T10-09: the stale-edit check (spec §5.2) ---------------------------------------

    [Fact]
    public async Task T10_09_NoIfMatch_Is428WithTheReason_AndNothingChanges()
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), ifMatch: null);

        await AssertErrorAsync(response, (HttpStatusCode)428, IfMatchRequired);
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("\"0\", \"1\"")]
    [InlineData("abc")]
    [InlineData("\"abc\"")]
    [InlineData("-1")]
    [InlineData("\"-1\"")]
    [InlineData("\"+0\"")]
    [InlineData("0")]
    [InlineData("\"\"")]
    [InlineData("\"0-0123456789abcdef\"")]
    [InlineData("\"4294967296\"")]
    [InlineData("\"00000000000\"")]
    [InlineData("\"0 \"")]
    [InlineData("\"٠\"")]
    public async Task T10_09_AMalformedIfMatch_Is400WithTheReason_AndNothingChanges(string ifMatch)
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), ifMatch);

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, IfMatchMalformed);
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    [Fact]
    public async Task T10_09_TwoIfMatchHeaders_Are400()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        var before = await SnapshotAsync(id);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/artifacts/{id}")
        {
            Content = new StringContent(Body(name: "Renamed"), System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("If-Match", new[] { Tag(0), Tag(0) });

        using var response = await owner.Client.SendAsync(request);

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, IfMatchMalformed);
        Assert.Equal(before, await SnapshotAsync(id));
    }

    [Fact]
    public async Task T10_09_TheLargestVersion_IsWellFormed_ButStale_409()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), Tag(uint.MaxValue));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
    }

    [Fact]
    public async Task T10_09_AnOldVersion_Is409_AndNothingChanges()
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        await EditOkAsync(owner.Client, id, With(b => b["category"] = "vehicles"), 0);
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), Tag(0));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    // Spec §5.2 and the plan: sign-in, If-Match present and well formed, body valid, the
    // caller's listing, the version, the status. Each refusal is the first that applies.
    [Fact]
    public async Task T10_09_TheChecksComeInTheirOrder()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var stranger = await RegisterAsync(_factory, "stranger");
        var id = await CreateIdAsync(owner.Client);
        const string invalid = """{ "intent": "sell" }""";

        using (var unsigned = await EditAsync(_factory.CreateClient(), id, invalid, ifMatch: null))
            Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        using (var noIfMatch = await EditAsync(owner.Client, id, invalid, ifMatch: null))
            await AssertErrorAsync(noIfMatch, (HttpStatusCode)428, IfMatchRequired);
        using (var malformed = await EditAsync(owner.Client, id, invalid, "*"))
            await AssertErrorAsync(malformed, HttpStatusCode.BadRequest, IfMatchMalformed);
        using (var notValid = await EditAsync(stranger.Client, id, invalid, Tag(7)))
            await AssertValidationAsync(notValid, "At least one subject entity is required.");

        // Not the owner: 404 before any 409, so no reason tells a stranger anything.
        await SetStatusAsync(_factory, id, ListingStatus.Reserved);
        using (var strangers = await EditAsync(stranger.Client, id, Body(), Tag(7)))
            Assert.Equal(HttpStatusCode.NotFound, strangers.StatusCode);
        using (var stale = await EditAsync(owner.Client, id, Body(), Tag(7)))
            await AssertErrorAsync(stale, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
        using (var reserved = await EditAsync(owner.Client, id, Body(), Tag(0)))
            await AssertErrorAsync(reserved, HttpStatusCode.Conflict, "This listing is Reserved and cannot be edited.");
    }

    // ---- T10-10: who may edit -------------------------------------------------------------

    [Fact]
    public async Task T10_10_AnOwnerSentInTheBody_IsIgnored()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var other = await RegisterAsync(_factory, "other");
        var id = await CreateIdAsync(owner.Client);

        var answer = await EditOkAsync(
            owner.Client, id, Body(name: "Renamed", extra: $"\"ownerParticipantId\": {JsonSerializer.Serialize(other.Sub)}"), 0);

        Assert.Equal(owner.Sub, answer.GetProperty("ownerParticipantId").GetString());
        Assert.Equal(owner.Sub, (await ListingAsync(_factory, id)).OwnerParticipantId);
        using var othersRead = await other.Client.GetAsync($"/artifacts/{id}");
        Assert.Equal(HttpStatusCode.NotFound, othersRead.StatusCode);
    }

    [Fact]
    public async Task T10_10_AnotherParticipantsEdit_Is404_AndNothingChanges()
    {
        var (_, buyer, id, _, offer) = await ListingWithAnOpenOfferAsync();
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(buyer.Client, id, Body(name: "Taken over"), Tag(0));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    [Fact]
    public async Task T10_10_AnEditOfARemovedListing_Is404()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await SetRemovedAsync(_factory, id);
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), Tag(0));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync(id));
    }

    // ---- T10-11: when an edit is allowed ----------------------------------------------------

    [Theory]
    [InlineData(ListingStatus.Active)]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    public async Task T10_11_ActivePausedAndHeldListings_CanBeEdited_AndKeepTheirStatus(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, status);

        var answer = await EditOkAsync(owner.Client, id, Body(name: "Renamed"), 0);

        Assert.Equal(status.ToString(), answer.GetProperty("status").GetString());
        var row = await ListingAsync(_factory, id);
        Assert.Equal(status, row.StoredStatus);
        Assert.Equal(1u, row.Version);
    }

    [Theory]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_11_ReservedAndCompletedListings_Are409WithTheReason_AndNothingChanges(ListingStatus status)
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        await SetStatusAsync(_factory, id, status);
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, Body(name: "Renamed"), Tag(0));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, $"This listing is {status} and cannot be edited.");
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    // ---- T10-12: what a material edit does to the offers --------------------------------

    [Fact]
    public async Task T10_12_AMaterialEdit_CancelsEveryOpenOffer_AndChangesNothingElseOnAnyOffer()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        // T13 (spec §17.2, rule 2): repeatable, so the accept below reserves nothing, the other
        // negotiations go on and the owner's edit at version 0 still matches.
        var id = await CreateIdAsync(owner.Client, Full.Replace("\"kind\": \"single\"", "\"kind\": \"repeatable\"", StringComparison.Ordinal));

        // Negotiation 1: Superseded, Declined, and two Open offers.
        var first = await StartIdAsync(buyer.Client, id);
        var superseded = await CreatedIdAsync(PlaceAsync(owner.Client, first, 100m));
        var declined = await CreatedIdAsync(CounterAsync(buyer.Client, superseded, 90m));
        await OkAsync(DeclineAsync(owner.Client, declined));
        var openFromBuyer = await CreatedIdAsync(PlaceAsync(buyer.Client, first, 95m));
        var openFromOwner = await CreatedIdAsync(PlaceAsync(owner.Client, first, 98m));

        // Negotiation 2: Accepted, and Cancelled by that accept. T13 (spec §17.2, rule 3): it is
        // Agreed, so a place after the accept is refused with row 4 and no offer is open in it.
        var second = await StartIdAsync(third.Client, id);
        var accepted = await CreatedIdAsync(PlaceAsync(owner.Client, second, 200m));
        var cancelledEarlier = await CreatedIdAsync(PlaceAsync(third.Client, second, 150m));
        await OkAsync(AcceptAsync(third.Client, accepted));
        using (var openFromThird = await PlaceAsync(third.Client, second, 160m))
            await NegotiationDealHelper.AssertRefusedAsync(openFromThird, NegotiationDealHelper.AgreedRefusal);

        // Negotiation 3: an Open offer that is soft-deleted (as an admin delete marks it). No
        // write touches a deleted row, so the cancel leaves it exactly as it is.
        var fourth = await RegisterAsync(_factory, "fourth");
        var deletedNegotiation = await StartIdAsync(fourth.Client, id);
        var deletedOpen = await CreatedIdAsync(PlaceAsync(fourth.Client, deletedNegotiation, 170m));
        Assert.Equal(1, await ReadAsync(_factory, db => db.Offers.Where(o => o.Id == deletedOpen)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.DeletedAt, DateTimeOffset.UtcNow))));

        // The owner's other listing, with an Open offer: the cancel is for the edited listing only.
        var otherListing = await CreateIdAsync(owner.Client, Full);
        var otherNegotiation = await StartIdAsync(buyer.Client, otherListing);
        var otherOpen = await CreatedIdAsync(PlaceAsync(buyer.Client, otherNegotiation, 99m));
        var otherBefore = RowOf(await OfferAsync(_factory, otherOpen));
        var otherListingBefore = await SnapshotAsync(otherListing);

        var open = new[] { openFromBuyer, openFromOwner };
        var untouched = new[] { superseded, declined, accepted, cancelledEarlier, deletedOpen };
        var before = (await OffersOfListingAsync(_factory, id)).ToDictionary(o => o.Id, RowOf);
        Assert.Equal(7, before.Count);
        Assert.All(open, o => Assert.Equal(OfferStatus.Open, before[o].Status));
        Assert.Equal(OfferStatus.Open, before[deletedOpen].Status);
        Assert.Equal(OfferStatus.Open, otherBefore.Status);
        var negotiationsBefore = await NegotiationRowsAsync(id);
        var editedFrom = DateTimeOffset.UtcNow.AddSeconds(-1);

        var answer = await EditOkAsync(owner.Client, id, With(b => Entity(b, 0)["name"] = "Gravel bike"), 0);

        Assert.Equal(1u, answer.GetProperty("contentVersion").GetUInt32());
        var listing = await ListingAsync(_factory, id);
        Assert.Equal(1u, listing.ContentVersion);
        Assert.Equal(1u, listing.Version);

        // The other listing and its open offer are exactly as they were.
        Assert.Equal(otherBefore, RowOf(await OfferAsync(_factory, otherOpen)));
        Assert.Equal(otherListingBefore, await SnapshotAsync(otherListing));

        var after = (await OffersOfListingAsync(_factory, id)).ToDictionary(o => o.Id, RowOf);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var offer in open)
        {
            // Byte for byte as sent; only the status, the version and the time of last change moved.
            Assert.Equal(before[offer].AsSent, after[offer].AsSent);
            Assert.Equal(OfferStatus.Cancelled, after[offer].Status);
            Assert.Equal(before[offer].Version + 1, after[offer].Version);
            Assert.NotNull(after[offer].UpdatedAt);
            Assert.True(after[offer].UpdatedAt >= editedFrom, "The time of last change is the edit's.");
        }

        foreach (var offer in untouched)
            Assert.Equal(before[offer], after[offer]);
        Assert.Equal(OfferStatus.Accepted, after[accepted].Status);
        Assert.Equal(2, await AcceptGrantCountAsync(_factory, accepted));

        // The negotiations stay as they were.
        Assert.Equal(negotiationsBefore, await NegotiationRowsAsync(id));

        // Both parties read the offers as Cancelled, in the negotiation and one by one. T13
        // (spec §17.2, rules 3 and 4): the second negotiation is Agreed, and its cancelled offer
        // is the one its accept cancelled.
        foreach (var (party, negotiation, status, offers) in new[]
                 {
                     (owner, first, "Open", new[] { openFromBuyer, openFromOwner }),
                     (buyer, first, "Open", new[] { openFromBuyer, openFromOwner }),
                     (owner, second, "Agreed", new[] { cancelledEarlier }),
                     (third, second, "Agreed", new[] { cancelledEarlier }),
                 })
        {
            using var read = await party.Client.GetAsync($"/negotiations/{negotiation}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var body = await JsonAsync(read);
            Assert.Equal(status, body.GetProperty("status").GetString());
            var statuses = body.GetProperty("offers").EnumerateArray()
                .ToDictionary(o => o.GetProperty("id").GetGuid(), o => o.GetProperty("status").GetString());
            foreach (var offer in offers)
            {
                Assert.Equal("Cancelled", statuses[offer]);
                using var one = await party.Client.GetAsync($"/offers/{offer}");
                Assert.Equal("Cancelled", (await JsonAsync(one)).GetProperty("status").GetString());
            }
        }

        // The parties place new offers, which record the new content version.
        var fresh = await CreatedIdAsync(PlaceAsync(buyer.Client, first, 97m));
        Assert.Equal(1u, (await OfferAsync(_factory, fresh)).ArtifactVersion);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, id);
    }

    // ---- T10-13: which fields are material, and how content is compared ------------------

    private enum Expect
    {
        Material,
        NotMaterial,
        NoChange
    }

    private static readonly Dictionary<string, (Expect Expect, Action<JsonObject> Change)> Changes = new()
    {
        // Material (spec §5.4): what the listing offers.
        ["an entity's name"] = (Expect.Material, b => Entity(b, 0)["name"] = "Gravel bike"),
        ["an entity's description"] = (Expect.Material, b => Entity(b, 1)["description"] = "Size L"),
        ["a property's name"] = (Expect.Material, b => Property(b, 0, 0)["name"] = "colour"),
        ["a property's type"] = (Expect.Material, b => Property(b, 0, 1)["type"] = "inch"),
        ["a property's value"] = (Expect.Material, b => Property(b, 1, 0)["value"] = "white"),
        ["a property added"] = (Expect.Material, b => Properties(b, 0).Add(Node("""{ "name": "gears", "type": "count", "value": "21" }"""))),
        ["a property removed"] = (Expect.Material, b => Properties(b, 1).RemoveAt(1)),
        ["a fact changed"] = (Expect.Material, b => Facts(b, 0)[0] = "Serviced in June"),
        ["a fact added"] = (Expect.Material, b => Facts(b, 1).Add("Comes with a bag")),
        ["a fact removed"] = (Expect.Material, b => Facts(b, 0).RemoveAt(0)),
        ["an entity's facts reordered"] = (Expect.Material, b => Swap(Facts(b, 0))),
        ["an entity added"] = (Expect.Material, b => List(b, "entities").Add(Node("""{ "name": "Lock", "description": "U-lock" }"""))),
        ["an entity removed"] = (Expect.Material, b => List(b, "entities").RemoveAt(1)),
        ["the intent"] = (Expect.Material, b => b["intent"] = "rent"),
        ["a value's amount"] = (Expect.Material, b => Value(b, 0)["amount"] = 460m),
        ["a value's amount, beyond rounding"] = (Expect.Material, b => Value(b, 0)["amount"] = 450.2501m),
        ["a value's currency"] = (Expect.Material, b => Value(b, 1)["currency"] = "GBP"),
        ["a value added"] = (Expect.Material, b => List(b, "values").Add(Node("""{ "amount": 600, "currency": "CAD" }"""))),
        ["a value removed"] = (Expect.Material, b => List(b, "values").RemoveAt(1)),

        // Not material: the edit moves the version only.
        ["the kind"] = (Expect.NotMaterial, b => b["kind"] = "repeatable"),
        ["the category"] = (Expect.NotMaterial, b => b["category"] = "vehicles"),
        ["the location's state"] = (Expect.NotMaterial, b => Location(b)["state"] = "OK"),
        ["the location's city"] = (Expect.NotMaterial, b => Location(b)["city"] = "Round Rock"),
        ["the location's ZIP"] = (Expect.NotMaterial, b => Location(b)["zip"] = "78702"),
        ["the location left out"] = (Expect.NotMaterial, b => b.Remove("location")),
        ["a free-text location"] = (Expect.NotMaterial, b => List(b, "locations")[0] = "Dallas"),
        ["the free-text locations reordered"] = (Expect.NotMaterial, b => Swap(List(b, "locations"))),
        ["a time period's end"] = (Expect.NotMaterial, b => Period(b, 0)["end"] = "2027-02-15T00:00:00+00:00"),
        ["a time period added"] = (Expect.NotMaterial, b => List(b, "timePeriods").Add(Node("""{ "start": "2027-06-01T00:00:00+00:00", "end": "2027-07-01T00:00:00+00:00" }"""))),
        ["a time period removed"] = (Expect.NotMaterial, b => List(b, "timePeriods").RemoveAt(0)),

        // No change at all: 200, nothing written.
        ["the entities reordered"] = (Expect.NoChange, b => Swap(List(b, "entities"))),
        ["an entity's properties reordered"] = (Expect.NoChange, b => Swap(Properties(b, 0))),
        ["the values reordered"] = (Expect.NoChange, b => Swap(List(b, "values"))),
        ["the time periods reordered"] = (Expect.NoChange, b => Swap(List(b, "timePeriods"))),
        ["a currency in lower case"] = (Expect.NoChange, b => Value(b, 0)["currency"] = "usd"),
        ["an amount with a fifth decimal place that rounds to it"] = (Expect.NoChange, b => Value(b, 0)["amount"] = 450.25004m),
        ["an amount with trailing zeros"] = (Expect.NoChange, b => Value(b, 1)["amount"] = 410.0000m),
        ["the kind in upper case"] = (Expect.NoChange, b => b["kind"] = "SINGLE"),
        ["the category in upper case"] = (Expect.NoChange, b => b["category"] = "Goods"),
        ["the state in lower case, the city with spaces"] = (Expect.NoChange, b =>
        {
            Location(b)["state"] = "tx";
            Location(b)["city"] = "  Austin ";
        }),
        ["a time period in another offset"] = (Expect.NoChange, b => Period(b, 1)["start"] = "2027-02-28T19:00:00-05:00"),
        ["everything reordered at once"] = (Expect.NoChange, b =>
        {
            Swap(List(b, "entities"));
            Swap(Properties(b, 0));
            Swap(Properties(b, 1));
            Swap(List(b, "values"));
            Swap(List(b, "timePeriods"));
        }),
    };

    public static TheoryData<string> MaterialChanges => Named(Expect.Material);

    public static TheoryData<string> ChangesThatAreNotMaterial => Named(Expect.NotMaterial);

    public static TheoryData<string> NoChanges => Named(Expect.NoChange);

    [Theory]
    [MemberData(nameof(MaterialChanges))]
    public async Task T10_13_EachMaterialField_ChangedAlone_CancelsTheOpenOffers(string change)
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();

        var answer = await EditOkAsync(owner.Client, id, With(Changes[change].Change), 0);

        Assert.Equal(1u, answer.GetProperty("version").GetUInt32());
        Assert.Equal(1u, answer.GetProperty("contentVersion").GetUInt32());
        var stored = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Cancelled, stored.Status);
        Assert.Equal(1u, stored.Version);
        Assert.Equal(1u, (await ListingAsync(_factory, id)).ContentVersion);
    }

    [Theory]
    [MemberData(nameof(ChangesThatAreNotMaterial))]
    public async Task T10_13_EachFieldThatIsNotMaterial_ChangedAlone_CancelsNothing_AndMovesOnlyTheVersion(string change)
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();

        var answer = await EditOkAsync(owner.Client, id, With(Changes[change].Change), 0);

        Assert.Equal(1u, answer.GetProperty("version").GetUInt32());
        Assert.Equal(0u, answer.GetProperty("contentVersion").GetUInt32());
        var stored = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Open, stored.Status);
        Assert.Equal(0u, stored.Version);
        Assert.Null(stored.UpdatedAt);
        var listing = await ListingAsync(_factory, id);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(0u, listing.ContentVersion);
        Assert.NotNull(listing.UpdatedAt);
    }

    [Theory]
    [MemberData(nameof(NoChanges))]
    public async Task T10_13_TheSameContent_InAnotherOrderOrSpelling_IsNoChange_200_NothingWritten(string change)
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, With(Changes[change].Change), Tag(0));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Tag(0), response.Headers.ETag?.Tag);
        Assert.Equal(before, await SnapshotAsync(id));
        var stored = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Open, stored.Status);
        Assert.Equal(0u, stored.Version);
    }

    // PostgreSQL keeps 4 decimal places and rounds; SQLite keeps every digit sent. Both sides
    // are rounded before they are compared, so the answer is the same on both.
    [Fact]
    public async Task T10_13_AnAmountStoredFromFiveDecimalPlaces_ComparesTheSame_OnEitherDatabase()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client, With(b => Value(b, 0)["amount"] = 10.12345m));
        var negotiation = await StartIdAsync(buyer.Client, id);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 10m));

        foreach (var same in new[] { 10.12345m, 10.1235m, 10.12346m, 10.123450m })
        {
            using var response = await EditAsync(owner.Client, id, With(b => Value(b, 0)["amount"] = same), Tag(0));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(Tag(0), response.Headers.ETag?.Tag);
        }

        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);

        // 10.12355 rounds to 10.1236: another amount.
        var answer = await EditOkAsync(owner.Client, id, With(b => Value(b, 0)["amount"] = 10.12355m), 0);
        Assert.Equal(1u, answer.GetProperty("contentVersion").GetUInt32());
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, offer)).Status);
    }

    // ---- T10-14: each offer records the content version ------------------------------------

    [Fact]
    public async Task T10_14_PlacingAndCountering_RecordTheContentVersion_AndAfterAMaterialEdit_TheNewOne()
    {
        var (owner, buyer, id, negotiation, placed) = await ListingWithAnOpenOfferAsync();
        Assert.Equal(0u, (await OfferAsync(_factory, placed)).ArtifactVersion);
        var countered = await CreatedIdAsync(CounterAsync(owner.Client, placed, 480m));
        Assert.Equal(0u, (await OfferAsync(_factory, countered)).ArtifactVersion);

        await EditOkAsync(owner.Client, id, With(b => b["intent"] = "rent"), 0);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, countered)).Status);

        // An edit that is not material leaves the content version as it was.
        var notMaterial = await EditOkAsync(owner.Client, id, With(b =>
        {
            b["intent"] = "rent";
            b["category"] = "vehicles";
        }), 1);
        Assert.Equal(2u, notMaterial.GetProperty("version").GetUInt32());
        Assert.Equal(1u, notMaterial.GetProperty("contentVersion").GetUInt32());

        var placedAgain = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 470m));
        Assert.Equal(1u, (await OfferAsync(_factory, placedAgain)).ArtifactVersion);
        var counteredAgain = await CreatedIdAsync(CounterAsync(owner.Client, placedAgain, 475m));
        Assert.Equal(1u, (await OfferAsync(_factory, counteredAgain)).ArtifactVersion);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, id);
    }

    // Offers made before T10, or by the previous release during a rollback, carry no version.
    [Fact]
    public async Task T10_14_AnOpenOfferWithNoVersion_IsCancelledByAMaterialEdit_AndNotByAnotherEdit()
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        await ReadAsync(_factory, db => db.Offers.Where(o => o.Id == offer)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.ArtifactVersion, (uint?)null)));

        await EditOkAsync(owner.Client, id, With(b => b["kind"] = "repeatable"), 0);
        var kept = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Open, kept.Status);
        Assert.Null(kept.ArtifactVersion);

        await EditOkAsync(owner.Client, id, With(b => b["intent"] = "rent"), 1);
        var cancelled = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Cancelled, cancelled.Status);
        Assert.Null(cancelled.ArtifactVersion);
    }

    // Spec §5.8: the version an offer records is not in the offer's answers in T10.
    [Fact]
    public async Task T10_14_TheRecordedVersion_IsNotInTheOffersAnswers()
    {
        var (owner, buyer, _, negotiation, offer) = await ListingWithAnOpenOfferAsync();

        using var one = await buyer.Client.GetAsync($"/offers/{offer}");
        using var all = await owner.Client.GetAsync($"/negotiations/{negotiation}");

        Assert.DoesNotContain("artifactVersion", await one.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("artifactVersion", await all.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    // ---- T10-15: an edit that changes nothing ----------------------------------------------

    [Fact]
    public async Task T10_15_AnEditThatChangesNothing_Is200_WithTheVersionAndTimeUnchanged_AndNoOfferTouched()
    {
        var (owner, _, id, _, offer) = await ListingWithAnOpenOfferAsync();
        var before = await SnapshotAsync(id);

        using var response = await EditAsync(owner.Client, id, Full, Tag(0));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Tag(0), response.Headers.ETag?.Tag);
        var answer = await JsonAsync(response);
        Assert.Equal(0u, answer.GetProperty("version").GetUInt32());
        Assert.Equal(before, await SnapshotAsync(id));
        Assert.Null((await ListingAsync(_factory, id)).UpdatedAt);
        var stored = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Open, stored.Status);
        Assert.Equal(0u, stored.Version);
    }

    // ---- T10-16: the operator's edit is not the owner's edit (spec §5.10) -----------------

    [Fact]
    public async Task T10_16_TheAdminConsolesEditOfAName_CancelsNoOffer_AndLeavesTheContentVersion()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, id);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 300m));
        var session = await AdminSessionAsync(_factory);
        var token = await AdminETagAsync(_factory, session, id);

        using var rename = await AdminRenameAsync(_factory, session, id, "Corrected by the operator", token);

        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var listing = await ListingWithContentAsync(_factory, id);
        Assert.Equal("Corrected by the operator", listing.Entities.Single().Name);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(0u, listing.ContentVersion);
        var stored = await OfferAsync(_factory, offer);
        Assert.Equal(OfferStatus.Open, stored.Status);
        Assert.Equal(0u, stored.Version);
        Assert.Null(stored.UpdatedAt);

        // The owner's edit page is stale after it, and an offer made now records the same content version.
        using var stale = await EditAsync(owner.Client, id, Body(name: "The owner's name"), Tag(0));
        await AssertErrorAsync(stale, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
        var later = await CreatedIdAsync(CounterAsync(owner.Client, offer, 310m));
        Assert.Equal(0u, (await OfferAsync(_factory, later)).ArtifactVersion);
    }

    // ---- The content replace needs the edit's transaction ---------------------------------------

    // The replace deletes the old content rows at once and leaves the new ones to the next save,
    // so it runs only inside a transaction, the edit's. Outside one it refuses before it deletes.
    [Fact]
    public async Task TheContentReplace_OutsideATransaction_IsRefused_AndDeletesNothing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client, Full);
        var rows = await ContentRowIdsAsync(_factory, id);

        await ReadAsync(_factory, async db =>
        {
            var listings = new ArtifactRepository(db);
            var listing = await listings.GetByIdForOwnerAsync(id, owner.Sub);
            Assert.NotNull(listing);
            Assert.Null(db.Database.CurrentTransaction);
            var content = new ListingContent([SubjectEntity.Create("Another item", "d")], "sell");

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => listings.ReplaceContentAsync(listing, content, DateTimeOffset.UtcNow));
            return 0;
        });

        Assert.Equal(rows, await ContentRowIdsAsync(_factory, id));
        var row = await ListingAsync(_factory, id);
        Assert.Equal(0u, row.Version);
        Assert.Equal(0u, row.ContentVersion);
    }

    // ---- harness ---------------------------------------------------------------------------------

    /// <summary>An owner's listing (<see cref="Full"/>), a negotiation with a buyer, and the buyer's open offer.</summary>
    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Id, Guid Negotiation, Guid Offer)> ListingWithAnOpenOfferAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client, Full);
        var negotiation = await StartIdAsync(buyer.Client, id);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 440m));
        return (owner, buyer, id, negotiation, offer);
    }

    /// <summary>The listing row and its content rows as stored, as one comparable string.</summary>
    private async Task<string> SnapshotAsync(Guid id)
    {
        var row = await ReadAsync(_factory, db => db.Artifacts.AsNoTracking().IgnoreQueryFilters().SingleAsync(a => a.Id == id));
        return string.Join(
            '|',
            row.OwnerParticipantId,
            row.Intent,
            row.Version,
            row.ContentVersion,
            row.StoredStatus,
            row.Kind,
            row.Category,
            row.LocationState ?? "-",
            row.LocationCity ?? "-",
            row.LocationZip ?? "-",
            string.Join(',', row.Locations),
            row.UpdatedAt?.UtcTicks.ToString() ?? "-",
            row.DeletedAt?.UtcTicks.ToString() ?? "-",
            await ContentRowIdsAsync(_factory, id));
    }

    private Task<string> NegotiationRowsAsync(Guid artifactId)
        => ReadAsync(_factory, async db => string.Join(
            ',',
            (await db.Negotiations.AsNoTracking().Where(n => n.ArtifactId == artifactId).OrderBy(n => n.Id).ToListAsync())
            .Select(n => $"{n.Id:N}:{n.Status}:{n.Version}:{n.UpdatedAt?.UtcTicks}:{n.DeletedAt?.UtcTicks}")));

    private async Task AssertLargestReadBackAsync(ListingParty owner, Guid id, string intent, string currency, decimal largest)
    {
        using var read = await owner.Client.GetAsync($"/artifacts/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var body = await JsonAsync(read);
        Assert.Equal(intent, body.GetProperty("intent").GetString());
        var values = body.GetProperty("values").EnumerateArray()
            .ToDictionary(v => v.GetProperty("currency").GetString()!, v => v.GetProperty("amount").GetDecimal());
        Assert.Equal(largest, values["USD"]);
        Assert.Equal(410m, values[currency]);
    }

    private static void AssertReplacement(JsonElement body, string owner, Guid id)
    {
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(owner, body.GetProperty("ownerParticipantId").GetString());
        Assert.Equal("Active", body.GetProperty("status").GetString());
        var entity = Assert.Single(body.GetProperty("entities").EnumerateArray());
        Assert.Equal("Sofa", entity.GetProperty("name").GetString());
        Assert.Equal("Three seats", entity.GetProperty("description").GetString());
        var property = Assert.Single(entity.GetProperty("properties").EnumerateArray());
        Assert.Equal(("fabric", "string", "linen"),
            (property.GetProperty("name").GetString(), property.GetProperty("type").GetString(), property.GetProperty("value").GetString()));
        Assert.Equal(["No pets"], entity.GetProperty("facts").EnumerateArray().Select(f => f.GetString()).ToArray());
        Assert.Equal("rent", body.GetProperty("intent").GetString());
        var value = Assert.Single(body.GetProperty("values").EnumerateArray());
        Assert.Equal(1200.5m, value.GetProperty("amount").GetDecimal());
        Assert.Equal("CAD", value.GetProperty("currency").GetString());
        Assert.Equal(["Downtown"], body.GetProperty("locations").EnumerateArray().Select(l => l.GetString()).ToArray());
        var period = Assert.Single(body.GetProperty("timePeriods").EnumerateArray());
        Assert.Equal(new DateTimeOffset(2028, 5, 1, 0, 0, 0, TimeSpan.Zero), period.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(new DateTimeOffset(2028, 6, 1, 0, 0, 0, TimeSpan.Zero), period.GetProperty("end").GetDateTimeOffset());
        Assert.Equal("repeatable", body.GetProperty("kind").GetString());
        Assert.Equal("property", body.GetProperty("category").GetString());
        var location = body.GetProperty("location");
        Assert.Equal(("CA", "San Diego", "92101"),
            (location.GetProperty("state").GetString(), location.GetProperty("city").GetString(), location.GetProperty("zip").GetString()));
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(error, body.GetProperty("error").GetString());
        Assert.Single(body.EnumerateObject());
    }

    private static async Task AssertValidationAsync(HttpResponseMessage response, string message)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors").GetProperty("errors")
            .EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains(message, errors);
    }

    private static TheoryData<string> Named(Expect expect)
    {
        var data = new TheoryData<string>();
        foreach (var (name, change) in Changes)
        {
            if (change.Expect == expect)
                data.Add(name);
        }

        return data;
    }

    /// <summary><see cref="Full"/>, changed.</summary>
    private static string With(Action<JsonObject> change)
    {
        var body = JsonNode.Parse(Full)!.AsObject();
        change(body);
        return body.ToJsonString();
    }

    private static JsonNode Node(string json) => JsonNode.Parse(json)!;

    private static JsonArray List(JsonObject body, string name) => body[name]!.AsArray();

    private static JsonObject Entity(JsonObject body, int i) => List(body, "entities")[i]!.AsObject();

    private static JsonArray Properties(JsonObject body, int entity) => Entity(body, entity)["properties"]!.AsArray();

    private static JsonObject Property(JsonObject body, int entity, int i) => Properties(body, entity)[i]!.AsObject();

    private static JsonArray Facts(JsonObject body, int entity) => Entity(body, entity)["facts"]!.AsArray();

    private static JsonObject Value(JsonObject body, int i) => List(body, "values")[i]!.AsObject();

    private static JsonObject Period(JsonObject body, int i) => List(body, "timePeriods")[i]!.AsObject();

    private static JsonObject Location(JsonObject body) => body["location"]!.AsObject();

    private static void Swap(JsonArray list)
    {
        var first = list[0]!.DeepClone();
        list[0] = list[1]!.DeepClone();
        list[1] = first;
    }
}
