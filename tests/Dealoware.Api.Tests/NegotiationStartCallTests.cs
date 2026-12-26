using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §3 and §4 (T12-01 to T12-04): the start from a listing. The answer and what is
/// stored; the retired fields, refused every way JSON can send them; the body's checks, which
/// send nothing to the database beyond sign-in; and the listing that is not there. Runs on
/// SQLite, and on PostgreSQL in CI's PostgreSQL job (its filter names every NegotiationStart
/// class), where the null character must not reach the database.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartCallTests
{
    private const string Owner = "counterpartyParticipantId";
    private const string OtherIntent = "counterpartyIntent";

    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationStartCallTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T12-01: the answer, and what is stored ----

    [Fact]
    public async Task T12_01_ANonOwnerStartsOnASellListing_WithBuy_Is201_CallerPartyA_OwnerPartyB()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var before = await ListingAsync(_factory, listing);
        var startsAt = new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.FromHours(-5));
        var endsAt = startsAt.AddDays(7);
        var sent = DateTimeOffset.UtcNow;

        using var response = await StartAsync(buyer.Client, listing, "buy", startsAt, endsAt);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"/negotiations/{id}", response.Headers.Location!.OriginalString);

        // Every field of spec §3.4, and no other.
        Assert.Equal(
            ["artifactId", "createdAt", "endsAt", "id", "identitySealed", "offers", "partyAIntent", "partyAParticipantId", "partyBIntent", "partyBParticipantId", "startsAt", "status"],
            body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(listing, body.GetProperty("artifactId").GetGuid());
        Assert.Equal(buyer.Sub, body.GetProperty("partyAParticipantId").GetString());
        Assert.Equal(owner.Sub, body.GetProperty("partyBParticipantId").GetString());
        Assert.Equal("buy", body.GetProperty("partyAIntent").GetString());
        Assert.Equal("sell", body.GetProperty("partyBIntent").GetString());
        Assert.Equal("Open", body.GetProperty("status").GetString());
        Assert.Equal(startsAt.ToUniversalTime(), body.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(TimeSpan.Zero, body.GetProperty("startsAt").GetDateTimeOffset().Offset);
        Assert.Equal(endsAt.ToUniversalTime(), body.GetProperty("endsAt").GetDateTimeOffset());
        var createdAt = body.GetProperty("createdAt").GetDateTimeOffset();
        Assert.InRange(createdAt, sent.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.True(body.GetProperty("identitySealed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("offers").ValueKind);

        // The stored row: spec §3.6.
        var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.ArtifactId == listing));
        Assert.Equal(id, row.Id);
        Assert.Equal(buyer.Sub, row.PartyAParticipantId);
        Assert.Equal(owner.Sub, row.PartyBParticipantId);
        Assert.Equal("buy", row.PartyAIntent);
        Assert.Equal("sell", row.PartyBIntent);
        Assert.Equal(NegotiationStatus.Open, row.Status);
        Assert.Equal(startsAt.ToUniversalTime(), row.StartsAt);
        Assert.Equal(endsAt.ToUniversalTime(), row.EndsAt);
        Assert.Equal(0u, row.Version);
        Assert.Null(row.UpdatedAt);
        Assert.Null(row.DeletedAt);

        // The listing row is not changed: the claim sets a column to itself.
        var after = await ListingAsync(_factory, listing);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(ListingStatus.Active, after.StoredStatus);
    }

    // ---- T12-02: the retired fields (decision 79) ----

    /// <summary>
    /// The retired members, as JSON text, with the names of row 2's keys each must give. The
    /// placeholders <c>{owner}</c>, <c>{third}</c> and <c>{self}</c> are the participants' IDs.
    /// </summary>
    public static TheoryData<string, string[]> RetiredMembers => new()
    {
        { "\"counterpartyParticipantId\": \"{owner}\"", [Owner] },
        { "\"counterpartyParticipantId\": \"{third}\"", [Owner] },
        { "\"counterpartyParticipantId\": \"{self}\"", [Owner] },
        { "\"counterpartyParticipantId\": \"\"", [Owner] },
        { "\"counterpartyIntent\": \"sell\"", [OtherIntent] },
        { "\"counterpartyIntent\": \"\"", [OtherIntent] },
        { "\"counterpartyParticipantId\": \"{owner}\", \"counterpartyIntent\": \"sell\"", [Owner, OtherIntent] },
        { "\"CounterpartyParticipantId\": \"{owner}\"", [Owner] },
        { "\"COUNTERPARTYPARTICIPANTID\": \"{owner}\"", [Owner] },
        { "\"CounterPartyIntent\": \"sell\"", [OtherIntent] },
        { "\"counterpartyParticipantId\": 42", [Owner] },
        { "\"counterpartyParticipantId\": true", [Owner] },
        { "\"counterpartyParticipantId\": { \"id\": \"{owner}\" }", [Owner] },
        { "\"counterpartyParticipantId\": [ \"{owner}\" ]", [Owner] },
        { "\"counterpartyIntent\": 7.5", [OtherIntent] },
        { "\"counterpartyIntent\": false", [OtherIntent] },
        { "\"counterpartyIntent\": { \"word\": \"sell\" }", [OtherIntent] },
        { "\"counterpartyIntent\": [ ]", [OtherIntent] },
        { "\"counterpartyParticipantId\": 1, \"counterpartyIntent\": null", [Owner] },
    };

    [Theory]
    [MemberData(nameof(RetiredMembers))]
    public async Task T12_02_ARetiredField_WithAnyValueButNull_Is400Row2_UnderItsOwnName_AndNothingIsStored(string members, string[] keys)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        var listing = await CreateIdAsync(owner.Client);
        var json = StartBody(listing, "buy", Fill(members, owner, third, buyer));

        using var response = await PostJsonAsync(buyer.Client, "/negotiations", json);

        await AssertValidationAsync(response, keys.Select(k => (k, new[] { NegotiationEndpoints.RetiredField })).ToArray());
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_02_TheRetiredFieldsSetToNull_AreTreatedAsLeftOut_201()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        using var response = await PostJsonAsync(
            buyer.Client, "/negotiations", StartBody(listing, "buy", "\"counterpartyParticipantId\": null, \"counterpartyIntent\": null"));

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(owner.Sub, JsonDocument.Parse(text).RootElement.GetProperty("partyBParticipantId").GetString());
    }

    [Fact]
    public async Task T12_02_WithoutSignIn_ARetiredField_Is401_Not400()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var listing = await CreateIdAsync(owner.Client);
        using var anonymous = _factory.CreateClient();

        using var response = await PostJsonAsync(
            anonymous, "/negotiations", StartBody(listing, "buy", $"\"counterpartyParticipantId\": {JsonSerializer.Serialize(owner.Sub)}"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_02_WithAMissingListing_ARetiredField_Is400_Not404()
    {
        var buyer = await RegisterAsync(_factory, "buyer");

        using var response = await PostJsonAsync(
            buyer.Client, "/negotiations", StartBody(Guid.NewGuid(), "buy", "\"counterpartyIntent\": \"sell\""));

        await AssertValidationAsync(response, (OtherIntent, [NegotiationEndpoints.RetiredField]));
    }

    // ---- T12-03: the body (spec §3.5 rows 3 to 6, §4) ----

    public static TheoryData<string, string> IntentRefusals => new()
    {
        { "\"callerIntent\": \"\"", NegotiationEndpoints.CallerIntentRequired },
        { "\"callerIntent\": \"   \"", NegotiationEndpoints.CallerIntentRequired },
        { "\"callerIntent\": null", NegotiationEndpoints.CallerIntentRequired },
        { "", NegotiationEndpoints.CallerIntentRequired },
        { "\"callerIntent\": \"bu\\u0000y\"", NegotiationEndpoints.CallerIntentNullCharacter },
        { "\"callerIntent\": \" buy\\u0000 \"", NegotiationEndpoints.CallerIntentNullCharacter },
        { $"\"callerIntent\": \" {new string('b', 51)} \"", NegotiationEndpoints.CallerIntentTooLong },
    };

    [Theory]
    [MemberData(nameof(IntentRefusals))]
    public async Task T12_03_ABadCallerIntent_Is400_UnderCallerIntent_SendsNothingToTheDatabase_AndStoresNothing(string member, string message)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body(intent: "barter"));
        var json = $$"""{ "artifactId": "{{listing}}"{{(member.Length == 0 ? "" : ", " + member)}} }""";

        _factory.CommandCounter.Reset();
        using var response = await PostJsonAsync(buyer.Client, "/negotiations", json);

        await AssertValidationAsync(response, (NegotiationEndpoints.CallerIntentField, [message]));
        AssertOnlySignInStatements();
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_03_ANullCharacterAndTooLong_AreBothReported()
    {
        var buyer = await RegisterAsync(_factory, "buyer");
        var json = $$"""{ "artifactId": "{{Guid.NewGuid()}}", "callerIntent": "{{new string('x', 50)}}\u0000" }""";

        using var response = await PostJsonAsync(buyer.Client, "/negotiations", json);

        await AssertValidationAsync(
            response,
            (NegotiationEndpoints.CallerIntentField, [NegotiationEndpoints.CallerIntentNullCharacter, NegotiationEndpoints.CallerIntentTooLong]));
    }

    // Only U+0000 is refused (spec §4.1, rule 2). U+0085 is white space, but inside it stays.
    // The listing's intent is not in the table, so the caller's own intent is taken as given.
    public static TheoryData<string, string> AcceptedIntents => new()
    {
        { "\"b\\u0007uy\"", "b\u0007uy" },
        { "\"b\\u0085uy\"", "b\u0085uy" },
        { $"\"  {new string('a', 50)} \"", new string('a', 50) },
        { "\"call 555 0100\"", "call 555 0100" },
        // An email address, a link or a phone number is refused since T61 (NegotiationStartFieldCheckTests).
        { "\"swap @ the market\"", "swap @ the market" },
        { "\"trade-in\"", "trade-in" },
        { "\"Trade In \"", "trade in" },
    };

    [Theory]
    [MemberData(nameof(AcceptedIntents))]
    public async Task T12_03_AnyOtherCallerIntent_OfUpTo50Characters_IsTaken_OnAListingWhoseIntentIsNotInTheTable(string sent, string stored)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body(intent: "barter"));

        using var response = await PostJsonAsync(
            buyer.Client, "/negotiations", $$"""{ "artifactId": "{{listing}}", "callerIntent": {{sent}} }""");

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(stored, JsonDocument.Parse(text).RootElement.GetProperty("partyAIntent").GetString());
        var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.ArtifactId == listing));
        Assert.Equal(stored, row.PartyAIntent);
        Assert.Equal("barter", row.PartyBIntent);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task T12_03_EndsAtNotAfterStartsAt_Is400Row6_SendsNothingToTheDatabase(int minutes)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var startsAt = DateTimeOffset.UtcNow.AddDays(1);

        _factory.CommandCounter.Reset();
        using var response = await StartAsync(buyer.Client, listing, "buy", startsAt, startsAt.AddMinutes(minutes));

        await AssertValidationAsync(response, ("errors", [NegotiationEndpoints.EndsNotAfterStarts]));
        AssertOnlySignInStatements();
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_03_ABlankIntentAndABadTime_AreOne400WithBoth()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var startsAt = DateTimeOffset.UtcNow.AddDays(1);

        _factory.CommandCounter.Reset();
        using var response = await StartAsync(buyer.Client, listing, " ", startsAt, startsAt.AddHours(-1));

        await AssertValidationAsync(
            response,
            (NegotiationEndpoints.CallerIntentField, [NegotiationEndpoints.CallerIntentRequired]),
            ("errors", [NegotiationEndpoints.EndsNotAfterStarts]));
        AssertOnlySignInStatements();
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // Row 2 comes before rows 3 to 6, and sends nothing to the database either.
    [Fact]
    public async Task T12_03_ARetiredFieldWithABadBody_IsRow2Alone_AndSendsNothingToTheDatabase()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        _factory.CommandCounter.Reset();
        using var response = await PostJsonAsync(
            buyer.Client, "/negotiations", $$"""{ "artifactId": "{{listing}}", "callerIntent": " ", "counterpartyIntent": "sell" }""");

        await AssertValidationAsync(response, (OtherIntent, [NegotiationEndpoints.RetiredField]));
        AssertOnlySignInStatements();
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public void T12_03_TheMessages_AreTheSpecsWords()
    {
        Assert.Equal(
            "This field is retired. A negotiation starts from a listing: send artifactId and callerIntent, and startsAt and endsAt if you want them. The listing's owner is the other party, with the listing's intent.",
            NegotiationEndpoints.RetiredField);
        Assert.Equal("callerIntent is required: your own intent, such as buy.", NegotiationEndpoints.CallerIntentRequired);
        Assert.Equal("callerIntent must not contain the null character (U+0000).", NegotiationEndpoints.CallerIntentNullCharacter);
        Assert.Equal("callerIntent must be at most 50 characters.", NegotiationEndpoints.CallerIntentTooLong);
        Assert.Equal("EndsAt must be after StartsAt", NegotiationEndpoints.EndsNotAfterStarts);
        Assert.Equal("Artifact not found", NegotiationEndpoints.ArtifactNotFound);
        Assert.Equal("This listing is not taking new negotiations.", NegotiationEndpoints.ListingNotTakingNegotiations);
        Assert.Equal("You cannot start a negotiation on your own listing.", NegotiationEndpoints.OwnListing);
        Assert.Equal("You already have an open negotiation on this listing.", NegotiationEndpoints.LiveNegotiationExists);
        Assert.Equal("callerIntent", NegotiationEndpoints.CallerIntentField);
    }

    // ---- T12-04: the listing that is not there (row 7) ----

    [Fact]
    public async Task T12_04_NoListingWithTheId_Is404()
    {
        var buyer = await RegisterAsync(_factory, "buyer");

        _factory.CommandCounter.Reset();
        using var response = await StartAsync(buyer.Client, Guid.NewGuid());

        await AssertErrorAsync(response, HttpStatusCode.NotFound, NegotiationEndpoints.ArtifactNotFound);
        // Row 7 is the first check that reads the listing (and so the statement check of rows
        // 2 to 6 above can see one).
        Assert.Contains(_factory.CommandCounter.Statements, s => s.Contains("Artifacts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T12_04_TheEmptyGuid_AndAListingLeftOut_Are404()
    {
        var buyer = await RegisterAsync(_factory, "buyer");

        using (var empty = await StartAsync(buyer.Client, Guid.Empty))
            await AssertErrorAsync(empty, HttpStatusCode.NotFound, NegotiationEndpoints.ArtifactNotFound);

        using var leftOut = await PostJsonAsync(buyer.Client, "/negotiations", """{ "callerIntent": "buy" }""");
        await AssertErrorAsync(leftOut, HttpStatusCode.NotFound, NegotiationEndpoints.ArtifactNotFound);
    }

    [Fact]
    public async Task T12_04_ARemovedListing_Is404_AndNothingIsStored()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await SetRemovedAsync(_factory, listing);

        using var response = await StartAsync(buyer.Client, listing);

        await AssertErrorAsync(response, HttpStatusCode.NotFound, NegotiationEndpoints.ArtifactNotFound);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // ---- Support ----

    private static string StartBody(Guid listing, string callerIntent, string extra)
        => $$"""{ "artifactId": "{{listing}}", "callerIntent": {{JsonSerializer.Serialize(callerIntent)}}, {{extra}} }""";

    private static string Fill(string members, ListingParty owner, ListingParty third, ListingParty self)
        => members
            .Replace("{owner}", owner.Sub, StringComparison.Ordinal)
            .Replace("{third}", third.Sub, StringComparison.Ordinal)
            .Replace("{self}", self.Sub, StringComparison.Ordinal);

    /// <summary>
    /// Rows 1 to 6 send nothing to the database beyond sign-in (spec §3.3, rule 2): statements
    /// were sent, the sign-in's own, and none reads a listing, a negotiation or an offer.
    /// </summary>
    private void AssertOnlySignInStatements()
    {
        var statements = _factory.CommandCounter.Statements;
        Assert.NotEmpty(statements); // the sign-in's own reads
        Assert.DoesNotContain(statements, s =>
            s.Contains("Artifacts", StringComparison.Ordinal)
            || s.Contains("Negotiations", StringComparison.Ordinal)
            || s.Contains("Offers", StringComparison.Ordinal));
    }
}
