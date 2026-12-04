using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dealoware.Api.Tests;

/// <summary>A CoreOwner set through test config, on its own PostgreSQL database when DB_HOST is set.</summary>
public sealed class EngineSettingsWebApplicationFactory : IsolatedWebApplicationFactory
{
    public const string OwnerEmail = "owner@example.test";

    protected override string? PostgresDatabaseName => "dealoware_ci_engine_settings";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CoreOwner:Email", OwnerEmail);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>
/// T10 spec §8 (A6, the listing limit only): the engine setting and the
/// per-participant override in the admin console, through the real routes
/// and the real session gate. T10-25, T10-26 and T10-28, and the parts of
/// T10-27 that are this class's: screen S-E1 and the audit viewer's
/// <c>EngineSetting</c>. The route-table denial checks and the offer-history
/// test hold the new routes and writes too (AdminRouteDenialTests,
/// AdminOfferHistoryTests).
/// <para>
/// The setting is one row shared by every test here, so each test that
/// reads or changes it starts from the seeded row (value 100, version 0).
/// The PostgreSQL CI job runs this class by its name, on its own database.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class AdminEngineSettingsTests : IClassFixture<EngineSettingsWebApplicationFactory>
{
    private const string AdminHost = AdminHostOptions.ProductionAdminHost;
    private const string OwnerEmail = EngineSettingsWebApplicationFactory.OwnerEmail;
    private const string Path = AdminEngineSettingsEndpoints.ListingLimitPath;
    private const string GenericDeny = """{"error":"BadRequest"}""";
    private const string LimitMessage = "The listing limit must be a whole number from 1 to 10,000.";
    private const string OverrideMessage = "Leave empty to use the listing limit setting, or give a whole number from 1 to 10,000.";

    private readonly EngineSettingsWebApplicationFactory _factory;

    public AdminEngineSettingsTests(EngineSettingsWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T10-25: the setting -----------------------------------------------------------------

    [Fact]
    public async Task T10_25_TheSettingsRead_Shows100_WithItsEditTokenInETag()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();

        using var response = await SendAsync(HttpMethod.Get, Path, null, session);

        var body = await OkAsync(response);
        Assert.Equal(["id", "key", "value", "updatedAt", "version"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(EngineSetting.ListingLimitId, body.GetProperty("id").GetGuid());
        Assert.Equal("listing-limit", body.GetProperty("key").GetString());
        Assert.Equal(JsonValueKind.Number, body.GetProperty("value").ValueKind);
        Assert.Equal(100, body.GetProperty("value").GetInt32());
        Assert.Equal(0u, body.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("updatedAt").ValueKind);
        Assert.Matches("^\"0-[0-9a-f]{16}\"$", ETagOf(response));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task T10_25_AChangeWithIfMatch_Is200_WithANewETag_AndOneAuditRowOfTheValueAndVersion()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        var auditBefore = await AuditCountAsync();
        var earlier = (await AuditAsync(EngineSetting.ListingLimitId)).Select(a => a.Id).ToHashSet();

        using var response = await PatchAsync(new { value = 150 }, session, read.ETag);

        var body = await OkAsync(response);
        Assert.Equal(150, body.GetProperty("value").GetInt32());
        Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.String, body.GetProperty("updatedAt").ValueKind);
        var etag = ETagOf(response);
        Assert.NotEqual(read.ETag, etag);
        Assert.Matches("^\"1-[0-9a-f]{16}\"$", etag);
        // The new token is the next read's.
        Assert.Equal(etag, (await ReadSettingAsync(session)).ETag);

        var row = await SettingAsync();
        Assert.Equal("150", row.Value);
        Assert.Equal(1u, row.Version);
        Assert.NotNull(row.UpdatedAt);
        Assert.Equal(EngineSetting.ListingLimitKey, row.Key);

        Assert.Equal(auditBefore + 1, await AuditCountAsync());
        var audit = Assert.Single((await AuditAsync(EngineSetting.ListingLimitId)).Where(a => !earlier.Contains(a.Id)));
        AssertEditAudit(audit, "EngineSetting", EngineSetting.ListingLimitId);
        AssertSnapshot(audit.BeforeSnapshot, ("EngineSettingValue", "100"), ("EntityVersion", "0"));
        AssertSnapshot(audit.AfterSnapshot, ("EngineSettingValue", "150"), ("EntityVersion", "1"));
        Assert.Equal(row.UpdatedAt, audit.Timestamp);

        // And with the token the write returned, again.
        using var again = await PatchAsync(new { value = 151 }, session, etag);
        Assert.Equal(151, (await OkAsync(again)).GetProperty("value").GetInt32());
        Assert.Equal(auditBefore + 2, await AuditCountAsync());
        await ResetSettingAsync();
    }

    [Fact]
    public async Task T10_25_WithoutIfMatch_Is428_NothingWritten()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var auditBefore = await AuditCountAsync();

        using var response = await PatchAsync(new { value = 150 }, session, ifMatch: null);

        Assert.Equal((HttpStatusCode)428, response.StatusCode);
        await AssertSettingUntouchedAsync(auditBefore);
    }

    [Fact]
    public async Task T10_25_AStaleChange_Is409_WithNoAuditRow()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        using (var first = await PatchAsync(new { value = 120 }, session, read.ETag))
            await OkAsync(first);
        var auditBefore = await AuditCountAsync();

        using var stale = await PatchAsync(new { value = 130 }, session, read.ETag);

        await AssertConflictAsync(stale);
        Assert.Equal(auditBefore, await AuditCountAsync());
        var row = await SettingAsync();
        Assert.Equal("120", row.Value);
        Assert.Equal(1u, row.Version);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10001")]
    [InlineData("\"100\"")]
    [InlineData("1.5")]
    [InlineData("null")]
    [InlineData("-1")]
    [InlineData("true")]
    [InlineData("[100]")]
    public async Task T10_25_AValueThatBreaksTheRule_Is400WithTheMessage_NothingWritten(string value)
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        var auditBefore = await AuditCountAsync();

        using var response = await SendAsync(HttpMethod.Patch, Path, $$"""{"value":{{value}}}""", session, read.ETag);

        await AssertFieldErrorAsync(response, "value", LimitMessage);
        await AssertSettingUntouchedAsync(auditBefore);
    }

    // The audit row holds the value as stored, before and after: a value written by hand that is
    // not a limit (read as 100 by the engine) shows as it was, and saving 100 over it is a change.
    [Fact]
    public async Task T10_25_TheAuditRowHoldsTheValueAsStored_BeforeAndAfter()
    {
        await ResetSettingAsync();
        await ReadAsync(db => db.EngineSettings
            .Where(s => s.Key == EngineSetting.ListingLimitKey)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "12abc")));
        try
        {
            var session = await NewSessionAsync();
            var read = await ReadSettingAsync(session);
            Assert.Equal(100, read.Body.GetProperty("value").GetInt32());
            var earlier = (await AuditAsync(EngineSetting.ListingLimitId)).Select(a => a.Id).ToHashSet();

            using var response = await PatchAsync(new { value = 100 }, session, read.ETag);

            Assert.Equal(100, (await OkAsync(response)).GetProperty("value").GetInt32());
            Assert.Equal("100", (await SettingAsync()).Value);
            var audit = Assert.Single((await AuditAsync(EngineSetting.ListingLimitId)).Where(a => !earlier.Contains(a.Id)));
            AssertSnapshot(audit.BeforeSnapshot, ("EngineSettingValue", "12abc"), ("EntityVersion", "0"));
            AssertSnapshot(audit.AfterSnapshot, ("EngineSettingValue", "100"), ("EntityVersion", "1"));
            foreach (var snapshot in new[] { audit.BeforeSnapshot!, audit.AfterSnapshot! })
                Assert.Equal(JsonValueKind.String, JsonDocument.Parse(snapshot).RootElement.GetProperty("EngineSettingValue").ValueKind);
        }
        finally
        {
            await ResetSettingAsync();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10_000)]
    public async Task T10_25_TheBounds_AreSaved(int value)
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);

        using var response = await PatchAsync(new { value }, session, read.ETag);

        Assert.Equal(value, (await OkAsync(response)).GetProperty("value").GetInt32());
        Assert.Equal(value.ToString(System.Globalization.CultureInfo.InvariantCulture), (await SettingAsync()).Value);
        await ResetSettingAsync();
    }

    // The admin edit's other refusals: nothing to change, the same value, a key that is not the
    // setting's value, a body that is not an object, and an If-Match that is not an edit token.
    [Theory]
    [InlineData("{}", "token", "no-changes")]
    [InlineData("""{"value":100}""", "token", "no-changes")]
    [InlineData("""{"key":"other"}""", "token", "generic")]
    [InlineData("""{"value":150,"version":9}""", "token", "generic")]
    [InlineData("""{"id":"00000000-0000-0000-0000-000000000001"}""", "token", "generic")]
    [InlineData("""[150]""", "token", "generic")]
    [InlineData("""{"value":150}""", "\"0\"", "generic")]
    [InlineData("""{"value":150}""", "*", "generic")]
    public async Task T10_25_OtherRefusals_AreTheAdminEditsOwn_NothingWritten(string body, string ifMatch, string refusal)
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        var auditBefore = await AuditCountAsync();

        using var response = await SendAsync(HttpMethod.Patch, Path, body, session, ifMatch == "token" ? read.ETag : ifMatch);

        if (refusal == "no-changes")
            await AssertFieldErrorAsync(response, AdminEditCopy.FormKey, AdminEditCopy.NoChanges);
        else
            await AssertGenericDenyAsync(response);
        await AssertSettingUntouchedAsync(auditBefore);
    }

    // The value saved in the console is the limit of the next create (E1.7, "an engine setting").
    [Fact]
    public async Task T10_25_TheSettingSavedInTheConsole_IsTheLimitOfTheNextCreate()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var owner = await RegisterAsync();
        try
        {
            using (var saved = await PatchAsync(new { value = 1 }, session, (await ReadSettingAsync(session)).ETag))
                await OkAsync(saved);

            using (var first = await CreateListingAsync(owner.Client))
                Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            using var second = await CreateListingAsync(owner.Client);
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Equal(ListingLimitTests.LimitReason(1), (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        finally
        {
            await ResetSettingAsync();
        }
    }

    // The change and its audit row are stored together or not at all: an audit row that cannot
    // be written leaves the setting as it was.
    [Fact]
    public async Task T10_25_AnAuditRowThatCannotBeWritten_LeavesTheSettingAsItWas()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        var auditBefore = await AuditCountAsync();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditRepository>();
            services.AddScoped<IAdminAuditRepository, FailingAuditRepository>();
        }));
        host.Services.GetRequiredService<FakeAdminClock>().UtcNow = Clock().UtcNow;

        using var response = await SendAsync(HttpMethod.Patch, Path, """{"value":150}""", session, read.ETag, host);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await AssertSettingUntouchedAsync(auditBefore);
        Assert.Equal(read.ETag, (await ReadSettingAsync(session)).ETag);
    }

    // Another change lands between this write's read of the row and its transaction: the claim
    // finds the row changed. 409, nothing of this write, no audit row.
    [Fact]
    public async Task T10_25_AnotherChangeBetweenTheReadAndTheWrite_Is409_WithNoAuditRow()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        var auditBefore = await AuditCountAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => ReadAsync(db => db.EngineSettings
            .Where(s => s.Id == EngineSetting.ListingLimitId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Value, "120")
                .SetProperty(x => x.Version, x => x.Version + 1)
                .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow))));

        using var response = await SendAsync(HttpMethod.Patch, Path, """{"value":150}""", session, read.ETag, host);

        await AssertConflictAsync(response);
        Assert.Equal(auditBefore, await AuditCountAsync());
        var row = await SettingAsync();
        Assert.Equal("120", row.Value);
        Assert.Equal(1u, row.Version);
        await ResetSettingAsync();
    }

    // Both live: one setting write holds the row and has not committed; the other, sent with the
    // same token, waits on the row, and when the first commits, finds it changed: 409.
    [PostgresOnlyFact]
    public async Task T10_25_PostgresLive_OneSettingWriteHoldsTheRow_TheOtherWaitsThen409()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        var read = await ReadSettingAsync(session);
        var auditBefore = await AuditCountAsync();
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterRowsClaimed: async () =>
        {
            second = SendAsync(HttpMethod.Patch, Path, """{"value":170}""", session, read.ETag);
            await WaitUntilARequestWaitsOnARowLockAsync();
            Assert.False(second.IsCompleted);
        });

        using var first = await SendAsync(HttpMethod.Patch, Path, """{"value":160}""", session, read.ETag, host);

        await OkAsync(first);
        Assert.NotNull(second);
        using (var lost = await second)
            await AssertConflictAsync(lost);
        Assert.Equal("160", (await SettingAsync()).Value);
        Assert.Equal(auditBefore + 1, await AuditCountAsync());
        await ResetSettingAsync();
    }

    // ---- T10-26: the override ----------------------------------------------------------------

    [Fact]
    public async Task T10_26_TheOverrideSetTo5_Is200_WithAnAuditRowFromNullTo5_AndNullClearsIt()
    {
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();
        var read = await GetParticipantAsync(party.Id, session);
        Assert.Equal(JsonValueKind.Null, read.Body.GetProperty("listingLimitOverride").ValueKind);

        using var set = await PatchParticipantAsync(party.Id, new { listingLimitOverride = 5 }, session, read.ETag);

        var body = await OkAsync(set);
        Assert.Equal(5, body.GetProperty("listingLimitOverride").GetInt32());
        Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        var stored = await ParticipantAsync(party.Id);
        Assert.Equal(5, stored.ListingLimitOverride);
        Assert.Equal(1u, stored.Version);
        var audit = Assert.Single(await AuditAsync(party.Id));
        AssertEditAudit(audit, "Participant", party.Id);
        AssertSnapshot(audit.BeforeSnapshot, ("ParticipantListingLimit", null), ("EntityVersion", "0"));
        AssertSnapshot(audit.AfterSnapshot, ("ParticipantListingLimit", "5"), ("EntityVersion", "1"));

        using var cleared = await PatchParticipantAsync(party.Id, new { listingLimitOverride = (int?)null }, session, ETagOf(set));

        Assert.Equal(JsonValueKind.Null, (await OkAsync(cleared)).GetProperty("listingLimitOverride").ValueKind);
        Assert.Null((await ParticipantAsync(party.Id)).ListingLimitOverride);
        var audits = (await AuditAsync(party.Id)).OrderBy(a => a.Timestamp).ToList();
        Assert.Equal(2, audits.Count);
        AssertSnapshot(audits[1].BeforeSnapshot, ("ParticipantListingLimit", "5"), ("EntityVersion", "1"));
        AssertSnapshot(audits[1].AfterSnapshot, ("ParticipantListingLimit", null), ("EntityVersion", "2"));

        // Cleared again: nothing to change.
        using var same = await PatchParticipantAsync(party.Id, new { listingLimitOverride = (int?)null }, session, ETagOf(cleared));
        await AssertFieldErrorAsync(same, AdminEditCopy.FormKey, AdminEditCopy.NoChanges);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10001")]
    [InlineData("\"5\"")]
    [InlineData("1.5")]
    [InlineData("-3")]
    [InlineData("true")]
    public async Task T10_26_AnOverrideThatBreaksTheRule_Is400WithTheMessage_NothingWritten(string value)
    {
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();
        var read = await GetParticipantAsync(party.Id, session);

        using var response = await SendAsync(
            HttpMethod.Patch, $"/admin/api/participants/{party.Id}", $$"""{"listingLimitOverride":{{value}}}""", session, read.ETag);

        await AssertFieldErrorAsync(response, "listingLimitOverride", OverrideMessage);
        var stored = await ParticipantAsync(party.Id);
        Assert.Null(stored.ListingLimitOverride);
        Assert.Equal(0u, stored.Version);
        Assert.Empty(await AuditAsync(party.Id));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10_000)]
    public async Task T10_26_TheOverridesBounds_AreSaved(int value)
    {
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();
        var read = await GetParticipantAsync(party.Id, session);

        using var response = await PatchParticipantAsync(party.Id, new { listingLimitOverride = value }, session, read.ETag);

        Assert.Equal(value, (await OkAsync(response)).GetProperty("listingLimitOverride").GetInt32());
        Assert.Equal(value, (await ParticipantAsync(party.Id)).ListingLimitOverride);
    }

    // The participant's token is not changed: any admin write moves the version it covers, so a
    // change prepared before another admin write is stale. 409, no audit row.
    [Fact]
    public async Task T10_26_AnOverrideSentWithAStaleParticipantToken_Is409_WithNoAuditRow()
    {
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();
        var read = await GetParticipantAsync(party.Id, session);
        using (var rename = await PatchParticipantAsync(party.Id, new { displayName = "Renamed first" }, session, read.ETag))
            await OkAsync(rename);
        var auditBefore = await AuditCountAsync();

        using var stale = await PatchParticipantAsync(party.Id, new { listingLimitOverride = 5 }, session, read.ETag);

        await AssertConflictAsync(stale);
        Assert.Equal(auditBefore, await AuditCountAsync());
        var stored = await ParticipantAsync(party.Id);
        Assert.Null(stored.ListingLimitOverride);
        Assert.Equal(1u, stored.Version);
    }

    // With another field in the same write: one audit row holds both.
    [Fact]
    public async Task T10_26_TheOverrideAndTheDisplayNameInOneWrite_OneAuditRowHoldsBoth()
    {
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();
        var read = await GetParticipantAsync(party.Id, session);

        using var response = await PatchParticipantAsync(
            party.Id, new { displayName = "Both at once", listingLimitOverride = 7 }, session, read.ETag);

        await OkAsync(response);
        var audit = Assert.Single(await AuditAsync(party.Id));
        AssertSnapshot(audit.BeforeSnapshot, ("DisplayName", party.DisplayName), ("ParticipantListingLimit", null), ("EntityVersion", "0"));
        AssertSnapshot(audit.AfterSnapshot, ("DisplayName", "Both at once"), ("ParticipantListingLimit", "7"), ("EntityVersion", "1"));
    }

    // It is on the participant's detail read, and not in the list rows. No engine answer to a
    // participant names it.
    [Fact]
    public async Task T10_26_TheOverride_IsOnTheDetailRead_NotInTheListRows_NorInAnyEngineAnswer()
    {
        var session = await NewSessionAsync();
        var owner = await RegisterAsync();
        var id = Guid.Parse(owner.Sub["participant:".Length..]);
        var read = await GetParticipantAsync(id, session);
        using (var set = await PatchParticipantAsync(id, new { listingLimitOverride = 3 }, session, read.ETag))
            await OkAsync(set);

        Assert.Equal(3, (await GetParticipantAsync(id, session)).Body.GetProperty("listingLimitOverride").GetInt32());

        using (var list = await SendAsync(HttpMethod.Get, $"/admin/api/participants?q={Uri.EscapeDataString(owner.Sub)}", null, session))
        {
            var row = Assert.Single((await OkAsync(list)).GetProperty("items").EnumerateArray());
            Assert.Equal(owner.Sub, row.GetProperty("sub").GetString());
            Assert.False(row.TryGetProperty("listingLimitOverride", out _));
        }

        // The participant's own reads, a listing and its list, and a refused create: none of them names it.
        using var listing = await CreateListingAsync(owner.Client);
        Assert.Equal(HttpStatusCode.Created, listing.StatusCode);
        var answers = new List<string> { await listing.Content.ReadAsStringAsync() };
        foreach (var path in new[] { "/profile", "/artifacts", "/negotiations" })
        {
            using var answer = await owner.Client.GetAsync(path);
            Assert.True(answer.IsSuccessStatusCode, $"{path}: {(int)answer.StatusCode}");
            answers.Add(await answer.Content.ReadAsStringAsync());
        }

        Assert.All(answers, a => Assert.DoesNotContain("listingLimit", a, StringComparison.OrdinalIgnoreCase));
    }

    // ---- T10-28: the two field classes -------------------------------------------------------

    public static TheoryData<string> NewFieldClasses => new() { "EngineSettingValue", "ParticipantListingLimit" };

    [Theory]
    [MemberData(nameof(NewFieldClasses))]
    public void T10_28_TheNewFieldClass_TheCoreOwnerReadsListsAndWrites_EveryOtherCallerIsDenied(string name)
    {
        var policy = new FieldPolicy();
        var field = FieldClass.Custom(name);
        Assert.True(policy.IsRegistered(field), $"{name} must be registered");
        Assert.Equal(field, name == "EngineSettingValue" ? FieldClass.EngineSettingValue : FieldClass.ParticipantListingLimit);

        var owner = FieldPrincipal.CoreOwner(OwnerEmail);
        var anyContext = FieldResourceContext.ForSelfProfile("participant:someone");
        Assert.True(policy.Evaluate(owner, field, FieldAction.Read, anyContext));
        Assert.True(policy.Evaluate(owner, field, FieldAction.List, anyContext));
        Assert.True(policy.Evaluate(owner, field, FieldAction.Write, anyContext));
        Assert.False(policy.Evaluate(owner, field, FieldAction.ShareOutbound, anyContext));

        // Every other caller, about their own record, another's, or a negotiation they are in.
        var self = "participant:self";
        var contexts = new[]
        {
            FieldResourceContext.ForSelfProfile(self),
            FieldResourceContext.ForSelfProfile("participant:other"),
            FieldResourceContext.ForNegotiation(self, "participant:other"),
            FieldResourceContext.ForAcceptedNegotiation(self, "participant:other"),
            FieldResourceContext.ForNegotiation("participant:other", self),
            new FieldResourceContext()
        };
        var callers = new[]
        {
            FieldPrincipal.User(self),
            FieldPrincipal.Agent(self),
            FieldPrincipal.Unauthenticated(),
            FieldPrincipal.User(OwnerEmail)
        };
        foreach (var caller in callers)
        {
            foreach (var context in contexts)
            {
                foreach (var action in Enum.GetValues<FieldAction>())
                    Assert.False(policy.Evaluate(caller, field, action, context), $"{name}: {caller.Type} {action} must be denied");
            }
        }
    }

    // The console asks the field policy, and nothing else: with the policy refusing the read,
    // the value is left out of the answer; refusing the write, the change is refused.
    [Fact]
    public async Task T10_28_TheConsoleAsksThePolicy_ForTheReadAndTheWriteOfBothFields()
    {
        await ResetSettingAsync();
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();
        var settingToken = (await ReadSettingAsync(session)).ETag;
        var participantToken = (await GetParticipantAsync(party.Id, session)).ETag;
        var auditBefore = await AuditCountAsync();

        await using (var noWrite = WithPolicy(new DenyingPolicy(FieldAction.Write, FieldClass.EngineSettingValue, FieldClass.ParticipantListingLimit)))
        {
            using var setting = await SendAsync(HttpMethod.Patch, Path, """{"value":150}""", session, settingToken, noWrite);
            await AssertGenericDenyAsync(setting);
            using var limit = await SendAsync(
                HttpMethod.Patch, $"/admin/api/participants/{party.Id}", """{"listingLimitOverride":5}""", session, participantToken, noWrite);
            await AssertGenericDenyAsync(limit);
        }

        await using (var noRead = WithPolicy(new DenyingPolicy(FieldAction.Read, FieldClass.EngineSettingValue, FieldClass.ParticipantListingLimit)))
        {
            using var setting = await SendAsync(HttpMethod.Get, Path, null, session, factory: noRead);
            Assert.False((await OkAsync(setting)).TryGetProperty("value", out _));
            using var participant = await SendAsync(HttpMethod.Get, $"/admin/api/participants/{party.Id}", null, session, factory: noRead);
            Assert.False((await OkAsync(participant)).TryGetProperty("listingLimitOverride", out _));
        }

        await AssertSettingUntouchedAsync(auditBefore);
        Assert.Null((await ParticipantAsync(party.Id)).ListingLimitOverride);
    }

    // ---- Spec §7.5: the console's hand-over is not a create ----------------------------------

    // Handing a listing to a participant who is at the limit is allowed: the limit is checked on
    // create only. That participant then cannot create one.
    [Fact]
    public async Task HandingAListingToAParticipantAtTheLimit_IsAllowed_TheLimitIsCheckedOnCreateOnly()
    {
        var session = await NewSessionAsync();
        var receiver = await RegisterAsync();
        var receiverId = Guid.Parse(receiver.Sub["participant:".Length..]);
        var read = await GetParticipantAsync(receiverId, session);
        using (var set = await PatchParticipantAsync(receiverId, new { listingLimitOverride = 1 }, session, read.ETag))
            await OkAsync(set);
        using (var own = await CreateListingAsync(receiver.Client))
            Assert.Equal(HttpStatusCode.Created, own.StatusCode);

        var giver = await SeedParticipantAsync();
        var artifact = Artifact.Create(giver.Sub, [SubjectEntity.Create("Handed over", "given")], "sell");
        await ReadAsync(db =>
        {
            db.Artifacts.Add(artifact);
            return db.SaveChangesAsync();
        });
        var artifactRead = await SendAsync(HttpMethod.Get, $"/admin/api/artifacts/{artifact.Id}", null, session);
        var artifactToken = ETagOf(artifactRead);
        artifactRead.Dispose();

        using var handed = await SendAsync(
            HttpMethod.Patch, $"/admin/api/artifacts/{artifact.Id}",
            JsonSerializer.Serialize(new { ownerParticipantId = receiver.Sub }), session, artifactToken);

        await OkAsync(handed);
        Assert.Equal(2, await ReadAsync(db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == receiver.Sub && a.DeletedAt == null)));
        using var refused = await CreateListingAsync(receiver.Client);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ListingLimitTests.LimitReason(1), (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    // ---- One handle for the row, and a missing row -------------------------------------------

    // The engine and the console find the setting by its key, both of them: under another id the
    // console reads and changes the same row the engine uses at the next create.
    [Fact]
    public async Task TheEngineAndTheConsole_FindTheSettingByItsKey()
    {
        // A new id each run: the audit log keeps its rows, and a database can be used again.
        var otherId = Guid.NewGuid();
        await ReplaceSettingRowAsync(otherId, "1");
        try
        {
            var session = await NewSessionAsync();
            var read = await ReadSettingAsync(session);
            Assert.Equal(otherId, read.Body.GetProperty("id").GetGuid());
            Assert.Equal(1, read.Body.GetProperty("value").GetInt32());
            var page = await PageAsync(AdminSignedInPage.EngineSettings, session);
            Assert.Equal(otherId.ToString("D"), Attribute(page, "record", "data-id"));

            using (var saved = await PatchAsync(new { value = 2 }, session, read.ETag))
                Assert.Equal(otherId, (await OkAsync(saved)).GetProperty("id").GetGuid());
            Assert.Equal("2", (await ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == EngineSetting.ListingLimitKey))).Value);
            Assert.Single(await AuditAsync(otherId));

            var owner = await RegisterAsync();
            for (var i = 0; i < 2; i++)
            {
                using var created = await CreateListingAsync(owner.Client);
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using var refused = await CreateListingAsync(owner.Client);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(ListingLimitTests.LimitReason(2), (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        finally
        {
            await ReplaceSettingRowAsync(EngineSetting.ListingLimitId, "100");
        }
    }

    // With the row missing, the engine uses the default (spec §8.2). The page says so and offers
    // no change; the read and the change find no record.
    [Fact]
    public async Task S_E1_WithTheSettingRowMissing_SaysTheDefaultIsInUse_AndOffersNoChange()
    {
        await ReadAsync(db => db.EngineSettings.Where(s => s.Key == EngineSetting.ListingLimitKey).ExecuteDeleteAsync());
        try
        {
            var session = await NewSessionAsync();
            var html = await PageAsync(AdminSignedInPage.EngineSettings, session);
            Assert.Contains(
                "<p id=\"listing-limit-missing\" class=\"hint\">No listing limit setting is stored, so the default of 100 is in use.</p>",
                html, StringComparison.Ordinal);
            Assert.Contains("<dt>Listing limit</dt><dd>100</dd>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"record\"", html, StringComparison.Ordinal);
            // T13 (spec §11.4): the pause limit's row, a record of its own after this one, still
            // offers its change, with the edit script; the listing limit's part of the page has none.
            Assert.DoesNotContain("edit-button", ListingLimitPart(html), StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"edit-button\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("console-edit.js", ListingLimitPart(html), StringComparison.Ordinal);

            using (var get = await SendAsync(HttpMethod.Get, Path, null, session))
                Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            var auditBefore = await AuditCountAsync();
            using (var patch = await SendAsync(HttpMethod.Patch, Path, """{"value":150}""", session, "\"0-0000000000000000\""))
                Assert.Equal(HttpStatusCode.NotFound, patch.StatusCode);
            Assert.Equal(auditBefore, await AuditCountAsync());
            // T13 (spec §9.1): the pause limit's row, seeded by its migration, stays; the listing
            // limit's is the one missing.
            Assert.False(await ReadAsync(db => db.EngineSettings.AnyAsync(s => s.Id == EngineSetting.ListingLimitId)));
        }
        finally
        {
            await ReplaceSettingRowAsync(EngineSetting.ListingLimitId, "100");
        }
    }

    // ---- S-E1, the settings page, and the override on S-B6 -----------------------------------

    [Fact]
    public async Task S_E1_TheEngineSettingsPage_ShowsTheLimit_InTheAdminEditPattern_WithTheReadsOwnToken()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();

        using var response = await SendAsync(HttpMethod.Get, AdminSignedInPage.EngineSettings, null, session);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var html = await response.Content.ReadAsStringAsync();
        var nonce = Regex.Match(html, "<script src=\"[^\"]+\" nonce=\"([^\"]+)\"").Groups[1].Value;
        Assert.Equal(AdminSignedOutPage.ContentSecurityPolicy(nonce), response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("<title>Engine settings · Dealoware admin</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1 id=\"page-heading\">Engine settings</h1>", html, StringComparison.Ordinal);
        Assert.Matches("<a href=\"/admin/settings/engine\" aria-current=\"page\">Engine settings</a>", html);
        Assert.Single(Regex.Matches(html, "aria-current="));

        // The record the edit script drives: the setting's id, its API and the read's own token.
        Assert.Equal(EngineSetting.ListingLimitId.ToString("D"), Attribute(html, "record", "data-id"));
        Assert.Equal(Path, Attribute(html, "record", "data-api"));
        var token = WebUtility.HtmlDecode(Attribute(html, "record", "data-etag"));
        Assert.Equal((await ReadSettingAsync(session)).ETag, token);
        Assert.Equal(AdminEditCopy.Conflict, WebUtility.HtmlDecode(Attribute(html, "record", "data-conflict")));
        Assert.Equal(AdminConsoleCopy.ChangesSaved, Attribute(html, "record", "data-note-saved"));

        // The value as text, its control hidden beside it, and only the script shows Edit.
        Assert.Contains("<div class=\"view\">100</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"record-actions\" class=\"record-actions\" hidden><button type=\"button\" id=\"edit-button\">Edit</button></div>", html, StringComparison.Ordinal);
        Assert.Contains(
            "<input type=\"text\" id=\"edit-value\" data-key=\"value\" data-number inputmode=\"numeric\" maxlength=\"5\" autocomplete=\"off\" spellcheck=\"false\""
            + " aria-describedby=\"edit-value-hint edit-value-error\" value=\"100\">",
            html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"edit-value\">Listing limit</label>", html, StringComparison.Ordinal);
        // T13 (spec §11.4): the pause limit's row follows, a record of its own; these hold for this one.
        Assert.Single(Regex.Matches(ListingLimitPart(html), "<div class=\"edit\" hidden>"));
        Assert.Equal(["value"], Regex.Matches(ListingLimitPart(html), "data-key=\"([A-Za-z]+)\"").Select(m => m.Groups[1].Value).ToArray());
        Assert.Contains("<form id=\"edit-form\" class=\"edit-form\" autocomplete=\"off\" novalidate>", html, StringComparison.Ordinal);
        Assert.Contains("<dialog id=\"discard-dialog\"", html, StringComparison.Ordinal);
        Assert.Equal(
            ["/admin/auth/admin-request.js", "/admin/assets/console.js", "/admin/assets/session-timer.js", "/admin/auth/admin-dom.js", "/admin/assets/console-edit.js"],
            Regex.Matches(html, "<script src=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray());
        foreach (var banned in new[] { "<style", " style=", " onclick=", " onsubmit=", " onload=", "javascript:" })
            Assert.DoesNotContain(banned, html, StringComparison.OrdinalIgnoreCase);

        // After a change the page shows the new value and the new token.
        using (var saved = await PatchAsync(new { value = 175 }, session, token))
            await OkAsync(saved);
        using var after = await SendAsync(HttpMethod.Get, AdminSignedInPage.EngineSettings, null, session);
        var afterHtml = await after.Content.ReadAsStringAsync();
        Assert.Contains("<div class=\"view\">175</div>", afterHtml, StringComparison.Ordinal);
        Assert.Equal((await ReadSettingAsync(session)).ETag, WebUtility.HtmlDecode(Attribute(afterHtml, "record", "data-etag")));
        await ResetSettingAsync();
    }

    [Fact]
    public async Task S_B6_TheParticipantPage_ShowsTheOverride_WithItsHiddenControl()
    {
        var party = await SeedParticipantAsync();
        var session = await NewSessionAsync();

        var html = await PageAsync($"/admin/participants/{party.Id:D}", session);
        Assert.Contains("<dt>Listing limit</dt><dd><div class=\"view\">Uses the listing limit setting</div>", html, StringComparison.Ordinal);
        Assert.Contains(
            "<input type=\"text\" id=\"edit-listingLimitOverride\" data-key=\"listingLimitOverride\" data-number inputmode=\"numeric\" maxlength=\"5\""
            + " autocomplete=\"off\" spellcheck=\"false\" aria-describedby=\"edit-listingLimitOverride-hint edit-listingLimitOverride-error\" value=\"\">",
            html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"edit-listingLimitOverride\">Listing limit</label>", html, StringComparison.Ordinal);

        var read = await GetParticipantAsync(party.Id, session);
        using (var set = await PatchParticipantAsync(party.Id, new { listingLimitOverride = 12 }, session, read.ETag))
            await OkAsync(set);
        html = await PageAsync($"/admin/participants/{party.Id:D}", session);
        Assert.Contains("<dt>Listing limit</dt><dd><div class=\"view\">12</div>", html, StringComparison.Ordinal);
        Assert.Contains("data-key=\"listingLimitOverride\" data-number inputmode=\"numeric\" maxlength=\"5\" autocomplete=\"off\" spellcheck=\"false\" aria-describedby=\"edit-listingLimitOverride-hint edit-listingLimitOverride-error\" value=\"12\">", html, StringComparison.Ordinal);
    }

    // ---- T10-27: the audit viewer offers EngineSetting, linked to the settings page ----------

    [Fact]
    public async Task T10_27_TheAuditViewer_OffersEngineSetting_AndLinksItsEntriesToTheSettingsPage()
    {
        await ResetSettingAsync();
        var session = await NewSessionAsync();
        using (var saved = await PatchAsync(new { value = 140 }, session, (await ReadSettingAsync(session)).ETag))
            await OkAsync(saved);
        await ResetSettingAsync();
        var entry = (await AuditAsync(EngineSetting.ListingLimitId)).OrderByDescending(a => a.Timestamp).First();

        var list = await PageAsync("/admin/audit?entityType=EngineSetting&limit=200", session);
        Assert.Contains("<option value=\"EngineSetting\" selected>EngineSetting</option>", list, StringComparison.Ordinal);
        Assert.Contains($"<a class=\"id\" href=\"/admin/settings/engine\">{EngineSetting.ListingLimitId:D}</a>", list, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/audit/{entry.Id:D}", list, StringComparison.Ordinal);

        var page = await PageAsync($"/admin/audit/{entry.Id:D}", session);
        Assert.Contains($"<a class=\"id\" href=\"/admin/settings/engine\">{EngineSetting.ListingLimitId:D}</a>", page, StringComparison.Ordinal);
        Assert.Contains("EngineSettingValue", page, StringComparison.Ordinal);

        using var api = await SendAsync(HttpMethod.Get, "/admin/api/audit?entityType=EngineSetting", null, session);
        var items = (await OkAsync(api)).GetProperty("items").EnumerateArray().ToList();
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.Equal("EngineSetting", i.GetProperty("entityType").GetString()));
    }

    // ---- harness -----------------------------------------------------------------------------

    private FakeAdminClock Clock() => _factory.Services.GetRequiredService<FakeAdminClock>();

    /// <summary>The seeded row, as the migration writes it: 100, version 0, never changed.</summary>
    private Task ResetSettingAsync()
        => ReadAsync(db => db.EngineSettings
            .Where(s => s.Id == EngineSetting.ListingLimitId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Value, "100")
                .SetProperty(x => x.Version, 0u)
                .SetProperty(x => x.UpdatedAt, (DateTimeOffset?)null)));

    /// <summary>The listing-limit row, and only it, under this id and value, at version 0, never changed.</summary>
    private Task ReplaceSettingRowAsync(Guid id, string value)
        => ReadAsync(async db =>
        {
            await db.EngineSettings.Where(s => s.Key == EngineSetting.ListingLimitKey).ExecuteDeleteAsync();
            return await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"EngineSettings\" (\"Id\", \"Key\", \"Value\", \"Version\") VALUES ({0}, {1}, {2}, 0)",
                id, EngineSetting.ListingLimitKey, value);
        });

    private Task<EngineSetting> SettingAsync()
        => ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Id == EngineSetting.ListingLimitId));

    private async Task AssertSettingUntouchedAsync(int auditBefore)
    {
        var row = await SettingAsync();
        Assert.Equal("100", row.Value);
        Assert.Equal(0u, row.Version);
        Assert.Null(row.UpdatedAt);
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    private async Task<Participant> SeedParticipantAsync()
    {
        var participant = Participant.Create($"limit-{Guid.NewGuid():N}");
        await ReadAsync(db =>
        {
            db.Participants.Add(participant);
            return db.SaveChangesAsync();
        });
        return participant;
    }

    private sealed record Party(HttpClient Client, string Sub);

    /// <summary>A participant registered through the engine, with a client that signs in with its key.</summary>
    private async Task<Party> RegisterAsync()
    {
        var client = _factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = $"engine-{Guid.NewGuid():N}" });
        Assert.True(response.IsSuccessStatusCode, $"register: {(int)response.StatusCode}");
        var registered = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {registered!.ApiKey}");
        return new Party(client, registered.Sub);
    }

    private static Task<HttpResponseMessage> CreateListingAsync(HttpClient client)
        => client.PostAsync("/artifacts", new StringContent(ListingTestHarness.Body(), Encoding.UTF8, "application/json"));

    private async Task<Guid> NewSessionAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var session = AdminSession.Create(OwnerEmail, "testhmac-not-an-ip", Clock().UtcNow);
        session.MarkTotpVerified();
        db.AdminSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    private async Task<T> ReadAsync<T>(Func<DealowareDbContext, Task<T>> read)
    {
        using var scope = _factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    private Task<Participant> ParticipantAsync(Guid id)
        => ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Id == id));

    private Task<List<AdminAuditEntry>> AuditAsync(Guid entityId)
        => ReadAsync(db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == entityId).ToListAsync());

    private Task<int> AuditCountAsync()
        => ReadAsync(db => db.AdminAuditLog.CountAsync());

    private sealed record DetailRead(JsonElement Body, string ETag);

    private async Task<DetailRead> ReadSettingAsync(Guid session)
    {
        using var response = await SendAsync(HttpMethod.Get, Path, null, session);
        return new DetailRead(await OkAsync(response), ETagOf(response));
    }

    private async Task<DetailRead> GetParticipantAsync(Guid id, Guid session)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/admin/api/participants/{id}", null, session);
        return new DetailRead(await OkAsync(response), ETagOf(response));
    }

    private Task<HttpResponseMessage> PatchAsync(object body, Guid session, string? ifMatch)
        => SendAsync(HttpMethod.Patch, Path, JsonSerializer.Serialize(body), session, ifMatch);

    private Task<HttpResponseMessage> PatchParticipantAsync(Guid id, object body, Guid session, string? ifMatch)
        => SendAsync(HttpMethod.Patch, $"/admin/api/participants/{id}", JsonSerializer.Serialize(body), session, ifMatch);

    private async Task<string> PageAsync(string path, Guid session)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static string Attribute(string html, string id, string name)
    {
        var element = Regex.Match(html, $"<[a-z]+ id=\"{id}\"[^>]*>");
        Assert.True(element.Success, $"No element #{id}");
        var attribute = Regex.Match(element.Value, $" {name}=\"([^\"]*)\"");
        Assert.True(attribute.Success, $"#{id} has no {name}");
        return attribute.Groups[1].Value;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? body,
        Guid? session,
        string? ifMatch = null,
        WebApplicationFactory<Program>? factory = null)
    {
        factory ??= _factory;
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Remove("Origin");

        var request = new HttpRequestMessage(method, path);
        request.Headers.Host = AdminHost;
        var cookies = new List<string>();
        if (session is { } id)
            cookies.Add($"{AdminSessionCookie.Name}={id:D}");
        if (method != HttpMethod.Get)
        {
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            cookies.Add($"{AdminAntiForgeryCookie.Name}={nonce}");
            request.Headers.TryAddWithoutValidation(
                AdminAntiForgeryCookie.HeaderName,
                factory.Services.GetRequiredService<AdminAntiForgeryService>().ComputeRequestToken(nonce));
            request.Headers.TryAddWithoutValidation("Origin", AdminHostOptions.ProductionAdminOrigin);
        }

        if (cookies.Count > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static string ETagOf(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("ETag", out var values), "The reply has no ETag.");
        return Assert.Single(values!);
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task AssertGenericDenyAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(GenericDeny, text);
    }

    private static async Task AssertConflictAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("Conflict", body.GetProperty("error").GetString());
        Assert.Equal(AdminEditCopy.Conflict, body.GetProperty("message").GetString());
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field, string message)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("BadRequest", body.GetProperty("error").GetString());
        var only = Assert.Single(body.GetProperty("fields").EnumerateObject());
        Assert.Equal(field, only.Name);
        Assert.Equal(message, only.Value.GetString());
    }

    private static void AssertEditAudit(AdminAuditEntry audit, string entityType, Guid entityId)
    {
        Assert.Equal(AdminAuditActions.EntityEdit, audit.Action);
        Assert.Equal(entityType, audit.EntityType);
        Assert.Equal(entityId, audit.EntityId);
        Assert.Equal(OwnerEmail, audit.ActorEmail);
        Assert.Null(audit.ReasonClass);
    }

    /// <summary>The snapshot holds exactly these fields; each value is compared as its JSON text or its string.</summary>
    private static void AssertSnapshot(string? snapshot, params (string Field, string? Value)[] expected)
    {
        Assert.NotNull(snapshot);
        var root = JsonDocument.Parse(snapshot).RootElement;
        Assert.Equal(expected.Select(e => e.Field).Order(), root.EnumerateObject().Select(p => p.Name).Order());
        foreach (var (field, value) in expected)
        {
            var actual = root.GetProperty(field);
            var text = actual.ValueKind switch
            {
                JsonValueKind.String => actual.GetString(),
                JsonValueKind.Null => null,
                _ => actual.GetRawText()
            };
            Assert.Equal(value, text);
        }
    }

    /// <summary>
    /// Returns once PostgreSQL shows a connection of this database waiting on
    /// a lock: the second request has reached the row the first one holds.
    /// </summary>
    private async Task WaitUntilARequestWaitsOnARowLockAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var waiting = await ReadAsync(db => db.Database
                .SqlQueryRaw<int>(
                    "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity "
                    + "WHERE datname = current_database() AND wait_event_type = 'Lock'")
                .SingleAsync());
            if (waiting > 0)
                return;
            await Task.Delay(50);
        }

        Assert.Fail("No request came to wait on the row the other transaction holds.");
    }

    private WebApplicationFactory<Program> WithPolicy(IFieldPolicy policy)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton(policy);
        }));
        host.Services.GetRequiredService<FakeAdminClock>().UtcNow = Clock().UtcNow;
        return host;
    }

    /// <summary>
    /// The same host, with the admin write's unit of work wrapped:
    /// <paramref name="beforeTransaction"/> runs once the write has read its
    /// row and matched the token, just before its transaction starts;
    /// <paramref name="afterRowsClaimed"/> inside it, after the claim.
    /// </summary>
    private WebApplicationFactory<Program> WithUnitOfWork(
        Func<Task>? beforeTransaction = null,
        Func<Task>? afterRowsClaimed = null)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp => new HookedUnitOfWork(
                new AdminAuditUnitOfWork(
                    sp.GetRequiredService<DealowareDbContext>(),
                    sp.GetRequiredService<IAdminAuditRepository>()),
                beforeTransaction,
                afterRowsClaimed));
        }));
        host.Services.GetRequiredService<FakeAdminClock>().UtcNow = Clock().UtcNow;
        return host;
    }

    /// <summary>The real policy, except that it refuses one action on the classes given.</summary>
    private sealed class DenyingPolicy(FieldAction denied, params FieldClass[] classes) : IFieldPolicy
    {
        private readonly FieldPolicy _inner = new();

        public bool IsRegistered(FieldClass fieldClass) => _inner.IsRegistered(fieldClass);

        public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
            => !(action == denied && classes.Contains(fieldClass))
               && _inner.Evaluate(principal, fieldClass, action, resourceContext);
    }

    /// <summary>An audit log that cannot be written to.</summary>
    private sealed class FailingAuditRepository : IAdminAuditRepository
    {
        public Task AddAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("audit insert failed");

        public Task SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<(IReadOnlyList<AdminAuditEntry> Items, int Total)> ListPageAsync(
            AdminAuditListCriteria criteria,
            CancellationToken cancellationToken = default)
            => Task.FromResult<(IReadOnlyList<AdminAuditEntry>, int)>(([], 0));
    }

    private sealed class HookedUnitOfWork(
        IAdminAuditUnitOfWork inner,
        Func<Task>? beforeTransaction,
        Func<Task>? afterRowsClaimed) : IAdminAuditUnitOfWork
    {
        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            AdminAuditEntry auditEntry,
            CancellationToken cancellationToken = default)
            => ExecutePairedAsync(mutateAsync, [auditEntry], cancellationToken);

        public async Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            IReadOnlyList<AdminAuditEntry> auditEntries,
            CancellationToken cancellationToken = default)
        {
            if (beforeTransaction is not null)
                await beforeTransaction();

            await inner.ExecutePairedAsync(
                async ct =>
                {
                    await mutateAsync(ct);
                    if (afterRowsClaimed is not null)
                        await afterRowsClaimed();
                },
                auditEntries,
                cancellationToken);
        }
    }

    /// <summary>
    /// S-E1 up to the pause limit's part (T13 spec §11.4: its row is a record of its own after the
    /// listing limit's), so the listing limit's record is checked alone.
    /// </summary>
    private static string ListingLimitPart(string html)
    {
        var ends = new[] { "<p id=\"pause-limit-missing\"", "<div id=\"record-pause\"", "<dl id=\"details-pause\"" }
            .Select(marker => html.IndexOf(marker, StringComparison.Ordinal))
            .Where(i => i >= 0)
            .ToList();
        Assert.NotEmpty(ends);
        return html[..ends.Min()];
    }
}
