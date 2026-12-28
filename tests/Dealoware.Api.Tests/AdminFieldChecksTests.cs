using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-14 (task document 2.5, 3.3): the operator's edit of a listing's name or description. A text
/// that a list or an end rule refuses is a field's error in the console's own fixed words,
/// which repeat neither the text nor the word, with nothing stored; a text the check is not sure of
/// passes, since a hold waits for the operator; a text sent as it is stored is not checked.
/// <para>
/// T61-17 (task document 2.4, 3.3): the operator's API of the field checks, through the real routes
/// and the real session gate: the read of the setup; a chain replaced with its token, each rule's
/// sentence, 428 and 409; an entry added in its matching form, listed in pages, deleted for good; the
/// three settings, and the outside service that is not turned on without its key; every write's audit
/// row. The queue is <see cref="FieldTermProposalTests"/>'; each route's refusal without a session, an
/// origin or a token is <c>AdminRouteDenialTests</c>'; the release's own cases are
/// <c>ListingHoldTests</c>'.
/// </para>
/// Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class AdminFieldChecksTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private readonly FieldCheckHost _host;

    public AdminFieldChecksTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    private async Task<(Guid Session, Guid Listing)> ListingAsync(string name = "TEST lamp")
    {
        var owner = await RegisterAsync(_host, "owner");
        return (await AdminSessionAsync(_host), await CreateIdAsync(owner.Client, Body(name)));
    }

    private async Task<HttpResponseMessage> PatchAsync(Guid session, Guid listing, object body)
        => await AdminSendAsync(_host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
            JsonSerializer.Serialize(body), await AdminETagAsync(_host, session, listing));

    private async Task AssertRefusedAsync(Guid session, Guid listing, object body, params (string Field, string Sentence)[] expected)
    {
        var before = await StoredAsync(listing);
        using (var response = await PatchAsync(session, listing, body))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
            Assert.Equal(
                expected.Order(),
                JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)).Order());
        }

        Assert.Equal(before, await StoredAsync(listing));
        Assert.Equal(0, await ReadAsync(_host, db => db.AdminAuditLog.CountAsync(a => a.EntityId == listing)));
    }

    private Task<(string Name, string? Description, uint Version, ListingStatus Status)> StoredAsync(Guid listing)
        => ReadAsync(_host, async db =>
        {
            var row = await db.Artifacts.AsNoTracking().Include(a => a.Entities).SingleAsync(a => a.Id == listing);
            var subject = Assert.Single(row.Entities);
            return (subject.Name, (string?)subject.Description, row.Version, row.Status);
        });

    [Fact]
    public async Task T61_14_ARefusedText_IsAFieldsError_InFixedWords_NothingStored()
    {
        var (session, listing) = await ListingAsync();
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "zyxw");

        await AssertRefusedAsync(session, listing, new { name = "a zyxw" }, ("name", AdminEditCopy.TextHasRefusedWord));
        await AssertRefusedAsync(session, listing, new { description = "see the ZYXW" }, ("description", AdminEditCopy.TextHasRefusedWord));
        await AssertRefusedAsync(
            session, listing, new { name = "a zyxw", description = "a zyxw" },
            ("name", AdminEditCopy.TextHasRefusedWord), ("description", AdminEditCopy.TextHasRefusedWord));
        // One refused field refuses the whole edit.
        await AssertRefusedAsync(session, listing, new { name = "a zyxw", description = "A plain text" }, ("name", AdminEditCopy.TextHasRefusedWord));
        Assert.DoesNotContain("zyxw", AdminEditCopy.TextHasRefusedWord, StringComparison.Ordinal);

        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Refuse);
        await AssertRefusedAsync(session, listing, new { description = "A plain text" }, ("description", AdminEditCopy.TextNotAccepted));
    }

    /// <summary>T23-80: the operator's text may hold contact details too, stored and answered as written.</summary>
    [Theory]
    [InlineData("Write to me@example.com")]
    [InlineData("call 202-555-0143")]
    [InlineData("see https://example.org/lamp")]
    public async Task T23_80_TheOperatorsText_MayHoldAContactDetail(string text)
    {
        var (session, listing) = await ListingAsync();
        using (var response = await PatchAsync(session, listing, new { name = text, description = text }))
        {
            var answer = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, answer);
            Assert.Contains(text, answer, StringComparison.Ordinal);
        }

        var stored = await StoredAsync(listing);
        Assert.Equal((text, text, ListingStatus.Active), (stored.Name, stored.Description, stored.Status));
        Assert.Empty(await HoldsAsync(_host, listing));
    }

    /// <summary>With an end rule of hold the operator's text is stored and nothing is put on hold.</summary>
    [Fact]
    public async Task T61_14_ADoubt_Passes_AndHoldsNothing()
    {
        var (session, listing) = await ListingAsync();
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold);

        using (var response = await PatchAsync(session, listing, new { name = "TEST lamp two", description = "A plain text" }))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var stored = await StoredAsync(listing);
        Assert.Equal(("TEST lamp two", "A plain text", ListingStatus.Active), (stored.Name, stored.Description, stored.Status));
        Assert.Empty(await HoldsAsync(_host, listing));
    }

    /// <summary>A text with U+FFFE, which Unicode's normal forms do not take, is checked and stored like any other.</summary>
    [Fact]
    public async Task T61_14_ATextWithANoncharacter_IsCheckedLikeAnyOther()
    {
        var (session, listing) = await ListingAsync();
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Refuse, "zyxw");
        await AssertRefusedAsync(session, listing, new { name = "a zy\uFFFExw" }, ("name", AdminEditCopy.TextHasRefusedWord));
        using (var response = await PatchAsync(session, listing, new { name = "TEST lamp\uFFFE two" }))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal("TEST lamp\uFFFE two", (await StoredAsync(listing)).Name);
    }

    /// <summary>A stored text that a later rule would refuse is not read again when another field is edited.</summary>
    [Fact]
    public async Task T61_14_OnlyAChangedText_IsChecked()
    {
        var (session, listing) = await ListingAsync("a zyxw lamp");
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Refuse, "zyxw");

        using (var response = await PatchAsync(session, listing, new { name = "a zyxw lamp", description = "A new text" }))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(("a zyxw lamp", "A new text"), ((await StoredAsync(listing)).Name, (await StoredAsync(listing)).Description));
    }

    // ---- T61-17: the read ------------------------------------------------------------------------------

    [Fact]
    public async Task T61_17_TheRead_GivesTheStartingChains_TheIntents_TheServicesAndTheCounts_AndStoresNothing()
    {
        var session = await AdminSessionAsync(_host);

        using var response = await AdminSendAsync(_host, HttpMethod.Get, AdminFieldChecksEndpoints.BasePath, session);

        var body = await OkAsync(response);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(["chains", "acceptedIntents", "adapters", "counts"], body.EnumerateObject().Select(p => p.Name));
        var chains = body.GetProperty("chains").EnumerateArray().ToList();
        Assert.Equal(FieldKinds.All, chains.Select(c => c.GetProperty("kind").GetString()!));
        foreach (var chain in chains)
        {
            Assert.Equal(
                ["id", "kind", "steps", "endRule", "stored", "readable", "updatedAt", "version", "etag"],
                chain.EnumerateObject().Select(p => p.Name));
            Assert.Equal(FieldCheckChain.RowIds[chain.GetProperty("kind").GetString()!], chain.GetProperty("id").GetGuid());
            Assert.Equal("""[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"}]""", chain.GetProperty("steps").GetRawText());
            Assert.Equal("allow", chain.GetProperty("endRule").GetString());
            Assert.False(chain.GetProperty("stored").GetBoolean());
            Assert.True(chain.GetProperty("readable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, chain.GetProperty("updatedAt").ValueKind);
            Assert.Equal(0, chain.GetProperty("version").GetInt32());
            Assert.Matches("^\"0-[0-9a-f]{16}\"$", chain.GetProperty("etag").GetString()!);
        }

        Assert.Equal(6, chains.Select(c => c.GetProperty("etag").GetString()).Distinct().Count());
        var intents = body.GetProperty("acceptedIntents").EnumerateArray().Select(i => i.GetString()!).ToList();
        Assert.Equal(44, intents.Count);
        Assert.Equal(IntentComplement.GetAllIntents(), intents);
        Assert.Equal("""[{"name":"jev","state":"no-key"},{"name":"model","state":"no-key"}]""", body.GetProperty("adapters").GetRawText());
        Assert.Equal("""{"accept":0,"refuse":0,"proposals":0}""", body.GetProperty("counts").GetRawText());
        Assert.Equal(0, await ReadAsync(_host, db => db.FieldCheckChains.CountAsync()));

        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "one");
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Refuse, "two");
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Accept, "three");
        await AddProposalAsync(_host, "four");
        Assert.Equal("""{"accept":1,"refuse":2,"proposals":1}""", (await SetupAsync(session)).GetProperty("counts").GetRawText());
    }

    /// <summary>A stored chain the rules do not allow (a hand edit of the database): the read says so and shows the one in use.</summary>
    [Fact]
    public async Task T61_17_AStoredChainThatCannotBeRead_IsShownAsTheStartingSetup_UntilItIsSavedAgain()
    {
        var session = await AdminSessionAsync(_host);
        await SetChainAsync(_host, FieldKinds.Value, FieldCheckEndRules.Refuse);
        await ReadAsync(_host, db => db.FieldCheckChains.Where(c => c.Kind == FieldKinds.Value)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Steps, """[{"adapter":"model"}]""")));

        var broken = await ChainAsync(session, FieldKinds.Value);
        Assert.True(broken.GetProperty("stored").GetBoolean());
        Assert.False(broken.GetProperty("readable").GetBoolean());
        Assert.Equal("allow", broken.GetProperty("endRule").GetString());
        Assert.Equal("""[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"}]""", broken.GetProperty("steps").GetRawText());

        using (var saved = await PutChainAsync(session, FieldKinds.Value, broken.GetProperty("etag").GetString(), ChainBody("allow", "terms")))
        {
            var body = await OkAsync(saved);
            Assert.True(body.GetProperty("readable").GetBoolean());
            Assert.Equal(2, body.GetProperty("version").GetInt32());
        }

        // The audit row holds what was in force as far as it could be read: no steps.
        var before = SetupOf(Assert.Single(await AuditAsync(FieldCheckChain.RowIds[FieldKinds.Value])).BeforeSnapshot);
        Assert.Equal(JsonValueKind.Null, before.GetProperty("steps").ValueKind);
        Assert.Equal("refuse", before.GetProperty("endRule").GetString());
    }

    // ---- T61-17: a chain -------------------------------------------------------------------------------

    [Fact]
    public async Task T61_17_AChain_IsReplacedWithItsToken_428Without_409Stale_EachChangeAudited_AndActsOnTheNextWrite()
    {
        var session = await AdminSessionAsync(_host);
        const string kind = FieldKinds.Description;
        var id = FieldCheckChain.RowIds[kind];
        var earlier = (await AuditAsync(id)).Select(a => a.Id).ToHashSet();
        var first = (await ChainAsync(session, kind)).GetProperty("etag").GetString()!;
        var hold = ChainBody("hold", "terms", "always-deny");
        const string holdSteps = """[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"},{"adapter":"always-deny","onAllow":"stop","onDeny":"stop","onUnsure":"next"}]""";

        using (var missing = await PutChainAsync(session, kind, null, hold))
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        using (var malformed = await PutChainAsync(session, kind, "not-a-token", hold))
            await AssertGenericAsync(malformed);
        // Another kind's token of the same version is not this one's.
        using (var others = await PutChainAsync(session, kind, (await ChainAsync(session, FieldKinds.Subject)).GetProperty("etag").GetString(), hold))
            await AssertStaleAsync(others);
        Assert.Equal(0, await ReadAsync(_host, db => db.FieldCheckChains.CountAsync()));

        string second;
        using (var saved = await PutChainAsync(session, kind, first, hold))
        {
            var body = await OkAsync(saved);
            Assert.Equal((id, kind, "hold", true, 1), (body.GetProperty("id").GetGuid(), body.GetProperty("kind").GetString(),
                body.GetProperty("endRule").GetString(), body.GetProperty("stored").GetBoolean(), body.GetProperty("version").GetInt32()));
            Assert.Equal(holdSteps, body.GetProperty("steps").GetRawText());
            second = body.GetProperty("etag").GetString()!;
            Assert.Matches("^\"1-[0-9a-f]{16}\"$", second);
            Assert.Equal(second, Assert.Single(saved.Headers.GetValues("ETag")));
        }

        Assert.Equal(second, (await ChainAsync(session, kind)).GetProperty("etag").GetString());

        // The next write reads it: with always-deny last, a description is refused.
        var owner = await RegisterAsync(_host, "owner");
        using (var refused = await PostJsonAsync(owner.Client, "/artifacts", Body()))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        // The first token is stale; the same chain again is no change; both write nothing.
        using (var stale = await PutChainAsync(session, kind, first, ChainBody("refuse", "terms")))
            await AssertStaleAsync(stale);
        using (var same = await PutChainAsync(session, kind, second, hold))
            Assert.Equal(AdminEditCopy.NoChanges, (await FieldsAsync(same))[AdminEditCopy.FormKey]);

        using (var again = await PutChainAsync(session, kind, second, ChainBody("hold", "terms")))
            Assert.Equal(2, (await OkAsync(again)).GetProperty("version").GetInt32());
        Assert.Equal("Held", (await CreateAsync(owner.Client, Body())).GetProperty("status").GetString());

        var row = Assert.Single(await ReadAsync(_host, db => db.FieldCheckChains.AsNoTracking().ToListAsync()));
        Assert.Equal((id, kind, "hold", 2u), (row.Id, row.Kind, row.EndRule, row.Version));

        var audits = (await AuditAsync(id)).Where(a => !earlier.Contains(a.Id)).ToList();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Equal((AdminAuditActions.EntityEdit, "FieldCheckChain", TestCoreOwner.Email), (a.Action, a.EntityType, a.ActorEmail)));
        var change = Assert.Single(audits, a => VersionOf(a.AfterSnapshot) == 1);
        Assert.Equal(0, VersionOf(change.BeforeSnapshot));
        Assert.Equal(
            """{"kind":"description","steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"}],"endRule":"allow"}""",
            SetupOf(change.BeforeSnapshot).GetRawText());
        Assert.Equal($$"""{"kind":"description","steps":{{holdSteps}},"endRule":"hold"}""", SetupOf(change.AfterSnapshot).GetRawText());
        Assert.Single(audits, a => VersionOf(a.AfterSnapshot) == 2);
    }

    public static TheoryData<string, string, string> ChainFaults => new()
    {
        { ChainBody("allow"), "steps", "A chain has 1 to 5 steps." },
        { """{"endRule":"allow"}""", "steps", "A chain has 1 to 5 steps." },
        { """{"steps":null,"endRule":"allow"}""", "steps", "A chain has 1 to 5 steps." },
        { ChainBody("allow", "terms", "jev", "model", "always-allow", "always-deny", "terms"), "steps", "A chain has 1 to 5 steps." },
        { ChainBody("allow", "terms", "terms"), "steps", "Each adapter stands in a chain once." },
        { ChainBody("allow", "model", "jev"), "steps", "jev comes before model." },
        { ChainBody("allow", "always-deny", "terms"), "steps", "always-allow or always-deny is only the last step." },
        { ChainBody("allow", "regex"), "steps", "A step's adapter is terms, jev, model, always-allow or always-deny." },
        { """{"steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop"}],"endRule":"allow"}""", "steps", "Each answer of a step is followed by stop or next." },
        { """{"steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"hold"}],"endRule":"allow"}""", "steps", "Each answer of a step is followed by stop or next." },
        { ChainBody("Allow", "terms"), "endRule", "The end rule is allow, hold or refuse." },
        { """{"steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"}]}""", "endRule", "The end rule is allow, hold or refuse." },
        { """{"steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"}],"endRule":1}""", "endRule", "The end rule is allow, hold or refuse." },
    };

    [Theory]
    [MemberData(nameof(ChainFaults))]
    public async Task T61_17_AChainThatBreaksARule_Is400_WithTheRulesSentence_AndNothingIsStored(string json, string field, string sentence)
    {
        var session = await AdminSessionAsync(_host);
        var etag = (await ChainAsync(session, FieldKinds.Intent)).GetProperty("etag").GetString();
        var audits = await AuditCountAsync();

        using var response = await PutChainAsync(session, FieldKinds.Intent, etag, json);

        var fields = await FieldsAsync(response);
        Assert.Equal([field], fields.Keys);
        Assert.Contains(sentence, fields[field], StringComparison.Ordinal);
        Assert.Equal(0, await ReadAsync(_host, db => db.FieldCheckChains.CountAsync()));
        Assert.Equal(audits, await AuditCountAsync());
    }

    [Fact]
    public async Task T61_17_AChainWithAMemberNoRuleNames_IsTheGeneric400_AndAKindThatIsNone_404()
    {
        var session = await AdminSessionAsync(_host);
        var etag = (await ChainAsync(session, FieldKinds.Intent)).GetProperty("etag").GetString();
        foreach (var json in new[]
                 {
                     """{"steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next"}],"endRule":"allow","colour":"red"}""",
                     """{"steps":[{"adapter":"terms","onAllow":"stop","onDeny":"stop","onUnsure":"next","model":"x"}],"endRule":"allow"}""",
                     """{"steps":["terms"],"endRule":"allow"}""",
                     """{"steps":"terms","endRule":"allow"}""",
                     """{"steps":[],"steps":[],"endRule":"allow"}""",
                     """["terms"]""",
                     "not json"
                 })
        {
            using var response = await PutChainAsync(session, FieldKinds.Intent, etag, json);
            await AssertGenericAsync(response);
        }

        // "all" is a kind of an entry, never of a chain.
        foreach (var kind in new[] { FieldKinds.Every, "terms", "Intent" })
        {
            using var response = await PutChainAsync(session, kind, etag, ChainBody("hold", "terms"));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(0, await ReadAsync(_host, db => db.FieldCheckChains.CountAsync()));
    }

    [PostgresOnlyFact]
    public async Task T61_17_TwoFirstChangesOfOneChain_AtOnce_OneIsStored_TheOther409()
    {
        var session = await AdminSessionAsync(_host);
        var etag = (await ChainAsync(session, FieldKinds.Location)).GetProperty("etag").GetString();
        var audits = await AuditCountAsync();

        var replies = await Task.WhenAll(
            Task.Run(() => PutChainAsync(session, FieldKinds.Location, etag, ChainBody("hold", "terms"))),
            Task.Run(() => PutChainAsync(session, FieldKinds.Location, etag, ChainBody("refuse", "terms"))));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], replies.Select(r => r.StatusCode).Order());
        var stored = Assert.Single(await ReadAsync(_host, db => db.FieldCheckChains.AsNoTracking().ToListAsync()));
        var winner = Assert.Single(replies, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal((await OkAsync(winner)).GetProperty("endRule").GetString(), stored.EndRule);
        Assert.Equal(1u, stored.Version);
        Assert.Equal(audits + 1, await AuditCountAsync());
    }

    // ---- T61-17: the entries ---------------------------------------------------------------------------

    [Fact]
    public async Task T61_17_AnEntry_IsAddedInItsMatchingForm_ActsOnTheNextWrite_AndIsDeletedForGood_EachAudited()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");

        Guid id;
        using (var added = await AddAsync(session, "all", "refuse", "  Zyxw--ME,  at! "))
        {
            var body = await JsonOfAsync(added, HttpStatusCode.Created);
            Assert.Equal(["id", "kind", "list", "term", "createdAt"], body.EnumerateObject().Select(p => p.Name));
            Assert.Equal(("all", "refuse", "zyxw me at"), (body.GetProperty("kind").GetString(), body.GetProperty("list").GetString(), body.GetProperty("term").GetString()));
            id = body.GetProperty("id").GetGuid();
        }

        using (var refused = await PostJsonAsync(owner.Client, "/artifacts", Body("Zyxw me at noon")))
            Assert.Contains("zyxw me at", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // The word again for the same kind, on either list, however it is written: 409, one row.
        foreach (var list in new[] { "refuse", "accept" })
        {
            using var again = await AddAsync(session, "all", list, "ZYXW me AT");
            await AssertSentenceAsync(again, AdminFieldChecksCopy.TermExists);
        }

        Assert.Single(await AuditAsync(id));
        // For another kind it is another entry.
        using (var other = await AddAsync(session, "intent", "accept", "zyxw me at"))
            Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(2, await ReadAsync(_host, db => db.FieldCheckTerms.CountAsync()));

        using (var deleted = await DeleteAsync(session, id))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Empty(await deleted.Content.ReadAsStringAsync());
        }

        using (var gone = await DeleteAsync(session, id))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        using (var never = await DeleteAsync(session, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
        Assert.False(await ReadAsync(_host, db => db.FieldCheckTerms.AnyAsync(t => t.Id == id)));
        await CreateIdAsync(owner.Client, Body("Zyxw me at noon"));

        var audits = await AuditAsync(id);
        Assert.Equal([AdminAuditActions.EntityCreate, AdminAuditActions.EntityDelete], audits.Select(a => a.Action).Order());
        Assert.All(audits, a => Assert.Equal(("FieldCheckTerm", TestCoreOwner.Email), (a.EntityType, a.ActorEmail)));
        const string kept = """{"kind":"all","list":"refuse","term":"zyxw me at"}""";
        var create = audits.Single(a => a.Action == AdminAuditActions.EntityCreate);
        Assert.Null(create.BeforeSnapshot);
        Assert.Equal(kept, SetupOf(create.AfterSnapshot).GetRawText());
        var delete = audits.Single(a => a.Action == AdminAuditActions.EntityDelete);
        Assert.Equal(kept, SetupOf(delete.BeforeSnapshot).GetRawText());
    }

    [Fact]
    public async Task T61_17_AnEntryThatIsNone_Is400_WithEachFieldsSentence_AndNothingIsStored()
    {
        var session = await AdminSessionAsync(_host);
        var audits = await AuditCountAsync();

        using (var bad = await AddAsync(session, "colour", "maybe", "!?"))
        {
            Assert.Equal(
                new Dictionary<string, string>
                {
                    ["kind"] = AdminFieldChecksCopy.KindInvalid, ["list"] = AdminFieldChecksCopy.ListInvalid, ["term"] = AdminFieldChecksCopy.TermInvalid
                },
                await FieldsAsync(bad));
        }

        using (var longest = await AddAsync(session, "all", "refuse", new string('a', FieldCheckTerm.MaxTermLength + 1)))
            Assert.Equal(["term"], (await FieldsAsync(longest)).Keys);
        using (var none = await AdminSendAsync(_host, HttpMethod.Post, AdminFieldChecksEndpoints.TermsPath, session, """{"kind":"all","list":"refuse"}"""))
            Assert.Equal(["term"], (await FieldsAsync(none)).Keys);
        foreach (var json in new[] { """{"kind":"all","list":"refuse","term":"a","id":"b"}""", """{"term":"a","term":"b"}""", """["a"]""", "a" })
        {
            using var response = await AdminSendAsync(_host, HttpMethod.Post, AdminFieldChecksEndpoints.TermsPath, session, json);
            await AssertGenericAsync(response);
        }

        Assert.Equal(0, await ReadAsync(_host, db => db.FieldCheckTerms.CountAsync()));
        Assert.Equal(audits, await AuditCountAsync());
    }

    [Fact]
    public async Task T61_17_TheEntries_AreListedInPages_ByKindAndList_AndTheListsHold1000()
    {
        var session = await AdminSessionAsync(_host);
        await ReadAsync(_host, db =>
        {
            for (var i = 0; i < FieldCheckTerm.MaxEntries; i++)
            {
                db.FieldCheckTerms.Add(FieldCheckTerm.Create(
                    i % 2 == 0 ? FieldKinds.Every : FieldKinds.Location, i % 4 < 2 ? FieldTermLists.Refuse : FieldTermLists.Accept,
                    $"entry {i:0000}", DateTimeOffset.UtcNow));
            }

            return db.SaveChangesAsync();
        });

        var first = await ListAsync(session, "?limit=200");
        Assert.Equal((1000, 0, 200), (first.GetProperty("total").GetInt32(), first.GetProperty("offset").GetInt32(), first.GetProperty("limit").GetInt32()));
        Assert.Equal(Enumerable.Range(0, 200).Select(i => $"entry {i:0000}"), TermsOf(first));
        Assert.Equal(["entry 0999"], TermsOf(await ListAsync(session, "?limit=50&offset=999")));
        // As every list of the console: 200 a page at most, whatever is asked.
        Assert.Equal(200, (await ListAsync(session, "?limit=500")).GetProperty("limit").GetInt32());
        // The kind and the list as they are stored: "all" is one, not every kind.
        Assert.Equal(["entry 0000", "entry 0004"], TermsOf(await ListAsync(session, "?kind=all&list=refuse&limit=2")));
        Assert.Equal(["entry 0003", "entry 0007"], TermsOf(await ListAsync(session, "?kind=location&list=accept&limit=2")));
        Assert.Equal(0, (await ListAsync(session, "?kind=value")).GetProperty("total").GetInt32());
        foreach (var query in new[] { "?kind=colour", "?list=maybe", "?limit=-1", "?offset=-1" })
        {
            using var response = await AdminSendAsync(_host, HttpMethod.Get, AdminFieldChecksEndpoints.TermsPath + query, session);
            await AssertGenericAsync(response);
        }

        using (var full = await AddAsync(session, "all", "refuse", "one more"))
            await AssertSentenceAsync(full, AdminFieldChecksCopy.TooManyTerms);
        Assert.Equal(FieldCheckTerm.MaxEntries, await ReadAsync(_host, db => db.FieldCheckTerms.CountAsync()));
        // A deleted one frees its place.
        using (var deleted = await DeleteAsync(session, first.GetProperty("items")[0].GetProperty("id").GetGuid()))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using (var added = await AddAsync(session, "all", "refuse", "one more"))
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
    }

    [PostgresOnlyFact]
    public async Task T61_17_OneWordAddedTwice_AtOnce_IsOneEntry_TheOther409_AndTwoDeletes_One204One404()
    {
        var session = await AdminSessionAsync(_host);

        var adds = await Task.WhenAll(
            Task.Run(() => AddAsync(session, "all", "refuse", "twice")),
            Task.Run(() => AddAsync(session, "all", "accept", "twice")));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], adds.Select(r => r.StatusCode).Order());
        var entry = Assert.Single(await ReadAsync(_host, db => db.FieldCheckTerms.AsNoTracking().ToListAsync()));
        Assert.Single(await AuditAsync(entry.Id));

        var deletes = await Task.WhenAll(Task.Run(() => DeleteAsync(session, entry.Id)), Task.Run(() => DeleteAsync(session, entry.Id)));
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], deletes.Select(r => r.StatusCode).Order());
        Assert.Equal(2, (await AuditAsync(entry.Id)).Count);
    }

    // ---- T61-17: the three settings --------------------------------------------------------------------

    [Fact]
    public async Task T61_17_TheThreeSettings_ReadTheirDefaults_ChangeWithTheirTokens_EachAudited()
    {
        var session = await AdminSessionAsync(_host);
        Assert.Equal(
            ["field-check-jev", "field-check-model", "field-check-daily-calls"],
            FieldCheckSetting.Keys);
        foreach (var (key, value, next) in new[]
                 {
                     (FieldCheckSetting.JevKey, "\"off\"", "\"off\""),
                     (FieldCheckSetting.ModelKey, "\"off\"", "\"off\""),
                     (FieldCheckSetting.DailyCallsKey, "1000", "0"),
                 })
        {
            var id = FieldCheckSetting.RowIds[key];
            var earlier = (await AuditAsync(id)).Select(a => a.Id).ToHashSet();
            var (body, etag) = await SettingAsync(_host, session, key);
            Assert.Equal((id, key, value, 0), (body.GetProperty("id").GetGuid(), body.GetProperty("key").GetString(), body.GetProperty("value").GetRawText(), body.GetProperty("version").GetInt32()));

            using (var saved = await PatchSettingAsync(_host, session, key, next, etag))
            {
                var after = await OkAsync(saved);
                Assert.Equal((next, 1), (after.GetProperty("value").GetRawText(), after.GetProperty("version").GetInt32()));
            }

            using (var stale = await PatchSettingAsync(_host, session, key, value, etag))
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var stored = await ReadAsync(_host, db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key));
            Assert.Equal((id, next.Trim('"'), 1u), (stored.Id, stored.Value, stored.Version));
            var audit = Assert.Single(await AuditAsync(id), a => !earlier.Contains(a.Id));
            Assert.Equal((AdminAuditActions.EntityEdit, AdminEngineSettingsEndpoints.AuditEntityType), (audit.Action, audit.EntityType));
        }
    }

    [Theory]
    [InlineData(FieldCheckSetting.JevKey, "\"ON\"")]
    [InlineData(FieldCheckSetting.JevKey, "false")]
    [InlineData(FieldCheckSetting.ModelKey, "\"no\"")]
    [InlineData(FieldCheckSetting.ModelKey, "null")]
    [InlineData(FieldCheckSetting.ModelKey, "1")]
    [InlineData(FieldCheckSetting.DailyCallsKey, "-1")]
    [InlineData(FieldCheckSetting.DailyCallsKey, "100001")]
    [InlineData(FieldCheckSetting.DailyCallsKey, "1.5")]
    [InlineData(FieldCheckSetting.DailyCallsKey, "\"1000\"")]
    public async Task T61_17_AValueTheSettingDoesNotTake_Is400_WithItsSentence_AndNothingIsStored(string key, string json)
    {
        var session = await AdminSessionAsync(_host);
        var (_, etag) = await SettingAsync(_host, session, key);

        using var response = await PatchSettingAsync(_host, session, key, json, etag);

        Assert.Equal(
            key == FieldCheckSetting.DailyCallsKey ? AdminEditCopy.FieldCheckDailyCallsInvalid : AdminEditCopy.FieldCheckSwitchInvalid,
            (await FieldsAsync(response))["value"]);
        Assert.False(await ReadAsync(_host, db => db.EngineSettings.AnyAsync(s => s.Key == key)));
    }

    /// <summary>
    /// The first lock is the key: the engine has a client for a service only when its key was given
    /// (here a stand-in that nothing asks). Without it the switch is refused and stays off; with it
    /// the switch is taken, the other service is still refused, and the read says which is asked.
    /// </summary>
    [Theory]
    [InlineData(FieldCheckAdapters.Jev, FieldCheckSetting.JevKey, FieldCheckAdapters.Model, FieldCheckSetting.ModelKey)]
    [InlineData(FieldCheckAdapters.Model, FieldCheckSetting.ModelKey, FieldCheckAdapters.Jev, FieldCheckSetting.JevKey)]
    public async Task T61_17_AnOutsideService_IsTurnedOnOnlyWithItsKey(string adapter, string key, string other, string otherKey)
    {
        var session = await AdminSessionAsync(_host);
        var (_, etag) = await SettingAsync(_host, session, key);
        var audits = await AuditCountAsync();
        using (var refused = await PatchSettingAsync(_host, session, key, "\"on\"", etag))
            Assert.Equal(new Dictionary<string, string> { ["value"] = "No key is set for this service." }, await FieldsAsync(refused));
        Assert.False(await ReadAsync(_host, db => db.EngineSettings.AnyAsync(s => s.Key == key)));
        Assert.Equal(audits, await AuditCountAsync());

        await using var withKey = WithServices(_host, adapter);
        Assert.Equal(["off", "no-key"], await StatesAsync(withKey, session, adapter, other));
        using (var on = await PatchSettingAsync(withKey, session, key, "\"on\"", etag))
            Assert.Equal("on", (await OkAsync(on)).GetProperty("value").GetString());
        Assert.Equal(["ready", "no-key"], await StatesAsync(withKey, session, adapter, other));
        using (var still = await PatchSettingAsync(withKey, session, otherKey, "\"on\"", (await SettingAsync(withKey, session, otherKey)).ETag))
            Assert.Equal(AdminEditCopy.FieldCheckNoKey, (await FieldsAsync(still))["value"]);

        // A copy whose key was taken away: the stored "on" asks nobody, and it can be turned off.
        Assert.Equal(["no-key", "no-key"], await StatesAsync(_host, session, adapter, other));
        using (var off = await PatchSettingAsync(_host, session, key, "\"off\"", (await SettingAsync(_host, session, key)).ETag))
            Assert.Equal("off", (await OkAsync(off)).GetProperty("value").GetString());
    }

    // ---- T61-17: a listing's status and hold in the read API -------------------------------------------

    /// <summary>
    /// The operator reads a listing's stored status and its open hold with the check's own code, in the
    /// list and in the record; the list is filtered by status and by "has an open hold".
    /// </summary>
    [Fact]
    public async Task T61_17_TheListings_ShowStatusAndHold_AndAreFilteredByBoth()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var tag = "TESTlist" + Guid.NewGuid().ToString("N")[..12];
        var active = await CreateIdAsync(owner.Client, Body(tag));
        var held = await CreateIdAsync(owner.Client, Body(tag));
        await HoldByEditAsync(_host, owner.Client, held, name: tag);
        var paused = await CreateIdAsync(owner.Client, Body(tag));
        await MoveOkAsync(owner.Client, paused, "pause");
        await HoldByEditAsync(_host, owner.Client, paused, name: tag);
        var pausedOnly = await CreateIdAsync(owner.Client, Body(tag));
        await MoveOkAsync(owner.Client, pausedOnly, "pause");

        var all = await ListingsAsync(session, tag, string.Empty);
        Assert.Equal(
            new Dictionary<Guid, (string?, bool)>
            {
                [active] = ("Active", false), [held] = ("Held", true), [paused] = ("Paused", true), [pausedOnly] = ("Paused", false)
            },
            all.ToDictionary(i => i.GetProperty("id").GetGuid(), i => (i.GetProperty("status").GetString(), i.GetProperty("hold").ValueKind == JsonValueKind.Object)));

        var stored = Assert.Single(await HoldsAsync(_host, held));
        using (var record = await AdminSendAsync(_host, HttpMethod.Get, $"/admin/api/artifacts/{held}", session))
        {
            var hold = (await OkAsync(record)).GetProperty("hold");
            // T23e: with every finding, and how many were left out.
            Assert.Equal(["source", "field", "reason", "since", "findings", "findingsLeftOut"], hold.EnumerateObject().Select(p => p.Name));
            Assert.Equal(
                (ListingHold.SourceFieldCheck, FieldKinds.Location, FieldCheckReasons.NotListed, stored.HeldAt),
                (hold.GetProperty("source").GetString(), hold.GetProperty("field").GetString(), hold.GetProperty("reason").GetString(), hold.GetProperty("since").GetDateTimeOffset()));
        }

        Assert.Equal([held], await IdsAsync("&status=Held"));
        Assert.Equal(new[] { paused, pausedOnly }.Order(), await IdsAsync("&status=paused"));
        Assert.Equal(new[] { active, held }.Order(), await IdsAsync("&status=Active,Held"));
        Assert.Equal(new[] { held, paused }.Order(), await IdsAsync("&onHold=true"));
        Assert.Equal([paused], await IdsAsync("&onHold=true&status=Paused"));
        Assert.Equal(4, (await IdsAsync("&onHold=false")).Count);

        // A released listing leaves the filter; its ended hold does not count.
        await ReleaseOkAsync(_host, held);
        Assert.Equal([paused], await IdsAsync("&onHold=true"));

        // A status no listing is stored in, and an onHold that is no answer, are refused as every bad filter is.
        foreach (var query in new[] { "&status=Open", "&status=Removed", "&status=2", "&onHold=perhaps" })
        {
            using var response = await AdminSendAsync(_host, HttpMethod.Get, "/admin/api/artifacts?q=" + tag + query, session);
            await AssertGenericAsync(response);
        }

        async Task<List<Guid>> IdsAsync(string query)
            => (await ListingsAsync(session, tag, query)).Select(i => i.GetProperty("id").GetGuid()).Order().ToList();
    }

    private async Task<List<JsonElement>> ListingsAsync(Guid session, string tag, string query)
    {
        using var response = await AdminSendAsync(_host, HttpMethod.Get, "/admin/api/artifacts?q=" + tag + query, session);
        return (await OkAsync(response)).GetProperty("items").EnumerateArray().ToList();
    }

    // ---- T61-17: the field policy ----------------------------------------------------------------------

    [Fact]
    public async Task T61_17_WhereTheFieldPolicyDeniesTheSetup_EveryRouteOfIt_IsTheGeneric400_AndNothingIsStored()
    {
        var session = await AdminSessionAsync(_host);
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "kept");
        var proposal = await AddProposalAsync(_host, "waiting");
        var term = await ReadAsync(_host, db => db.FieldCheckTerms.Select(t => t.Id).SingleAsync());
        var etag = (await ChainAsync(session, FieldKinds.Intent)).GetProperty("etag").GetString();
        var decide = AdminEditToken.ToHeader(AdminEditToken.For(proposal));

        await using (var noWrite = WithPolicy(FieldAction.Write))
        {
            (HttpMethod Method, string Path, string? Body, string? IfMatch)[] writes =
            [
                (HttpMethod.Put, $"{AdminFieldChecksEndpoints.ChainsPath}/intent", ChainBody("hold", "terms"), etag),
                (HttpMethod.Post, AdminFieldChecksEndpoints.TermsPath, """{"kind":"all","list":"refuse","term":"new"}""", null),
                (HttpMethod.Delete, $"{AdminFieldChecksEndpoints.TermsPath}/{term:D}", null, null),
                (HttpMethod.Post, $"{AdminFieldChecksEndpoints.ProposalsPath}/{proposal.Id:D}/approve", null, decide),
                (HttpMethod.Post, $"{AdminFieldChecksEndpoints.ProposalsPath}/{proposal.Id:D}/reject", null, decide),
            ];
            foreach (var (method, path, body, ifMatch) in writes)
            {
                using var response = await AdminSendAsync(noWrite, method, path, session, body, ifMatch);
                await AssertGenericAsync(response);
            }
        }

        await using (var noRead = WithPolicy(FieldAction.Read))
        {
            using var response = await AdminSendAsync(noRead, HttpMethod.Get, AdminFieldChecksEndpoints.BasePath, session);
            await AssertGenericAsync(response);
        }

        await using (var noList = WithPolicy(FieldAction.List))
        {
            foreach (var path in new[] { AdminFieldChecksEndpoints.TermsPath, AdminFieldChecksEndpoints.ProposalsPath })
            {
                using var response = await AdminSendAsync(noList, HttpMethod.Get, path, session);
                await AssertGenericAsync(response);
            }
        }

        Assert.Equal((0, 1, FieldTermProposal.Pending), await ReadAsync(_host, async db => (
            await db.FieldCheckChains.CountAsync(), await db.FieldCheckTerms.CountAsync(), (await db.FieldTermProposals.AsNoTracking().SingleAsync()).State)));
    }

    private WebApplicationFactory<Program> WithPolicy(FieldAction denied)
        => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), denied, FieldClass.FieldCheckSetup));
        }));

    // ---- harness ---------------------------------------------------------------------------------------

    /// <summary>A chain's body: these adapters in order, each as the starting step, and the end rule.</summary>
    private static string ChainBody(string endRule, params string[] adapters)
        => JsonSerializer.Serialize(new { steps = adapters.Select(a => Step(a)), endRule });

    private Task<HttpResponseMessage> PutChainAsync(Guid session, string kind, string? ifMatch, string json)
        => AdminSendAsync(_host, HttpMethod.Put, $"{AdminFieldChecksEndpoints.ChainsPath}/{kind}", session, json, ifMatch);

    private Task<HttpResponseMessage> AddAsync(Guid session, string kind, string list, string term)
        => AdminSendAsync(_host, HttpMethod.Post, AdminFieldChecksEndpoints.TermsPath, session, JsonSerializer.Serialize(new { kind, list, term }));

    private Task<HttpResponseMessage> DeleteAsync(Guid session, Guid term)
        => AdminSendAsync(_host, HttpMethod.Delete, $"{AdminFieldChecksEndpoints.TermsPath}/{term:D}", session);

    private async Task<JsonElement> ListAsync(Guid session, string query)
    {
        using var response = await AdminSendAsync(_host, HttpMethod.Get, AdminFieldChecksEndpoints.TermsPath + query, session);
        return await OkAsync(response);
    }

    private static List<string> TermsOf(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("term").GetString()!).ToList();

    private async Task<JsonElement> SetupAsync(Guid session, WebApplicationFactory<Program>? host = null)
    {
        using var response = await AdminSendAsync(host ?? _host, HttpMethod.Get, AdminFieldChecksEndpoints.BasePath, session);
        return await OkAsync(response);
    }

    private async Task<JsonElement> ChainAsync(Guid session, string kind)
        => (await SetupAsync(session)).GetProperty("chains").EnumerateArray().Single(c => c.GetProperty("kind").GetString() == kind);

    private async Task<string[]> StatesAsync(WebApplicationFactory<Program> host, Guid session, params string[] adapters)
    {
        var states = (await SetupAsync(session, host)).GetProperty("adapters").EnumerateArray()
            .ToDictionary(a => a.GetProperty("name").GetString()!, a => a.GetProperty("state").GetString()!);
        return adapters.Select(a => states[a]).ToArray();
    }

    private Task<List<AdminAuditEntry>> AuditAsync(Guid id)
        => ReadAsync(_host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == id).ToListAsync());

    private Task<int> AuditCountAsync() => ReadAsync(_host, db => db.AdminAuditLog.CountAsync());

    private static Task<JsonElement> OkAsync(HttpResponseMessage response) => JsonOfAsync(response, HttpStatusCode.OK);

    private static async Task AssertStaleAsync(HttpResponseMessage response) => await AssertSentenceAsync(response, AdminEditCopy.Conflict);
}
