using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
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
public sealed class PlatformDefaultsWebApplicationFactory : IsolatedWebApplicationFactory
{
    public const string OwnerEmail = "owner@example.test";

    protected override string? PostgresDatabaseName => "dealoware_ci_platform_defaults";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CoreOwner:Email", OwnerEmail);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>
/// T63-17 and the console's part of T63-18 (E5.9, A8, task document 2.5, 2.15, 3.1 to 3.4): the
/// operator's API for the platform default strategies and its page, through the real routes and
/// the real session gate. List, read with <c>ETag</c>, create (201, <c>entity_create</c>, the
/// guidance as its length and SHA-256), change with <c>If-Match</c> (428, 409 stale,
/// <c>entity_edit</c>), the in-use choice (two audit rows under one correlation id), the refusals
/// of 3.3 and 3.4, the 101st row, the two-step delete and the row in use that cannot be deleted;
/// the audit viewer's <c>entity_create</c>, record type and link; the page, its nav entry, and
/// the operator's text shown as text. The denials of every new route are
/// <c>AdminRouteDenialTests</c>' (the route table); the browser's part is
/// <c>e2e/console/platform-defaults.spec.ts</c>.
/// <para>
/// The rows are shared by every test here, so each test starts from the five seeded built-ins
/// and nothing else. The PostgreSQL CI job runs this class by its name, on its own database.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class AdminPlatformDefaultsTests : IClassFixture<PlatformDefaultsWebApplicationFactory>
{
    private const string AdminHost = AdminHostOptions.ProductionAdminHost;
    private const string OwnerEmail = PlatformDefaultsWebApplicationFactory.OwnerEmail;
    private const string Base = AdminPlatformDefaultsEndpoints.BasePath;
    private const string PagePath = AdminSignedInPage.DefaultStrategies;
    private const string GenericDeny = """{"error":"BadRequest"}""";
    private const string ScriptName = "<script>alert(1)</script>";
    private const string ImageName = "\"><img src=x onerror=alert(1)>";

    private readonly PlatformDefaultsWebApplicationFactory _factory;

    public AdminPlatformDefaultsTests(PlatformDefaultsWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T63-17: the reads ------------------------------------------------------------------

    [Fact]
    public async Task T63_17_TheList_HoldsTheFiveBuiltIns_ByType_InUseFirst_WithTheirGuardrails()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var own = await CreateAsync(session, NegotiationTypes.Service, "A service draft");

        using var response = await SendAsync(HttpMethod.Get, Base, null, session);

        var body = await OkAsync(response);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(6, body.GetProperty("total").GetInt32());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(
            [
                PlatformDefaultBuiltIns.SaleId, PlatformDefaultBuiltIns.RentalId, PlatformDefaultBuiltIns.ServiceId, own,
                PlatformDefaultBuiltIns.ExchangeId, PlatformDefaultBuiltIns.OtherId
            ],
            items.Select(i => i.GetProperty("id").GetGuid()).ToArray());

        var sale = items[0];
        Assert.Equal(
            ["id", "type", "name", "strategyBody", "inUse", "builtIn", "guardrails", "version", "createdAt", "updatedAt"],
            sale.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("sale", sale.GetProperty("type").GetString());
        Assert.Equal(PlatformDefaultBuiltIns.SaleName, sale.GetProperty("name").GetString());
        Assert.Equal(PlatformDefaultBuiltIns.SaleBody, sale.GetProperty("strategyBody").GetString());
        Assert.True(sale.GetProperty("inUse").GetBoolean());
        Assert.True(sale.GetProperty("builtIn").GetBoolean());
        Assert.Equal(0u, sale.GetProperty("version").GetUInt32());
        var guardrails = sale.GetProperty("guardrails");
        Assert.Equal(
            ["maxRounds", "endsAfterMinutes", "acceptNeedsOwner", "acceptedTerms", "stricterAfterDeal"],
            guardrails.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(8, guardrails.GetProperty("maxRounds").GetInt32());
        Assert.Equal(20_160, guardrails.GetProperty("endsAfterMinutes").GetInt32());
        Assert.True(guardrails.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.Equal(0, guardrails.GetProperty("acceptedTerms").GetArrayLength());
        Assert.False(guardrails.GetProperty("stricterAfterDeal").GetBoolean());

        var draft = items[3];
        Assert.False(draft.GetProperty("inUse").GetBoolean());
        Assert.False(draft.GetProperty("builtIn").GetBoolean());
    }

    [Fact]
    public async Task T63_17_TheRead_GivesTheRowWithItsETag_AndADeletedOrUnknownRowIs404()
    {
        await ResetAsync();
        var session = await NewSessionAsync();

        var read = await ReadAsync(PlatformDefaultBuiltIns.ExchangeId, session);
        Assert.Equal("exchange", read.Body.GetProperty("type").GetString());
        Assert.Matches("^\"0-[0-9a-f]{16}\"$", read.ETag);

        using (var unknown = await SendAsync(HttpMethod.Get, $"{Base}/{Guid.NewGuid():D}", null, session))
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var own = await CreateAsync(session, NegotiationTypes.Exchange, "Gone soon");
        await DeleteThroughTheConsoleAsync(own, session);
        using (var deleted = await SendAsync(HttpMethod.Get, $"{Base}/{own:D}", null, session))
            Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
    }

    // ---- T63-17: the create -----------------------------------------------------------------

    [Fact]
    public async Task T63_17_ACreate_Is201_WithLocationAndETag_NotInUse_AndOneEntityCreateRow_GuidanceAsLengthAndHash()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        const string guidance = "Ask for the handover date first, then agree the rest one point at a time.";

        using var response = await PostAsync(new
        {
            type = "rental",
            name = "A rental draft",
            strategyBody = guidance,
            guardrails = new { maxRounds = 6, endsAfterMinutes = 1_440, acceptedTerms = new[] { "Handover on a weekday" }, stricterAfterDeal = true }
        }, session);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"{Base}/{id:D}", response.Headers.Location?.ToString());
        Assert.Matches("^\"0-[0-9a-f]{16}\"$", ETagOf(response));
        Assert.Equal("rental", body.GetProperty("type").GetString());
        Assert.Equal("A rental draft", body.GetProperty("name").GetString());
        Assert.Equal(guidance, body.GetProperty("strategyBody").GetString());
        Assert.False(body.GetProperty("inUse").GetBoolean());
        Assert.False(body.GetProperty("builtIn").GetBoolean());
        Assert.Equal(0u, body.GetProperty("version").GetUInt32());
        var guardrails = body.GetProperty("guardrails");
        Assert.Equal(6, guardrails.GetProperty("maxRounds").GetInt32());
        Assert.Equal(1_440, guardrails.GetProperty("endsAfterMinutes").GetInt32());
        Assert.True(guardrails.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.Equal(["Handover on a weekday"], guardrails.GetProperty("acceptedTerms").EnumerateArray().Select(t => t.GetString()).ToArray());
        Assert.True(guardrails.GetProperty("stricterAfterDeal").GetBoolean());

        // The read gives the same token.
        Assert.Equal(ETagOf(response), (await ReadAsync(id, session)).ETag);
        // The built-in of its type stays the one in use.
        Assert.True((await RowAsync(PlatformDefaultBuiltIns.RentalId)).InUse);

        var audit = Assert.Single(await AuditAsync(id));
        Assert.Equal(AdminAuditActions.EntityCreate, audit.Action);
        Assert.Equal(AdminPlatformDefaultsEndpoints.AuditEntityType, audit.EntityType);
        Assert.Equal(OwnerEmail, audit.ActorEmail);
        Assert.Null(audit.BeforeSnapshot);
        Assert.Null(audit.ReasonClass);
        Assert.NotNull(audit.AfterSnapshot);
        var after = JsonDocument.Parse(audit.AfterSnapshot!).RootElement;
        var strategy = after.GetProperty("PlatformDefaultStrategy");
        Assert.Equal("rental", strategy.GetProperty("type").GetString());
        Assert.Equal("A rental draft", strategy.GetProperty("name").GetString());
        Assert.False(strategy.GetProperty("inUse").GetBoolean());
        Assert.False(strategy.GetProperty("builtIn").GetBoolean());
        // The guidance is its length and SHA-256 only, never its text.
        var kept = after.GetProperty("PlatformDefaultGuidance");
        Assert.Equal(["length", "sha256"], kept.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(guidance.Length, kept.GetProperty("length").GetInt32());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(guidance))), kept.GetProperty("sha256").GetString());
        Assert.DoesNotContain("handover date", audit.AfterSnapshot, StringComparison.Ordinal);
        Assert.Equal(0, after.GetProperty("EntityVersion").GetInt32());
    }

    public static TheoryData<string, object, string, string> CreateRefusals => new()
    {
        { "lowestValue", Guardrails(new() { ["lowestValue"] = 10 }), "lowestValue", PlatformDefaultRules.NoPrice },
        { "highestValue", Guardrails(new() { ["highestValue"] = 20 }), "highestValue", PlatformDefaultRules.NoPrice },
        { "currency", Guardrails(new() { ["currency"] = "EUR" }), "currency", PlatformDefaultRules.NoPrice },
        { "acceptNeedsOwner", Guardrails(new() { ["acceptNeedsOwner"] = false }), "acceptNeedsOwner", PlatformDefaultRules.NoPrice },
        { "latestEndAt", Guardrails(new() { ["latestEndAt"] = "2027-03-01T00:00:00Z" }), "latestEndAt", PlatformDefaultRules.NoPrice },
        { "noLimit", Guardrails(new() { ["noLimit"] = true }), "noLimit", PlatformDefaultRules.MustEnd },
        { "no end time", Guardrails(new() { ["endsAfterMinutes"] = null }, keepMinutes: false), "endsAfterMinutes", PlatformDefaultRules.MustEnd },
        { "end time 0", Guardrails(new() { ["endsAfterMinutes"] = 0 }), "endsAfterMinutes", PlatformDefaultRules.MustEnd },
        { "end time 525601", Guardrails(new() { ["endsAfterMinutes"] = 525_601 }), "endsAfterMinutes", PlatformDefaultRules.MustEnd },
        { "unknown type", NewBody(type: "barter"), "type", PlatformDefaultRules.TypeNotKnown },
        { "long guidance", NewBody(body: new string('a', 10_001)), "strategyBody", StrategyRules.BodyTooLong },
        { "guidance with an email", NewBody(body: "Write to trader@example.test for the rest."), "strategyBody", PlatformDefaultRules.BodyHasContactDetails },
        { "name with an email", NewBody(name: "Ask trader@example.test"), "name", PlatformDefaultRules.NameHasContactDetails },
        { "term with an email", Guardrails(new() { ["acceptedTerms"] = new[] { "Mail trader@example.test" } }), "acceptedTerms", OfferTerms.ContactDetails },
    };

    [Theory]
    [MemberData(nameof(CreateRefusals))]
    public async Task T63_17_ACreate_BreakingARule_Is400_WithItsSentence_AndWritesNothing(string why, object body, string field, string sentence)
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var auditBefore = await AuditCountAsync();

        using var response = await PostAsync(body, session);

        var fields = await FieldsAsync(response);
        Assert.True(fields.ContainsKey(field), $"{why}: {string.Join(", ", fields.Keys)}");
        Assert.Contains(sentence, fields[field], StringComparison.Ordinal);
        Assert.Equal(5, await LiveCountAsync());
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Fact]
    public async Task T63_17_ACreate_WithAMemberNoRuleNames_OrInUse_OrNotAnObject_IsTheGeneric400()
    {
        await ResetAsync();
        var session = await NewSessionAsync();

        foreach (var body in new[]
                 {
                     """{"type":"sale","name":"x","guardrails":{"endsAfterMinutes":60},"colour":"red"}""",
                     """{"type":"sale","name":"x","guardrails":{"endsAfterMinutes":60},"inUse":true}""",
                     """{"type":"sale","name":"x","guardrails":{"endsAfterMinutes":60,"walkAway":1}}""",
                     """{"type":"sale","name":"x","name":"y","guardrails":{"endsAfterMinutes":60}}""",
                     """["sale"]""",
                     "not json"
                 })
        {
            using var response = await SendAsync(HttpMethod.Post, Base, body, session);
            await AssertGenericDenyAsync(response);
        }

        Assert.Equal(5, await LiveCountAsync());
    }

    [Fact]
    public async Task T63_17_The101stRow_Is409_WithItsSentence_AndNothingIsWritten()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        await AddRowsAsync(PlatformDefaultStrategy.MaxLive - 5);
        Assert.Equal(PlatformDefaultStrategy.MaxLive, await LiveCountAsync());
        var auditBefore = await AuditCountAsync();

        using (var refused = await PostAsync(NewBody(), session))
        {
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True(refused.StatusCode == HttpStatusCode.Conflict, $"{(int)refused.StatusCode}: {text}");
            Assert.Equal(PlatformDefaultRules.TooMany, JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
        }

        Assert.Equal(PlatformDefaultStrategy.MaxLive, await LiveCountAsync());
        Assert.Equal(auditBefore, await AuditCountAsync());

        // A deleted row frees its place.
        var spare = (await ReadAllAsync()).First(r => !r.IsBuiltIn).Id;
        await DeleteThroughTheConsoleAsync(spare, session);
        using var created = await PostAsync(NewBody(), session);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    // ---- T63-17: the change -----------------------------------------------------------------

    [Fact]
    public async Task T63_17_AChange_NeedsIfMatch_428Without_409Stale_ThenSavesWithOneEntityEditRow()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var id = await CreateAsync(session, NegotiationTypes.Sale, "First name");
        var read = await ReadAsync(id, session);

        using (var missing = await PatchAsync(id, new { name = "Second name" }, session, ifMatch: null))
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        using (var malformed = await PatchAsync(id, new { name = "Second name" }, session, ifMatch: "not-a-token"))
            await AssertGenericDenyAsync(malformed);

        using (var saved = await PatchAsync(id, new { name = "Second name", guardrails = new { maxRounds = 4 } }, session, read.ETag))
        {
            var body = await OkAsync(saved);
            Assert.Equal("Second name", body.GetProperty("name").GetString());
            Assert.Equal(4, body.GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
            Assert.Equal(1u, body.GetProperty("version").GetUInt32());
            Assert.Matches("^\"1-[0-9a-f]{16}\"$", ETagOf(saved));
        }

        var edit = Assert.Single((await AuditAsync(id)).Where(a => a.Action == AdminAuditActions.EntityEdit));
        Assert.Equal(AdminPlatformDefaultsEndpoints.AuditEntityType, edit.EntityType);
        Assert.Null(edit.CorrelationId);
        Assert.Equal("First name", JsonDocument.Parse(edit.BeforeSnapshot!).RootElement.GetProperty("PlatformDefaultStrategy").GetProperty("name").GetString());
        Assert.Equal("Second name", JsonDocument.Parse(edit.AfterSnapshot!).RootElement.GetProperty("PlatformDefaultStrategy").GetProperty("name").GetString());

        // The first token is stale now: 409, nothing changed.
        var auditBefore = await AuditCountAsync();
        using (var stale = await PatchAsync(id, new { name = "Third name" }, session, read.ETag))
            await AssertConflictAsync(stale);
        Assert.Equal("Second name", (await RowAsync(id)).Name);
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Fact]
    public async Task T63_17_AChange_OfTheType_OrInUseFalse_OrAPrice_OrNoLimit_Is400_AndNothingChanges()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var read = await ReadAsync(PlatformDefaultBuiltIns.SaleId, session);
        var auditBefore = await AuditCountAsync();

        using (var type = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { type = "rental" }, session, read.ETag))
            Assert.Equal(PlatformDefaultRules.TypeFixed, (await FieldsAsync(type))["type"]);
        using (var notInUse = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { inUse = false }, session, read.ETag))
            Assert.Equal(PlatformDefaultRules.ChooseAnother, (await FieldsAsync(notInUse))["inUse"]);
        using (var price = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { guardrails = new { currency = "EUR" } }, session, read.ETag))
            Assert.Equal(PlatformDefaultRules.NoPrice, (await FieldsAsync(price))["currency"]);
        using (var noLimit = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { guardrails = new { noLimit = true } }, session, read.ETag))
            Assert.Equal(PlatformDefaultRules.MustEnd, (await FieldsAsync(noLimit))["noLimit"]);
        using (var contact = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { strategyBody = "Call trader@example.test." }, session, read.ETag))
            Assert.Equal(PlatformDefaultRules.BodyHasContactDetails, (await FieldsAsync(contact))["strategyBody"]);
        using (var term = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { guardrails = new { acceptedTerms = new[] { "Mail trader@example.test" } } }, session, read.ETag))
            Assert.Contains(OfferTerms.ContactDetails, (await FieldsAsync(term))["acceptedTerms"], StringComparison.Ordinal);
        using (var same = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { name = PlatformDefaultBuiltIns.SaleName }, session, read.ETag))
            Assert.Equal(AdminEditCopy.NoChanges, (await FieldsAsync(same))[AdminEditCopy.FormKey]);
        using (var empty = await PatchAsync(PlatformDefaultBuiltIns.SaleId, new { }, session, read.ETag))
            Assert.Equal(AdminEditCopy.NoChanges, (await FieldsAsync(empty))[AdminEditCopy.FormKey]);

        var row = await RowAsync(PlatformDefaultBuiltIns.SaleId);
        Assert.Equal(0u, row.Version);
        Assert.True(row.InUse);
        Assert.Equal(PlatformDefaultBuiltIns.SaleName, row.Name);
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Fact]
    public async Task T63_17_ChoosingARowInUse_ClearsTheOtherOfItsType_WithTwoEntityEditRowsUnderOneCorrelationId()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var id = await CreateAsync(session, NegotiationTypes.Service, "The new service default");
        var read = await ReadAsync(id, session);

        using (var chosen = await PatchAsync(id, new { inUse = true }, session, read.ETag))
        {
            var body = await OkAsync(chosen);
            Assert.True(body.GetProperty("inUse").GetBoolean());
            Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        }

        var builtIn = await RowAsync(PlatformDefaultBuiltIns.ServiceId);
        Assert.False(builtIn.InUse);
        Assert.Null(builtIn.DeletedAt);
        Assert.Equal(1u, builtIn.Version);
        var inUse = (await ReadAllAsync()).Where(r => r.NegotiationType == NegotiationTypes.Service && r.InUse && r.DeletedAt == null).ToList();
        Assert.Equal(id, Assert.Single(inUse).Id);
        // The other types keep their built-ins.
        Assert.True((await RowAsync(PlatformDefaultBuiltIns.SaleId)).InUse);

        var set = Assert.Single((await AuditAsync(id)).Where(a => a.Action == AdminAuditActions.EntityEdit));
        var cleared = Assert.Single(await AuditAsync(PlatformDefaultBuiltIns.ServiceId));
        Assert.Equal(AdminAuditActions.EntityEdit, cleared.Action);
        Assert.NotNull(set.CorrelationId);
        Assert.Equal(set.CorrelationId, cleared.CorrelationId);
        Assert.True(JsonDocument.Parse(set.AfterSnapshot!).RootElement.GetProperty("PlatformDefaultStrategy").GetProperty("inUse").GetBoolean());
        Assert.True(JsonDocument.Parse(cleared.BeforeSnapshot!).RootElement.GetProperty("PlatformDefaultStrategy").GetProperty("inUse").GetBoolean());
        Assert.False(JsonDocument.Parse(cleared.AfterSnapshot!).RootElement.GetProperty("PlatformDefaultStrategy").GetProperty("inUse").GetBoolean());
        Assert.Equal(1, JsonDocument.Parse(cleared.AfterSnapshot!).RootElement.GetProperty("EntityVersion").GetInt32());

        // The list shows the chosen one first in its type.
        using var list = await SendAsync(HttpMethod.Get, Base, null, session);
        var ids = (await OkAsync(list)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(ids.IndexOf(PlatformDefaultBuiltIns.ServiceId) - 1, ids.IndexOf(id));

        // The built-in's old token is stale; choosing it again with a fresh one gives it back its place.
        var again = await ReadAsync(PlatformDefaultBuiltIns.ServiceId, session);
        using (var back = await PatchAsync(PlatformDefaultBuiltIns.ServiceId, new { inUse = true }, session, again.ETag))
            Assert.True((await OkAsync(back)).GetProperty("inUse").GetBoolean());
        Assert.False((await RowAsync(id)).InUse);
    }

    [PostgresOnlyFact]
    public async Task T63_17_TwoInUseChoicesOfOneType_AtOnce_BothSave_TheSecondSeesTheFirst_AndExactlyOneIsInUse()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var first = await CreateAsync(session, NegotiationTypes.Exchange, "Exchange one");
        var second = await CreateAsync(session, NegotiationTypes.Exchange, "Exchange two");
        var firstTag = (await ReadAsync(first, session)).ETag;
        var secondTag = (await ReadAsync(second, session)).ETag;

        var replies = await Task.WhenAll(
            Task.Run(() => PatchAsync(first, new { inUse = true }, session, firstTag)),
            Task.Run(() => PatchAsync(second, new { inUse = true }, session, secondTag)));
        try
        {
            // They queue on the type's built-in row (2.15): neither is refused.
            foreach (var reply in replies)
                await OkAsync(reply);
        }
        finally
        {
            foreach (var reply in replies)
                reply.Dispose();
        }

        var rows = (await ReadAllAsync()).Where(r => r.NegotiationType == NegotiationTypes.Exchange && r.DeletedAt == null).ToList();
        var inUse = Assert.Single(rows, r => r.InUse);
        Assert.Contains(inUse.Id, new[] { first, second });
        // The one that went first was chosen, then cleared by the second: two versions on.
        var other = Assert.Single(rows, r => r.Id == (inUse.Id == first ? second : first));
        Assert.Equal((false, 2u), (other.InUse, other.Version));
        var builtIn = Assert.Single(rows, r => r.Id == PlatformDefaultBuiltIns.ExchangeId);
        Assert.Equal((false, 1u), (builtIn.InUse, builtIn.Version));
    }

    // ---- T63-17: the delete -----------------------------------------------------------------

    [Fact]
    public async Task T63_17_TheIntentAndTheDeleteWithItsToken_SoftDeleteTheRow_WithOneEntityDeleteRow()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var id = await CreateAsync(session, NegotiationTypes.Other, "A general draft");

        var token = await IntentAsync(id, session);

        using (var noToken = await SendAsync(HttpMethod.Delete, $"{Base}/{id:D}", null, session))
            Assert.Equal(HttpStatusCode.PreconditionRequired, noToken.StatusCode);
        using (var wrongToken = await DeleteAsync(id, session, new string('0', 64)))
            Assert.Equal(HttpStatusCode.Conflict, wrongToken.StatusCode);
        Assert.Null((await RowAsync(id)).DeletedAt);

        using (var deleted = await DeleteAsync(id, session, token))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var row = await RowAsync(id);
        Assert.NotNull(row.DeletedAt);
        Assert.False(row.InUse);
        var audit = Assert.Single((await AuditAsync(id)).Where(a => a.Action == AdminAuditActions.EntityDelete));
        Assert.Equal(AdminPlatformDefaultsEndpoints.AuditEntityType, audit.EntityType);
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(audit.BeforeSnapshot!).RootElement.GetProperty("SoftDeletedAt").ValueKind);
        Assert.Equal(JsonValueKind.String, JsonDocument.Parse(audit.AfterSnapshot!).RootElement.GetProperty("SoftDeletedAt").ValueKind);

        // The token is used: a second delete is refused, and the row is no longer listed.
        using (var again = await DeleteAsync(id, session, token))
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(5, await LiveCountAsync());
    }

    [Fact]
    public async Task T63_17_TheRowInUse_CannotBeDeleted_TheIntentAndTheDeleteAre409_AndNothingIsDeleted()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var auditBefore = await AuditCountAsync();

        using (var intent = await SendAsync(HttpMethod.Post, $"{Base}/{PlatformDefaultBuiltIns.SaleId:D}/delete-intent", null, session))
            await AssertInUseAsync(intent);
        Assert.Equal(auditBefore, await AuditCountAsync());

        // A token taken while the row was not in use: the row is chosen meanwhile, and the delete is refused.
        var id = await CreateAsync(session, NegotiationTypes.Sale, "Soon in use");
        var token = await IntentAsync(id, session);
        using (var chosen = await PatchAsync(id, new { inUse = true }, session, (await ReadAsync(id, session)).ETag))
            await OkAsync(chosen);
        auditBefore = await AuditCountAsync();

        using (var refused = await DeleteAsync(id, session, token))
            await AssertInUseAsync(refused);

        var row = await RowAsync(id);
        Assert.Null(row.DeletedAt);
        Assert.True(row.InUse);
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    // ---- T63-17: the audit viewer -----------------------------------------------------------

    [Fact]
    public async Task T63_17_TheAuditViewer_ListsEntityCreate_WithOutcomeSuccess()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var id = await CreateAsync(session, NegotiationTypes.Rental, "Audited");

        using var response = await SendAsync(HttpMethod.Get, "/admin/api/audit?action=entity_create&limit=200", null, session);

        var items = (await OkAsync(response)).GetProperty("items").EnumerateArray().ToList();
        var entry = Assert.Single(items, i => i.GetProperty("entityId").GetString() == id.ToString("D"));
        Assert.Equal(AdminAuditActions.EntityCreate, entry.GetProperty("action").GetString());
        Assert.Equal("success", entry.GetProperty("outcome").GetString());
        Assert.Equal(AdminPlatformDefaultsEndpoints.AuditEntityType, entry.GetProperty("entityType").GetString());
        Assert.All(items, i => Assert.Equal(AdminAuditActions.EntityCreate, i.GetProperty("action").GetString()));
    }

    // ---- T63-18: the page, the nav, the audit viewer's link, the text shown as text -------------

    [Fact]
    public async Task T63_18_ThePage_ListsTheRowsByType_InTheNavAfterEngineSettings_WithItsScript()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var own = await CreateAsync(session, NegotiationTypes.Sale, "A sale draft");

        var html = await PageAsync(PagePath, session);

        Assert.Contains("<title>Default strategies · Dealoware admin</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains(">Default strategies</h1>", html, StringComparison.Ordinal);
        // The nav: Engine settings, then Default strategies (marked), then Security settings.
        var engine = html.IndexOf("href=\"/admin/settings/engine\"", StringComparison.Ordinal);
        var defaults = html.IndexOf($"href=\"{PagePath}\" aria-current=\"page\"", StringComparison.Ordinal);
        var security = html.IndexOf("href=\"/admin/settings/security\"", StringComparison.Ordinal);
        Assert.True(engine >= 0 && defaults > engine && security > defaults, $"{engine} {defaults} {security}");

        // A section per type, in order, each with its rows; the one in use first.
        var headings = Regex.Matches(html, "<h2 id=\"pd-type-([a-z]+)\">").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(NegotiationTypes.All, headings);
        var saleRow = html.IndexOf($"id=\"{AdminPlatformDefaultsPage.RowId(PlatformDefaultBuiltIns.SaleId)}\"", StringComparison.Ordinal);
        var ownRow = html.IndexOf($"id=\"{AdminPlatformDefaultsPage.RowId(own)}\"", StringComparison.Ordinal);
        var rentalHeading = html.IndexOf("<h2 id=\"pd-type-rental\">", StringComparison.Ordinal);
        Assert.True(saleRow > 0 && ownRow > saleRow && rentalHeading > ownRow, $"{saleRow} {ownRow} {rentalHeading}");
        foreach (var builtIn in PlatformDefaultBuiltIns.All)
            Assert.Contains($"<h3 id=\"{AdminPlatformDefaultsPage.RowId(builtIn.Id)}-heading\" class=\"pd-name\">{builtIn.Name}</h3>", html, StringComparison.Ordinal);

        // Each row carries its edit token; the row in use offers no Use and no Delete.
        var token = (await ReadAsync(own, session)).ETag;
        Assert.Contains($"data-id=\"{own:D}\" data-etag=\"{WebUtility.HtmlEncode(token)}\"", html, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(html, "class=\"secondary pd-use\""));
        Assert.Single(Regex.Matches(html, "class=\"secondary pd-delete\""));

        Assert.Contains("id=\"pd-new-form\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"pd-delete-dialog\"", html, StringComparison.Ordinal);
        Assert.Contains($"<script src=\"{AdminPlatformDefaultsPage.ScriptPath}\"", html, StringComparison.Ordinal);
        // The live region keeps the space of the note the script says a moment after a change has
        // loaded the page anew, so the list does not move when it is said.
        Assert.Contains(LiveRegion("live live-reserved"), html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T63_18_WithoutTheWrite_ThePageOnlyReads_WithNoScript_AndKeepsNoSpaceForANote()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        await using var readOnly = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(FieldAction.Write, FieldClass.PlatformDefaultStrategy));
        }));
        readOnly.Services.GetRequiredService<FakeAdminClock>().UtcNow = Clock().UtcNow;

        var html = await PageAsync(PagePath, session, readOnly);

        foreach (var builtIn in PlatformDefaultBuiltIns.All)
            Assert.Contains($"<h3 id=\"{AdminPlatformDefaultsPage.RowId(builtIn.Id)}-heading\" class=\"pd-name\">{builtIn.Name}</h3>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-etag=", html, StringComparison.Ordinal);
        Assert.DoesNotContain("pd-actions", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"pd-new-form\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"pd-delete-dialog\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(AdminPlatformDefaultsPage.ScriptPath, html, StringComparison.Ordinal);
        // No script says a note here, so no space is kept for one.
        Assert.Contains(LiveRegion("live"), html, StringComparison.Ordinal);
    }

    private static string LiveRegion(string classes)
        => $"<p id=\"{AdminSignedInPage.LiveRegionId}\" class=\"{classes}\" role=\"status\" aria-live=\"polite\"></p>";

    [Fact]
    public async Task T63_18_AScriptOrAnImageTag_InANameOrAGuidance_IsShownAsText_OnThePageAndInTheAuditViewer()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var first = await CreateAsync(session, NegotiationTypes.Exchange, ScriptName, ImageName);
        var second = await CreateAsync(session, NegotiationTypes.Exchange, ImageName, ScriptName);

        var html = await PageAsync(PagePath, session);
        foreach (var raw in new[] { ScriptName, ImageName })
            Assert.DoesNotContain(raw, html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Equal(Regex.Matches(html, "<script src=").Count, Regex.Matches(html, "<script").Count);
        Assert.Contains($"class=\"pd-name\">{WebUtility.HtmlEncode(ScriptName)}</h3>", html, StringComparison.Ordinal);
        Assert.Contains($"class=\"pd-name\">{WebUtility.HtmlEncode(ImageName)}</h3>", html, StringComparison.Ordinal);
        Assert.Contains($"<span class=\"free-text pd-guidance\">{WebUtility.HtmlEncode(ImageName)}</span>", html, StringComparison.Ordinal);
        Assert.Contains($"<span class=\"free-text pd-guidance\">{WebUtility.HtmlEncode(ScriptName)}</span>", html, StringComparison.Ordinal);

        foreach (var (id, name) in new[] { (first, ScriptName), (second, ImageName) })
        {
            var entry = Assert.Single(await AuditAsync(id));
            var page = await PageAsync($"/admin/audit/{entry.Id:D}", session);
            // The record's fields are one JSON value on the entry page, its text escaped as JSON escapes it.
            Assert.Contains(WebUtility.HtmlEncode(JsonSerializer.Serialize(name)[1..^1]), page, StringComparison.Ordinal);
            foreach (var raw in new[] { ScriptName, ImageName })
                Assert.DoesNotContain(raw, page, StringComparison.Ordinal);
            Assert.DoesNotContain("<img", page, StringComparison.Ordinal);
            Assert.Equal(Regex.Matches(page, "<script src=").Count, Regex.Matches(page, "<script").Count);
        }
    }

    [Fact]
    public async Task T63_18_TheAuditViewer_OffersPlatformDefaultStrategy_AndLinksItsEntriesToTheRowOnThePage()
    {
        await ResetAsync();
        var session = await NewSessionAsync();
        var id = await CreateAsync(session, NegotiationTypes.Rental, "Linked");
        var entry = Assert.Single(await AuditAsync(id));
        var link = $"<a class=\"id\" href=\"{PagePath}#{AdminPlatformDefaultsPage.RowId(id)}\">{id:D}</a>";

        var list = await PageAsync("/admin/audit?entityType=PlatformDefaultStrategy&limit=200", session);
        Assert.Contains("<option value=\"PlatformDefaultStrategy\" selected>PlatformDefaultStrategy</option>", list, StringComparison.Ordinal);
        Assert.Contains(link, list, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/audit/{entry.Id:D}", list, StringComparison.Ordinal);

        var page = await PageAsync($"/admin/audit/{entry.Id:D}", session);
        Assert.Contains(link, page, StringComparison.Ordinal);

        using (var api = await SendAsync(HttpMethod.Get, "/admin/api/audit?entityType=PlatformDefaultStrategy", null, session))
        {
            var items = (await OkAsync(api)).GetProperty("items").EnumerateArray().ToList();
            Assert.NotEmpty(items);
            Assert.All(items, i => Assert.Equal(AdminPlatformDefaultsEndpoints.AuditEntityType, i.GetProperty("entityType").GetString()));
        }

        // Once the row is deleted, its entries name it, with no link, marked deleted.
        await DeleteThroughTheConsoleAsync(id, session);
        var after = await PageAsync($"/admin/audit/{entry.Id:D}", session);
        Assert.DoesNotContain(link, after, StringComparison.Ordinal);
        Assert.Contains($"<span class=\"id\">{id:D}</span>", after, StringComparison.Ordinal);
    }

    // ---- harness -----------------------------------------------------------------------------

    private FakeAdminClock Clock() => _factory.Services.GetRequiredService<FakeAdminClock>();

    /// <summary>The five built-ins as the seed writes them, and no other row.</summary>
    [Fact]
    public void T63_18_PlatformDefaultsScript_KeepsToTheHouseRules()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Dealoware.Api", AdminSignedInPage.AssetFolder, "console-platform-defaults.js"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (var banned in new[]
                 {
                     "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "localStorage", "sessionStorage",
                     "indexedDB", "document.cookie", "mode:", "eval(", "new Function", "setInterval", "XMLHttpRequest",
                     ".submit()", "confirm(", "alert(", "prompt(", "beforeunload"
                 })
        {
            Assert.DoesNotContain(banned, script, StringComparison.Ordinal);
        }

        // One place sends: with the anti-forgery token, following no redirect.
        Assert.Single(Regex.Matches(script, @"fetch\("));
        Assert.Contains("\"X-CSRF-TOKEN\": csrfToken()", script, StringComparison.Ordinal);
        Assert.Contains("redirect: \"error\"", script, StringComparison.Ordinal);
        Assert.Contains("var SESSION_ENDED = \"" + AdminSignInPages.SessionEndedLocation + "\";", script, StringComparison.Ordinal);
        // The confirm token goes in its header only, never in an address.
        Assert.Contains("var TOKEN_HEADER = \"" + AdminDeleteEndpoints.ConfirmTokenHeader + "\";", script, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(script, @"pending\.token"));
        Assert.Contains("headers[TOKEN_HEADER] = pending.token;", script, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"[?&]\w*[Tt]oken=", script);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private async Task ResetAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await db.PlatformDefaultStrategies.ExecuteDeleteAsync();
        var seeded = await PlatformDefaultSeed.RunAsync(db, Clock().UtcNow);
        Assert.Equal(5, seeded.Inserted);
    }

    private async Task AddRowsAsync(int count)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var now = Clock().UtcNow;
        for (var i = 0; i < count; i++)
        {
            db.PlatformDefaultStrategies.Add(PlatformDefaultStrategy.Create(
                Guid.NewGuid(), NegotiationTypes.All[i % NegotiationTypes.All.Count], $"Filler {i}", "Filler guidance.",
                maxRounds: null, acceptedTermsJson: null, stricterAfterDeal: false, endsAfterMinutes: 60, now));
        }

        await db.SaveChangesAsync();
    }

    private static Dictionary<string, object?> NewBody(string type = "sale", string name = "A draft", string body = "Agree one point at a time.")
        => new()
        {
            ["type"] = type,
            ["name"] = name,
            ["strategyBody"] = body,
            ["guardrails"] = new Dictionary<string, object?> { ["endsAfterMinutes"] = 1_440 }
        };

    /// <summary>A create body whose guardrails hold the end time (unless left out) and these members.</summary>
    private static Dictionary<string, object?> Guardrails(Dictionary<string, object?> members, bool keepMinutes = true)
    {
        var guardrails = keepMinutes ? new Dictionary<string, object?> { ["endsAfterMinutes"] = 1_440 } : [];
        foreach (var (key, value) in members)
        {
            if (key == "endsAfterMinutes" && value is null)
                continue;
            guardrails[key] = value;
        }

        var body = NewBody();
        body["guardrails"] = guardrails;
        return body;
    }

    private async Task<Guid> CreateAsync(Guid session, string type, string name, string guidance = "Agree one point at a time.")
    {
        using var response = await PostAsync(NewBody(type, name, guidance), session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<string> IntentAsync(Guid id, Guid session)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{Base}/{id:D}/delete-intent", null, session);
        var body = await OkAsync(response);
        Assert.Equal(AdminPlatformDefaultsEndpoints.DeleteType, body.GetProperty("entityType").GetString());
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        var token = body.GetProperty("confirmToken").GetString()!;
        Assert.Matches("^[0-9a-f]{64}$", token);
        return token;
    }

    private async Task DeleteThroughTheConsoleAsync(Guid id, Guid session)
    {
        using var response = await DeleteAsync(id, session, await IntentAsync(id, session));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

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

    private async Task<T> ReadDbAsync<T>(Func<DealowareDbContext, Task<T>> read)
    {
        using var scope = _factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    private Task<PlatformDefaultStrategy> RowAsync(Guid id)
        => ReadDbAsync(db => db.PlatformDefaultStrategies.AsNoTracking().SingleAsync(p => p.Id == id));

    private Task<List<PlatformDefaultStrategy>> ReadAllAsync()
        => ReadDbAsync(db => db.PlatformDefaultStrategies.AsNoTracking().ToListAsync());

    private Task<int> LiveCountAsync()
        => ReadDbAsync(db => db.PlatformDefaultStrategies.CountAsync(p => p.DeletedAt == null));

    private Task<List<AdminAuditEntry>> AuditAsync(Guid entityId)
        => ReadDbAsync(db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == entityId).ToListAsync());

    private Task<int> AuditCountAsync()
        => ReadDbAsync(db => db.AdminAuditLog.CountAsync());

    private sealed record DetailRead(JsonElement Body, string ETag);

    private async Task<DetailRead> ReadAsync(Guid id, Guid session)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{Base}/{id:D}", null, session);
        return new DetailRead(await OkAsync(response), ETagOf(response));
    }

    private Task<HttpResponseMessage> PostAsync(object body, Guid session)
        => SendAsync(HttpMethod.Post, Base, JsonSerializer.Serialize(body), session);

    private Task<HttpResponseMessage> PatchAsync(Guid id, object body, Guid session, string? ifMatch)
        => SendAsync(HttpMethod.Patch, $"{Base}/{id:D}", JsonSerializer.Serialize(body), session, ifMatch);

    private Task<HttpResponseMessage> DeleteAsync(Guid id, Guid session, string token)
        => SendAsync(HttpMethod.Delete, $"{Base}/{id:D}", null, session, confirmToken: token);

    private async Task<string> PageAsync(string path, Guid session, WebApplicationFactory<Program>? factory = null)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, session, factory: factory);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {path}");
        return text;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? body,
        Guid? session,
        string? ifMatch = null,
        string? confirmToken = null,
        WebApplicationFactory<Program>? factory = null)
    {
        var client = (factory ?? _factory).CreateClient(new WebApplicationFactoryClientOptions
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
                _factory.Services.GetRequiredService<AdminAntiForgeryService>().ComputeRequestToken(nonce));
            request.Headers.TryAddWithoutValidation("Origin", AdminHostOptions.ProductionAdminOrigin);
        }

        if (cookies.Count > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (confirmToken is not null)
            request.Headers.TryAddWithoutValidation(AdminDeleteEndpoints.ConfirmTokenHeader, confirmToken);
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

    private static async Task AssertInUseAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(PlatformDefaultRules.InUseCannotBeDeleted, JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
    }

    /// <summary>The 400 with a fields map: each member's sentence.</summary>
    private static async Task<Dictionary<string, string>> FieldsAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("BadRequest", body.GetProperty("error").GetString());
        return body.GetProperty("fields").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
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
}
