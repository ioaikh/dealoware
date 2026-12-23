using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21a (task document 2.2, 2.7, 2.8, 3.1 to 3.4): the guardrails of an original, on both
/// databases (the PostgreSQL CI job runs this class by name). T21-01 to T21-06, T21-09, and the
/// originals' part of T21-18: each write asks the policy for Write before it writes.
/// </summary>
[Collection("WebAppTests")]
public class StrategyGuardrailTests
{
    private static readonly DateTimeOffset Future = new(2031, 1, 31, 10, 0, 0, TimeSpan.FromHours(2));

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyGuardrailTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> OwnerAsync() => ListingTestHarness.RegisterAsync(_factory, "strategy-owner");

    // T62 (task document 2.14): an original keeps its end time as a duration, never a date.
    private static string AllEight(long endsAfterMinutes = 10_080) => $$"""
        {
          "name": "TEST bikes",
          "strategyBody": "Open at the asking price.",
          "guardrails": {
            "lowestValue": 80,
            "highestValue": 120.5,
            "currency": "usd",
            "maxRounds": 6,
            "endsAfterMinutes": {{endsAfterMinutes}},
            "acceptNeedsOwner": false,
            "acceptedTerms": ["Pick-up only", "  Cash on collection "],
            "stricterAfterDeal": true
          }
        }
        """;

    // ---- T21-01 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_01_CreateWithAllEight_StoredAndAnsweredNested_CurrencyUpperCased_TermsAsSentTrimmed_Version0_NoCopies()
    {
        var owner = await OwnerAsync();

        var created = await CreateAsync(owner.Client, AllEight());
        var id = created.GetProperty("id").GetGuid();

        foreach (var answer in new[] { created, await GetAsync(owner.Client, id) })
        {
            Assert.Equal(0u, answer.GetProperty("version").GetUInt32());
            Assert.Equal(0, answer.GetProperty("copies").GetArrayLength());
            var g = answer.GetProperty("guardrails");
            Assert.Equal(OriginalGuardrailMembers, g.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(80m, g.GetProperty("lowestValue").GetDecimal());
            Assert.Equal(120.5m, g.GetProperty("highestValue").GetDecimal());
            Assert.Equal("USD", g.GetProperty("currency").GetString());
            Assert.Equal(6, g.GetProperty("maxRounds").GetInt32());
            Assert.Equal(10_080, g.GetProperty("endsAfterMinutes").GetInt32());
            Assert.Equal(0, g.GetProperty("noLimit").GetArrayLength());
            Assert.False(g.GetProperty("acceptNeedsOwner").GetBoolean());
            Assert.Equal(["Pick-up only", "Cash on collection"], g.GetProperty("acceptedTerms").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.True(g.GetProperty("stricterAfterDeal").GetBoolean());
        }

        var stored = await StoredAsync(_factory, id);
        Assert.NotNull(stored);
        Assert.Equal(80m, stored.LowestValue);
        Assert.Equal(120.5m, stored.HighestValue);
        Assert.Equal("USD", stored.Currency);
        Assert.Equal(6, stored.MaxRounds);
        Assert.Null(stored.LatestEndAt);
        Assert.Equal(10_080, stored.EndsAfterMinutes);
        Assert.Equal(0, stored.NoLimitDefaults);
        Assert.False(stored.AcceptNeedsOwner);
        Assert.True(stored.StricterAfterDeal);
        Assert.Equal(["Pick-up only", "Cash on collection"], stored.Guardrails.AcceptedTerms.Entries);
        Assert.Equal(0u, stored.Version);
    }

    // A term padded with a great many spaces (within the 1 MiB body) is stored trimmed: the
    // 2,000-character bound holds on what is stored.
    [Fact]
    public async Task T21_01_ATermPaddedWithSpaces_IsStoredAndAnsweredTrimmed()
    {
        var owner = await OwnerAsync();
        var term = new string('x', 2000);
        var padded = new string(' ', 400_000) + term + new string(' ', 400_000);

        var created = await CreateAsync(owner.Client, JsonSerializer.Serialize(new { name = "TEST padded", guardrails = new { acceptedTerms = new[] { padded } } }));

        Assert.Equal(term, created.GetProperty("guardrails").GetProperty("acceptedTerms")[0].GetString());
        var stored = await StoredAsync(_factory, created.GetProperty("id").GetGuid());
        Assert.Equal([term], stored!.Guardrails.AcceptedTerms.Entries);
        Assert.True(stored.AcceptedTermsJson!.Length <= 2004);
    }

    // The times in a write's answer are the ones a later read gives: cut to the microsecond, as
    // PostgreSQL keeps them, before they are saved (on both databases; the PostgreSQL CI job runs
    // this class by name).
    [Fact]
    public async Task T21_01_CreatedAtAndUpdatedAt_InTheAnswersOfPostPutAndPatch_AreTheOnesALaterGetGives()
    {
        var owner = await OwnerAsync();

        var created = await CreateAsync(owner.Client, AllEight());
        var id = created.GetProperty("id").GetGuid();
        AssertSameTimes(created, await GetAsync(owner.Client, id));

        using (var put = await PutAsync(owner.Client, id, """{"name":"Put","guardrails":{"maxRounds":3}}"""))
            AssertSameTimes(await JsonOfAsync(put, HttpStatusCode.OK), await GetAsync(owner.Client, id));

        using (var patch = await PatchAsync(owner.Client, id, """{"strategyBody":"Patched"}"""))
            AssertSameTimes(await JsonOfAsync(patch, HttpStatusCode.OK), await GetAsync(owner.Client, id));

        static void AssertSameTimes(JsonElement answer, JsonElement read)
        {
            Assert.Equal(read.GetProperty("createdAt").GetDateTimeOffset(), answer.GetProperty("createdAt").GetDateTimeOffset());
            Assert.Equal(read.GetProperty("updatedAt").ValueKind, answer.GetProperty("updatedAt").ValueKind);
            if (read.GetProperty("updatedAt").ValueKind != JsonValueKind.Null)
                Assert.Equal(read.GetProperty("updatedAt").GetDateTimeOffset(), answer.GetProperty("updatedAt").GetDateTimeOffset());
        }
    }

    // ---- T21-02 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_02_CreateWithNoGuardrails_EveryMemberAtItsDefault()
    {
        var owner = await OwnerAsync();

        var created = await CreateAsync(owner.Client, """{"name":"Plain"}""");

        AssertDefaults(created.GetProperty("guardrails"));
        AssertDefaults((await GetAsync(owner.Client, created.GetProperty("id").GetGuid())).GetProperty("guardrails"));

        // An empty guardrails body is the same.
        AssertDefaults((await CreateAsync(owner.Client, """{"name":"Empty","guardrails":{}}""")).GetProperty("guardrails"));
        // Members sent as null take their defaults too.
        AssertDefaults((await CreateAsync(owner.Client, """{"guardrails":{"acceptNeedsOwner":null,"acceptedTerms":null,"stricterAfterDeal":null}}""")).GetProperty("guardrails"));
    }

    [Fact]
    public async Task T21_02_ARowWrittenBeforeT21_WithoutTheNewColumns_ReadsTheDefaults()
    {
        var owner = await OwnerAsync();
        var id = Guid.NewGuid();
#pragma warning disable EF1002
        await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Strategies\" (\"Id\", \"OwnerParticipantId\", \"Name\", \"StrategyBody\", \"CreatedAt\", \"UpdatedAt\", \"IsActive\") "
            // The times as literals, so that each database reads them as its own column type.
            + "VALUES ({0}, {1}, 'Made before T21', 'Old body', '2026-11-20T08:00:00.0000000Z', '2026-11-20T08:00:00.0000000Z', TRUE)",
            id, owner.Sub));
#pragma warning restore EF1002

        var read = await GetAsync(owner.Client, id);

        Assert.Equal("Made before T21", read.GetProperty("name").GetString());
        Assert.Equal(0u, read.GetProperty("version").GetUInt32());
        AssertDefaults(read.GetProperty("guardrails"));

        // It can be edited as any other: the version check starts from the default 0.
        using var patched = await PatchAsync(owner.Client, id, """{"name":"Renamed","version":0}""");
        Assert.Equal(1u, (await JsonOfAsync(patched, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
    }

    // ---- T21-03 -------------------------------------------------------------------------------

    public static TheoryData<string, string> Refusals() => new()
    {
        { """{"lowestValue":-1,"currency":"USD"}""", StrategyRules.ValueNegative("lowestValue") },
        { """{"highestValue":-0.5,"currency":"USD"}""", StrategyRules.ValueNegative("highestValue") },
        { """{"lowestValue":1.234,"currency":"USD"}""", StrategyRules.ValueTooPrecise("lowestValue") },
        { """{"highestValue":10.001,"currency":"USD"}""", StrategyRules.ValueTooPrecise("highestValue") },
        { """{"lowestValue":10000000000000000,"currency":"USD"}""", StrategyRules.ValueTooLarge("lowestValue") },
        { """{"highestValue":10000000000000000.5,"currency":"USD"}""", StrategyRules.ValueTooLarge("highestValue") },
        { """{"lowestValue":10,"highestValue":5,"currency":"USD"}""", StrategyRules.LowestAboveHighest },
        { """{"currency":"US"}""", StrategyRules.CurrencyNotThreeLetters },
        { """{"currency":"USDX"}""", StrategyRules.CurrencyNotThreeLetters },
        { """{"currency":"US1"}""", StrategyRules.CurrencyNotThreeLetters },
        { """{"currency":"U$D"}""", StrategyRules.CurrencyNotThreeLetters },
        { """{"currency":"ÜSD"}""", StrategyRules.CurrencyNotThreeLetters },
        { """{"currency":""}""", StrategyRules.CurrencyNotThreeLetters },
        { """{"lowestValue":10}""", StrategyRules.CurrencyNeeded },
        { """{"highestValue":10}""", StrategyRules.CurrencyNeeded },
        { """{"maxRounds":0}""", StrategyRules.MaxRoundsOutOfRange },
        { """{"maxRounds":101}""", StrategyRules.MaxRoundsOutOfRange },
        { """{"maxRounds":-5}""", StrategyRules.MaxRoundsOutOfRange },
        // T62 (T62-29): an original takes no date for its end time, past or future; a duration 1 to
        // 525,600 minutes; "no limit" naming only the three, none also given.
        { """{"latestEndAt":"2020-01-01T00:00:00Z"}""", StrategyRules.LatestEndAtNotOnStrategy },
        { """{"latestEndAt":"2031-01-01T00:00:00Z"}""", StrategyRules.LatestEndAtNotOnStrategy },
        { """{"endsAfterMinutes":0}""", StrategyRules.EndsAfterMinutesOutOfRange },
        { """{"endsAfterMinutes":525601}""", StrategyRules.EndsAfterMinutesOutOfRange },
        { """{"endsAfterMinutes":-1}""", StrategyRules.EndsAfterMinutesOutOfRange },
        { """{"noLimit":["currency"]}""", StrategyRules.NoLimitFault },
        { """{"noLimit":["endTime"],"endsAfterMinutes":60}""", StrategyRules.NoLimitFault },
        { """{"noLimit":["lowestValue"],"lowestValue":5,"currency":"USD"}""", StrategyRules.NoLimitFault },
        { """{"noLimit":["highestValue"],"highestValue":5,"currency":"USD"}""", StrategyRules.NoLimitFault },
        { """{"noLimit":[null]}""", StrategyRules.NoLimitFault },
        { """{"acceptedTerms":[""]}""", StrategyRules.TermEmpty(0) },
        { """{"acceptedTerms":["Fine","   "]}""", StrategyRules.TermEmpty(1) },
        { """{"acceptedTerms":[null]}""", StrategyRules.TermEmpty(0) },
        { $$"""{"acceptedTerms":["{{new string('x', 2001)}}"]}""", StrategyRules.TermRefused(0, OfferTerms.TooLong) },
        { """{"acceptedTerms":["Write to seller@example.com"]}""", StrategyRules.TermRefused(0, OfferTerms.ContactDetails) },
        { """{"acceptedTerms":["See www.example.org for terms"]}""", StrategyRules.TermRefused(0, OfferTerms.ContactDetails) },
        { """{"acceptedTerms":["Call 555 123 4567 89"]}""", StrategyRules.TermRefused(0, OfferTerms.ContactDetails) },
        { """{"acceptedTerms":["Pick-up only","  pick-up\n ONLY "]}""", StrategyRules.TermRepeated(1, 0) },
        { $$"""{"acceptedTerms":[{{string.Join(",", Enumerable.Range(0, 21).Select(i => $"\"Term {i}\""))}}]}""", StrategyRules.TooManyAcceptedTerms },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task T21_03_EachRefusal_Is400_WithItsMessage_NothingStored(string guardrails, string message)
    {
        var owner = await OwnerAsync();

        using var response = await PostAsync(owner.Client, """{"name":"Refused","guardrails":""" + guardrails + "}");

        Assert.Equal([message], await FaultsOfAsync(response));
        Assert.Equal(0, await KeptCountAsync(_factory, owner.Sub));
    }

    [Fact]
    public async Task T21_03_EveryFaultOfOneBody_IsListedTogether()
    {
        var owner = await OwnerAsync();
        var name = new string('n', 501);
        var body = $$"""
            {
              "name": "{{name}}",
              "strategyBody": "{{new string('b', 10_001)}}",
              "guardrails": {
                "lowestValue": -1, "highestValue": 5.555, "currency": "US", "maxRounds": 0,
                "latestEndAt": "2020-01-01T00:00:00Z", "acceptedTerms": ["", "a@example.com", "Same", "same"]
              }
            }
            """;

        using var response = await PostAsync(owner.Client, body);

        Assert.Equal(
            new[]
            {
                StrategyRules.NameTooLong, StrategyRules.BodyTooLong,
                StrategyRules.ValueNegative("lowestValue"), StrategyRules.ValueTooPrecise("highestValue"),
                StrategyRules.CurrencyNotThreeLetters, StrategyRules.MaxRoundsOutOfRange, StrategyRules.LatestEndAtNotOnStrategy,
                StrategyRules.TermEmpty(0), StrategyRules.TermRefused(1, OfferTerms.ContactDetails), StrategyRules.TermRepeated(3, 2),
            }.Order(StringComparer.Ordinal),
            (await FaultsOfAsync(response)).Order(StringComparer.Ordinal));
        Assert.Equal(0, await KeptCountAsync(_factory, owner.Sub));
    }

    [Fact]
    public async Task T21_03_TheSameRefusals_OnPutAndPatch_NothingChanged()
    {
        var owner = await OwnerAsync();
        var id = await CreateIdAsync(owner.Client);

        using (var put = await PutAsync(owner.Client, id, """{"name":"x","guardrails":{"maxRounds":0},"version":-1}"""))
            Assert.Equal([StrategyRules.VersionNotAWholeNumber, StrategyRules.MaxRoundsOutOfRange], await FaultsOfAsync(put));
        using (var patch = await PatchAsync(owner.Client, id, JsonSerializer.Serialize(new { name = new string('n', 501), guardrails = new { lowestValue = 3 } })))
            Assert.Equal([StrategyRules.NameTooLong, StrategyRules.CurrencyNeeded], await FaultsOfAsync(patch));
        using (var patch = await PatchAsync(owner.Client, id, """{"version":4294967296}"""))
            Assert.Equal([StrategyRules.VersionNotAWholeNumber], await FaultsOfAsync(patch));

        var stored = await StoredAsync(_factory, id);
        Assert.Equal("TEST strategy", stored!.Name);
        Assert.Equal(0u, stored.Version);
    }

    [Fact]
    public async Task T21_03_TheUnitAlone_IsAllowed_AndUpperCased()
    {
        var owner = await OwnerAsync();

        var created = await CreateAsync(owner.Client, """{"guardrails":{"currency":"eur"}}""");

        Assert.Equal("EUR", created.GetProperty("guardrails").GetProperty("currency").GetString());
    }

    // Counted as PostgreSQL counts: a character outside the Basic Multilingual Plane is two UTF-16
    // units and one character. 500 and 10,000 such characters pass and are stored whole; one more is 400.
    [Theory]
    [InlineData("a")]
    [InlineData("\U0001F600")]
    public async Task T21_03_NameOf501_AndBodyOf10001_Are400_500And10000Pass_OnEitherDatabase(string character)
    {
        var owner = await OwnerAsync();
        string Repeat(int n) => string.Concat(Enumerable.Repeat(character, n));

        var created = await CreateAsync(owner.Client, JsonSerializer.Serialize(new { name = Repeat(500), strategyBody = Repeat(10_000) }));
        var stored = await StoredAsync(_factory, created.GetProperty("id").GetGuid());
        Assert.Equal(Repeat(500), stored!.Name);
        Assert.Equal(Repeat(10_000), stored.StrategyBody);

        using (var name = await PostAsync(owner.Client, JsonSerializer.Serialize(new { name = Repeat(501) })))
            Assert.Equal([StrategyRules.NameTooLong], await FaultsOfAsync(name));
        using (var body = await PostAsync(owner.Client, JsonSerializer.Serialize(new { strategyBody = Repeat(10_001) })))
            Assert.Equal([StrategyRules.BodyTooLong], await FaultsOfAsync(body));
        using (var put = await PutAsync(owner.Client, created.GetProperty("id").GetGuid(), JsonSerializer.Serialize(new { name = Repeat(501) })))
            Assert.Equal([StrategyRules.NameTooLong], await FaultsOfAsync(put));
        Assert.Equal(1, await KeptCountAsync(_factory, owner.Sub));
    }

    // PostgreSQL cannot store U+0000 in text: refused with 400 on create, PUT and PATCH, never a 500.
    [Fact]
    public async Task T21_03_TheCharacterU0000_InNameOrBody_Is400_OnEitherDatabase()
    {
        var owner = await OwnerAsync();
        var id = await CreateIdAsync(owner.Client);

        using (var create = await PostAsync(owner.Client, JsonSerializer.Serialize(new { name = "a\0b", strategyBody = "c\0d" })))
            Assert.Equal([StrategyRules.NameHasNul, StrategyRules.BodyHasNul], await FaultsOfAsync(create));
        using (var put = await PutAsync(owner.Client, id, JsonSerializer.Serialize(new { name = "a\0b" })))
            Assert.Equal([StrategyRules.NameHasNul], await FaultsOfAsync(put));
        using (var patch = await PatchAsync(owner.Client, id, JsonSerializer.Serialize(new { strategyBody = "\0" })))
            Assert.Equal([StrategyRules.BodyHasNul], await FaultsOfAsync(patch));

        Assert.Equal(1, await KeptCountAsync(_factory, owner.Sub));
        var stored = await StoredAsync(_factory, id);
        Assert.Equal("TEST strategy", stored!.Name);
        Assert.Equal(0u, stored.Version);
    }

    // ---- T21-04, under T62 ----------------------------------------------------------------------

    // T21-04's rule (a passed end time refused only when sent as another instant) now holds on
    // copies only (StrategyCopyTests): an original keeps no date (T62-29, task document 2.14). A
    // T21 client that sends `latestEndAt: null` back is not refused; any date is, past or future,
    // on POST, PUT and PATCH, and nothing changes.
    [Fact]
    public async Task T62_29_LatestEndAt_OnAnOriginal_Is400_OnPostPutAndPatch_NullIsNotSent()
    {
        var owner = await OwnerAsync();
        var future = DateTimeOffset.UtcNow.AddDays(3);

        using (var past = await PostAsync(owner.Client, JsonSerializer.Serialize(new { guardrails = new { latestEndAt = Future.AddYears(-20) } })))
            Assert.Equal([StrategyRules.LatestEndAtNotOnStrategy], await FaultsOfAsync(past));
        using (var later = await PostAsync(owner.Client, JsonSerializer.Serialize(new { guardrails = new { latestEndAt = future } })))
            Assert.Equal([StrategyRules.LatestEndAtNotOnStrategy], await FaultsOfAsync(later));
        Assert.Equal(0, await KeptCountAsync(_factory, owner.Sub));

        var created = await CreateAsync(owner.Client, """{"name":"Ends in a day","guardrails":{"latestEndAt":null,"endsAfterMinutes":1440,"maxRounds":4}}""");
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(1440, created.GetProperty("guardrails").GetProperty("endsAfterMinutes").GetInt32());

        using (var put = await PutAsync(owner.Client, id, JsonSerializer.Serialize(new { name = "x", guardrails = new { latestEndAt = future } })))
            Assert.Equal([StrategyRules.LatestEndAtNotOnStrategy], await FaultsOfAsync(put));
        using (var patch = await PatchAsync(owner.Client, id, JsonSerializer.Serialize(new { guardrails = new { latestEndAt = future, endsAfterMinutes = 60 } })))
            Assert.Equal([StrategyRules.LatestEndAtNotOnStrategy], await FaultsOfAsync(patch));

        var stored = await StoredAsync(_factory, id);
        Assert.Equal("Ends in a day", stored!.Name);
        Assert.Equal(1440, stored.EndsAfterMinutes);
        Assert.Null(stored.LatestEndAt);
        Assert.Equal(0u, stored.Version);
    }

    // ---- T21-05 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_05_PutWithoutGuardrails_ResetsThem_PatchWithout_KeepsThem_PatchWith_ReplacesTheWholeSet()
    {
        var owner = await OwnerAsync();
        var id = (await CreateAsync(owner.Client, AllEight())).GetProperty("id").GetGuid();

        using (var patchName = await PatchAsync(owner.Client, id, """{"strategyBody":"New body"}"""))
        {
            var answer = await JsonOfAsync(patchName, HttpStatusCode.OK);
            Assert.Equal("TEST bikes", answer.GetProperty("name").GetString());
            Assert.Equal("New body", answer.GetProperty("strategyBody").GetString());
            Assert.Equal(6, answer.GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
            Assert.True(answer.GetProperty("guardrails").GetProperty("stricterAfterDeal").GetBoolean());
        }

        using (var patchSet = await PatchAsync(owner.Client, id, """{"guardrails":{"maxRounds":3}}"""))
        {
            var g = (await JsonOfAsync(patchSet, HttpStatusCode.OK)).GetProperty("guardrails");
            Assert.Equal(3, g.GetProperty("maxRounds").GetInt32());
            Assert.Equal(JsonValueKind.Null, g.GetProperty("lowestValue").ValueKind);
            Assert.Equal(JsonValueKind.Null, g.GetProperty("currency").ValueKind);
            Assert.True(g.GetProperty("acceptNeedsOwner").GetBoolean());
            Assert.Equal(0, g.GetProperty("acceptedTerms").GetArrayLength());
            Assert.False(g.GetProperty("stricterAfterDeal").GetBoolean());
        }

        using (var put = await PutAsync(owner.Client, id, """{"name":"Only a name"}"""))
        {
            var answer = await JsonOfAsync(put, HttpStatusCode.OK);
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("strategyBody").ValueKind);
            AssertDefaults(answer.GetProperty("guardrails"));
        }

        var stored = await StoredAsync(_factory, id);
        Assert.Equal(StrategyGuardrails.Default, stored!.Guardrails);
        Assert.Null(stored.AcceptedTermsJson);
        Assert.Equal(3u, stored.Version);
    }

    // `guardrails` sent as null counts as left out: PATCH keeps the stored set, PUT sets the defaults.
    [Fact]
    public async Task T21_05_GuardrailsSentAsNull_PatchKeepsThem_PutResetsThem()
    {
        var owner = await OwnerAsync();
        var id = (await CreateAsync(owner.Client, AllEight())).GetProperty("id").GetGuid();

        using (var patch = await PatchAsync(owner.Client, id, """{"guardrails":null}"""))
        {
            var g = (await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("guardrails");
            Assert.Equal(6, g.GetProperty("maxRounds").GetInt32());
            Assert.Equal("USD", g.GetProperty("currency").GetString());
        }

        Assert.Equal(6, (await StoredAsync(_factory, id))!.MaxRounds);

        using (var put = await PutAsync(owner.Client, id, """{"name":"x","guardrails":null}"""))
            AssertDefaults((await JsonOfAsync(put, HttpStatusCode.OK)).GetProperty("guardrails"));

        Assert.Equal(StrategyGuardrails.Default, (await StoredAsync(_factory, id))!.Guardrails);
    }

    // The strategy is looked for before the body is checked: a bad body on an unknown ID is 404.
    [Fact]
    public async Task T21_05_ABadBodyOnAnUnknownId_Is404()
    {
        var owner = await OwnerAsync();
        var bad = """{"name":"x","guardrails":{"maxRounds":0,"currency":"dollars"},"version":-1}""";

        using (var patch = await PatchAsync(owner.Client, Guid.NewGuid(), bad))
            Assert.Equal(HttpStatusCode.NotFound, patch.StatusCode);
        using (var put = await PutAsync(owner.Client, Guid.NewGuid(), bad))
            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
    }

    // ---- T21-06 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_06_AStaleVersion_Is409WithTheStoredOne_NothingChanged_TheRightOnePasses_NoneFromAFreshRead_Passes()
    {
        var owner = await OwnerAsync();
        var id = await CreateIdAsync(owner.Client);

        using (var first = await PatchAsync(owner.Client, id, """{"guardrails":{"maxRounds":5},"version":0}"""))
            Assert.Equal(1u, (await JsonOfAsync(first, HttpStatusCode.OK)).GetProperty("version").GetUInt32());

        // A page that read version 0 loosens the limit: refused, nothing changed.
        foreach (var stale in new[]
                 {
                     PatchAsync(owner.Client, id, """{"guardrails":{"maxRounds":50},"version":0}"""),
                     PutAsync(owner.Client, id, """{"name":"Stale","guardrails":{"maxRounds":50},"version":0}"""),
                     PatchAsync(owner.Client, id, """{"name":"Ahead","version":7}"""),
                 })
        {
            using var response = await stale;
            var body = await JsonOfAsync(response, HttpStatusCode.Conflict);
            Assert.Equal(["error", "version"], body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(StrategyEndpoints.ChangedByAnother, body.GetProperty("error").GetString());
            Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        }

        var stored = await StoredAsync(_factory, id);
        Assert.Equal(5, stored!.MaxRounds);
        Assert.Equal("TEST strategy", stored.Name);
        Assert.Equal(1u, stored.Version);

        using (var right = await PatchAsync(owner.Client, id, """{"guardrails":{"maxRounds":8},"version":1}"""))
            Assert.Equal(2u, (await JsonOfAsync(right, HttpStatusCode.OK)).GetProperty("version").GetUInt32());

        // Today's callers send no version: from a fresh read, accepted, and the version moves.
        using (var none = await PutAsync(owner.Client, id, """{"name":"No version","strategyBody":"Body"}"""))
            Assert.Equal(3u, (await JsonOfAsync(none, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
    }

    // The edit without a version reads the strategy, then another edit commits before its save:
    // its save checks the version it read, matches nothing, and the edit is 409 with nothing changed.
    [Fact]
    public async Task T21_06_AnEditWithoutVersion_OvertakenByAnotherEditsCommit_Is409()
    {
        var owner = await OwnerAsync();
        var id = await CreateIdAsync(owner.Client);
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            using var other = await PatchAsync(owner.Client, id, """{"guardrails":{"lowestValue":90,"currency":"USD"}}""");
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using var response = await PatchAsync(client, id, """{"guardrails":{"highestValue":50,"currency":"USD"}}""");

        Assert.Equal(1, landed);
        var body = await JsonOfAsync(response, HttpStatusCode.Conflict);
        Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        var stored = await StoredAsync(_factory, id);
        Assert.Equal(90m, stored!.LowestValue);
        Assert.Null(stored.HighestValue);
    }

    // The edit reads version 0, another edit commits version 1, and the edit sends version 1 (its
    // page knew of it). Its members were merged from version 0, so saving against version 1 would
    // undo the other edit's guardrails: it is 409 with the stored version, nothing changed.
    [Fact]
    public async Task T21_06_AVersionSentThatIsNotTheOneRead_Is409_TheOtherEditKept()
    {
        var owner = await OwnerAsync();
        var id = await CreateIdAsync(owner.Client);
        var landed = 0;
        await using var host = WithReadHook(afterFirstRead: async () =>
        {
            landed++;
            using var other = await PatchAsync(owner.Client, id, """{"guardrails":{"maxRounds":5}}""");
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using var response = await PatchAsync(client, id, """{"name":"X","version":1}""");

        Assert.Equal(1, landed);
        var body = await JsonOfAsync(response, HttpStatusCode.Conflict);
        Assert.Equal(StrategyEndpoints.ChangedByAnother, body.GetProperty("error").GetString());
        Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        var stored = await StoredAsync(_factory, id);
        Assert.Equal(5, stored!.MaxRounds);
        Assert.Equal("TEST strategy", stored.Name);
        Assert.Equal(1u, stored.Version);
    }

    [Fact]
    public async Task T21_06_AnEditOvertakenByTheDelete_Is404_ADeleteAfterAnEditItDidNotRead_Is204()
    {
        var owner = await OwnerAsync();
        var id = await CreateIdAsync(owner.Client);
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            using var deleted = await owner.Client.DeleteAsync($"/strategies/{id}");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var response = await PatchAsync(client, id, """{"name":"Too late"}"""))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }

        var stored = await StoredAsync(_factory, id);
        Assert.False(stored!.IsActive);
        Assert.Equal("TEST strategy", stored.Name);
        Assert.Equal(1u, stored.Version);

        // A delete never checks a version: after an edit it did not read, 204.
        var second = await CreateIdAsync(owner.Client);
        using (var edit = await PatchAsync(owner.Client, second, """{"name":"Edited"}"""))
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using (var delete = await owner.Client.DeleteAsync($"/strategies/{second}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(2u, (await StoredAsync(_factory, second))!.Version);
        using (var again = await owner.Client.DeleteAsync($"/strategies/{second}"))
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    // ---- T21-09 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_09_The101stOriginal_Is409_AfterOneDelete_ANewOneIsMade()
    {
        var owner = await OwnerAsync();
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 1);
        var last = await CreateIdAsync(owner.Client);
        Assert.Equal(100, await KeptCountAsync(_factory, owner.Sub));

        using (var refused = await PostAsync(owner.Client, """{"name":"One too many"}"""))
        {
            var body = await JsonOfAsync(refused, HttpStatusCode.Conflict);
            Assert.Equal(StrategyEndpoints.TooMany, body.GetProperty("error").GetString());
        }

        Assert.Equal(100, await KeptCountAsync(_factory, owner.Sub));

        // Another participant is not bound by this one's count.
        var other = await OwnerAsync();
        await CreateIdAsync(other.Client);

        using (var delete = await owner.Client.DeleteAsync($"/strategies/{last}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        await CreateIdAsync(owner.Client);
        Assert.Equal(100, await KeptCountAsync(_factory, owner.Sub));
        using var list = await owner.Client.GetAsync("/strategies");
        Assert.Equal(100, (await JsonOfAsync(list, HttpStatusCode.OK)).GetArrayLength());
    }

    // ---- T21-18, the originals: the policy is asked for Write before each write ---------------

    [Fact]
    public async Task T21_18_APolicyThatDeniesWrite_MakesCreateEditAndDeleteChangeNothing_Create403_Others404()
    {
        var owner = await OwnerAsync();
        var id = (await CreateAsync(owner.Client, AllEight())).GetProperty("id").GetGuid();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), FieldAction.Write, FieldClass.StrategyGuardrails));
        }));
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var create = await PostAsync(client, """{"name":"Refused"}"""))
        {
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            Assert.Equal(string.Empty, await create.Content.ReadAsStringAsync());
        }

        foreach (var write in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => PutAsync(client, id, """{"name":"Changed"}"""),
                     () => PatchAsync(client, id, """{"guardrails":{"maxRounds":99}}"""),
                     () => client.DeleteAsync($"/strategies/{id}"),
                 })
        {
            using var response = await write();
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(1, await KeptCountAsync(_factory, owner.Sub));
        var stored = await StoredAsync(_factory, id);
        Assert.True(stored!.IsActive);
        Assert.Equal("TEST bikes", stored.Name);
        Assert.Equal(6, stored.MaxRounds);
        Assert.Equal(0u, stored.Version);

        // Reading is not a write: the same host still answers the owner's read.
        Assert.Equal("TEST bikes", (await GetAsync(client, id)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task T21_18_APolicyThatDeniesReadingTheGuardrails_LeavesThemOutOfTheAnswer()
    {
        var owner = await OwnerAsync();
        var id = (await CreateAsync(owner.Client, AllEight())).GetProperty("id").GetGuid();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyGuardrails, FieldClass.StrategyAttachment));
        }));
        using var client = ListingTestHarness.ClientOf(host, owner);

        var read = await GetAsync(client, id);

        Assert.Equal(JsonValueKind.Null, read.GetProperty("guardrails").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("copies").ValueKind);
        Assert.Equal("Open at the asking price.", read.GetProperty("strategyBody").GetString());
        Assert.DoesNotContain("Pick-up only", read.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T21_18_WithTheRealPolicy_AFullBotKey_IsAllowedEveryWrite()
    {
        var owner = await OwnerAsync();
        var key = await PlatformTestSupport.StoredBotKeyAsync(_factory, owner.Sub, "full");
        using var bot = _factory.CreateClient();
        bot.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");

        await AssertEveryWriteAllowedAsync(bot, owner.Sub, _factory);
    }

    [Fact]
    public async Task T21_18_WithTheRealPolicy_APass_IsAllowedEveryWrite()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await PlatformTestSupport.CreateParticipantAsync(host);
        var pass = await PlatformTestSupport.IssuePassAsync(host, sub, PlatformTestSupport.NewSession());
        Task<HttpResponseMessage> Send(HttpMethod method, string target, object? body = null)
            => PlatformTestSupport.WithPassAsync(host, pass, method, target, body);

        Guid id;
        using (var created = await Send(HttpMethod.Post, "/strategies", new { name = "By pass", guardrails = new { maxRounds = 3 } }))
        {
            var answer = await JsonOfAsync(created, HttpStatusCode.Created);
            Assert.Equal(sub, answer.GetProperty("ownerParticipantId").GetString());
            id = answer.GetProperty("id").GetGuid();
        }

        using (var put = await Send(HttpMethod.Put, $"/strategies/{id}", new { name = "Put by pass", version = 0 }))
            Assert.Equal(1u, (await JsonOfAsync(put, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        using (var patch = await Send(HttpMethod.Patch, $"/strategies/{id}", new { guardrails = new { maxRounds = 7 } }))
            Assert.Equal(7, (await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
        using (var delete = await Send(HttpMethod.Delete, $"/strategies/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.False((await StoredAsync(host, id))!.IsActive);
    }

    private static async Task AssertEveryWriteAllowedAsync(HttpClient client, string sub, WebApplicationFactory<Program> host)
    {
        var created = await CreateAsync(client, """{"name":"By bot","guardrails":{"maxRounds":3}}""");
        Assert.Equal(sub, created.GetProperty("ownerParticipantId").GetString());
        var id = created.GetProperty("id").GetGuid();

        using (var put = await PutAsync(client, id, """{"name":"Put by bot","version":0}"""))
            Assert.Equal(1u, (await JsonOfAsync(put, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        using (var patch = await PatchAsync(client, id, """{"guardrails":{"maxRounds":7}}"""))
            Assert.Equal(7, (await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
        using (var delete = await client.DeleteAsync($"/strategies/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.False((await StoredAsync(host, id))!.IsActive);
    }

    /// <summary>The same host and store, with the engine's unit of work wrapped: <paramref name="beforeTransaction"/> runs once the write has read what it needs, just before its transaction begins.</summary>
    private WebApplicationFactory<Program> WithUnitOfWork(Func<Task> beforeTransaction)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), beforeTransaction));
        }));

    /// <summary>The same host and store, with the strategy store wrapped: <paramref name="afterFirstRead"/> runs once, just after the first read of a strategy by ID returns.</summary>
    private WebApplicationFactory<Program> WithReadHook(Func<Task> afterFirstRead)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var ran = 0;
            services.RemoveAll<IStrategyRepository>();
            services.AddScoped<IStrategyRepository>(sp => new ReadHookedStrategyRepository(
                new StrategyRepository(sp.GetRequiredService<DealowareDbContext>()),
                async () =>
                {
                    if (Interlocked.Exchange(ref ran, 1) == 0)
                        await afterFirstRead();
                }));
        }));

    private sealed class ReadHookedStrategyRepository(IStrategyRepository inner, Func<Task> afterRead) : IStrategyRepository
    {
        public async Task<Strategy?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default)
        {
            var read = await inner.GetByIdForOwnerAsync(id, ownerParticipantId, cancellationToken);
            await afterRead();
            return read;
        }

        public Task<IReadOnlyList<Strategy>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
            => inner.GetByOwnerAsync(ownerParticipantId, cancellationToken);

        public Task<int> CountKeptAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
            => inner.CountKeptAsync(ownerParticipantId, cancellationToken);

        public Task AddAsync(Strategy strategy, CancellationToken cancellationToken = default)
            => inner.AddAsync(strategy, cancellationToken);

        public Task<int> SaveEditAsync(Strategy edited, uint expectedVersion, CancellationToken cancellationToken = default)
            => inner.SaveEditAsync(edited, expectedVersion, cancellationToken);

        public Task<int> DeleteAsync(Guid id, string ownerParticipantId, DateTimeOffset now, CancellationToken cancellationToken = default)
            => inner.DeleteAsync(id, ownerParticipantId, now, cancellationToken);
    }

    private sealed class HookedUnitOfWork(IEngineUnitOfWork inner, Func<Task> beforeTransaction) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            await beforeTransaction();
            return await inner.ExecuteAsync(writeAsync, cancellationToken);
        }
    }
}

/// <summary>T21-18: the real policy, but <paramref name="action"/> on the classes given is denied for every caller.</summary>
internal sealed class DenyingPolicy(IFieldPolicy inner, FieldAction action, params FieldClass[] classes) : IFieldPolicy
{
    public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction requested, FieldResourceContext resourceContext)
        => !(requested == action && classes.Contains(fieldClass)) && inner.Evaluate(principal, fieldClass, requested, resourceContext);

    public bool IsRegistered(FieldClass fieldClass) => inner.IsRegistered(fieldClass);
}
