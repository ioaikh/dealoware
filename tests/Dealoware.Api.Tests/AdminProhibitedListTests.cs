using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Prohibited;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>The console's host for the prohibited list, on its own PostgreSQL database when DB_HOST is set.</summary>
public sealed class AdminProhibitedListHost : IsolatedWebApplicationFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_admin_prohibited_list";
}

/// <summary>What the classes on <see cref="AdminProhibitedListHost"/> share: the list put back, and its requests.</summary>
internal static class ProhibitedListSupport
{
    public const string Base = AdminProhibitedListEndpoints.BasePath;

    /// <summary>The list as a new engine has it: the starting rows as they were written, and no other row.</summary>
    public static Task ResetListAsync(WebApplicationFactory<Program> host) => ReadAsync(host, async db =>
    {
        var starting = ProhibitedListStart.Rows.Select(r => r.Id).ToList();
        await db.ProhibitedEntries.Where(e => e.Kind == ProhibitedEntry.KindTerm && !starting.Contains(e.Id)).ExecuteDeleteAsync();
        var stored = await db.ProhibitedEntries.AsNoTracking().ToDictionaryAsync(e => e.Id);
        foreach (var row in ProhibitedListStart.Rows.Where(r => stored[r.Id].Version != 0))
        {
            await db.ProhibitedEntries.Where(e => e.Id == row.Id).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Text, row.Text)
                .SetProperty(e => e.Normalized, ProhibitedForm.WordsOf(row.Text))
                .SetProperty(e => e.CategoryId, row.CategoryId)
                .SetProperty(e => e.Outcome, row.Outcome)
                .SetProperty(e => e.UpdatedAt, ProhibitedListStart.At)
                .SetProperty(e => e.DeletedAt, (DateTimeOffset?)null)
                .SetProperty(e => e.Version, 0u));
        }

        await db.ProhibitedEntries.Where(e => !starting.Contains(e.Id)).ExecuteDeleteAsync();
        return 0;
    });

    public static Guid StartingId(string text) => ProhibitedListStart.Rows.Single(r => r.Text == text).Id;

    public static Task<HttpResponseMessage> AddAsync(WebApplicationFactory<Program> host, Guid session, object body)
        => AdminSendAsync(host, HttpMethod.Post, Base, session, JsonSerializer.Serialize(body));

    public static async Task<Guid> AddOkAsync(WebApplicationFactory<Program> host, Guid session, string text, Guid? categoryId = null, string? outcome = null, string kind = "term")
    {
        using var response = await AddAsync(host, session, new { kind, text, categoryId, outcome });
        return (await JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    public static async Task<(JsonElement Body, string ETag)> EntryAsync(WebApplicationFactory<Program> host, Guid session, Guid id)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, $"{Base}/{id:D}", session);
        return (await JsonOfAsync(response, HttpStatusCode.OK), Assert.Single(response.Headers.GetValues("ETag")));
    }

    public static Task<HttpResponseMessage> PatchAsync(WebApplicationFactory<Program> host, Guid session, Guid id, object body, string? ifMatch)
        => AdminSendAsync(host, HttpMethod.Patch, $"{Base}/{id:D}", session, JsonSerializer.Serialize(body), ifMatch);

    public static Task<HttpResponseMessage> IntentAsync(WebApplicationFactory<Program> host, Guid session, Guid id)
        => AdminSendAsync(host, HttpMethod.Post, $"{Base}/{id:D}/delete-intent", session);

    public static async Task<string> TokenAsync(WebApplicationFactory<Program> host, Guid session, Guid id)
    {
        using var response = await IntentAsync(host, session, id);
        return (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("confirmToken").GetString()!;
    }

    public static Task<HttpResponseMessage> DeleteAsync(WebApplicationFactory<Program> host, Guid session, Guid id, string? token)
        => AdminSendAsync(
            host, HttpMethod.Delete, $"{Base}/{id:D}", session,
            headers: token is null ? null : new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });

    public static async Task DeleteOkAsync(WebApplicationFactory<Program> host, Guid session, Guid id)
    {
        using var response = await DeleteAsync(host, session, id, await TokenAsync(host, session, id));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    public static Task<ProhibitedEntry> RowAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.ProhibitedEntries.AsNoTracking().SingleAsync(e => e.Id == id));

    public static Task<int> LiveCountAsync(WebApplicationFactory<Program> host)
        => ReadAsync(host, db => db.ProhibitedEntries.CountAsync(e => e.DeletedAt == null));

    public static Task<List<AdminAuditEntry>> AuditAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == id).ToListAsync());

    public static Task<int> AuditCountAsync(WebApplicationFactory<Program> host) => ReadAsync(host, db => db.AdminAuditLog.CountAsync());

    /// <summary>What an audit row keeps of a row of the list.</summary>
    public static (string? Kind, string? Text, string? CategoryId, string? Outcome) KeptOf(string? snapshot)
    {
        Assert.NotNull(snapshot);
        var kept = JsonDocument.Parse(snapshot).RootElement.GetProperty("ProhibitedEntry");
        Assert.Equal(["categoryId", "kind", "outcome", "text"], kept.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        return (kept.GetProperty("kind").GetString(), kept.GetProperty("text").GetString(), kept.GetProperty("categoryId").GetString(), kept.GetProperty("outcome").GetString());
    }

    /// <summary>The same engine whose field policy does not let the Core owner do this with the list.</summary>
    public static WebApplicationFactory<Program> Without(WebApplicationFactory<Program> host, FieldAction denied)
        => host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), denied, FieldClass.ProhibitedEntry));
        }));
}

/// <summary>
/// T23-60, and the console's part of T23-61 and T23-62 (A5, task document 3.11): the operator's API
/// for the prohibited list, through the real routes and the real session gate: the list and the read
/// with its <c>ETag</c>; add, change with <c>If-Match</c> and the two-step delete, of a word and of a
/// category; what is refused, with the member named or a sentence; one audit row for each change; a
/// published listing nobody edits stays as it is; a starting word deleted here stays deleted when the
/// engine starts again. That a new word counts for the next create and edit is proven with the text
/// check. The denials of every new route are <c>AdminRouteDenialTests</c>', the rules by themselves
/// <c>ProhibitedListTests</c>', the page <c>AdminProhibitedListPageTests</c>'.
/// </summary>
[Collection("WebAppTests")]
public class AdminProhibitedListTests : IClassFixture<AdminProhibitedListHost>, IAsyncLifetime
{
    private static readonly int StartingRows = ProhibitedListStart.Rows.Count;

    private readonly AdminProhibitedListHost _host;

    /// <summary>The audit log keeps every test's rows, and the starting rows are the same in each.</summary>
    private HashSet<Guid> _earlierAudits = [];

    public AdminProhibitedListTests(AdminProhibitedListHost host)
    {
        _host = host;
    }

    public async Task InitializeAsync()
    {
        await ProhibitedListSupport.ResetListAsync(_host);
        _earlierAudits = await ReadAsync(_host, db => db.AdminAuditLog.Select(a => a.Id).ToHashSetAsync());
    }

    public Task DisposeAsync() => ProhibitedListSupport.ResetListAsync(_host);

    // ---- The reads -------------------------------------------------------------------------------

    [Fact]
    public async Task T23_60_TheList_HoldsTheStartingRows_CategoriesInTheirOrder_EachWithItsWords()
    {
        var session = await AdminSessionAsync(_host);

        using var response = await AdminSendAsync(_host, HttpMethod.Get, ProhibitedListSupport.Base, session);

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(StartingRows, body.GetProperty("total").GetInt32());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(
            ["Stolen property", "Weapons", "Another person's identity documents", "Controlled substances"],
            items.Where(i => i.GetProperty("kind").GetString() == "category").Select(i => i.GetProperty("text").GetString()));
        Assert.Equal(
            ["id", "kind", "text", "categoryId", "outcome", "effectiveOutcome", "version", "createdAt", "updatedAt"],
            items[0].EnumerateObject().Select(p => p.Name));

        // A category, then its words by the alphabet, each with its own outcome or its category's.
        Assert.Equal(
            ["Stolen property", "icloud locked", "serial number removed", "stolen goods", "stolen property", "vin removed", "Weapons"],
            items.Take(7).Select(i => i.GetProperty("text").GetString()));
        Assert.Equal(
            [("block", "block"), ("hold", "hold"), ("hold", "hold"), (null, "block"), (null, "block"), ("hold", "hold"), ("block", "block")],
            items.Take(7).Select(i => (i.GetProperty("outcome").GetString(), i.GetProperty("effectiveOutcome").GetString()!)));
        Assert.All(items.Skip(1).Take(5), i => Assert.Equal(ProhibitedListStart.StolenProperty, i.GetProperty("categoryId").GetGuid()));
        // The words without a category come last.
        Assert.Equal(["1:1 replica", "counterfeit", "stolen"], items.TakeLast(3).Select(i => i.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task T23_60_TheRead_GivesTheRowWithItsETag_AndADeletedOrUnknownRowIs404()
    {
        var session = await AdminSessionAsync(_host);
        var rifle = ProhibitedListSupport.StartingId("rifle");

        var (body, etag) = await ProhibitedListSupport.EntryAsync(_host, session, rifle);
        Assert.Equal("rifle", body.GetProperty("text").GetString());
        Assert.Matches("^\"0-[0-9a-f]{16}\"$", etag);

        await ProhibitedListSupport.DeleteOkAsync(_host, session, rifle);
        foreach (var id in new[] { rifle, Guid.NewGuid() })
        {
            using var response = await AdminSendAsync(_host, HttpMethod.Get, $"{ProhibitedListSupport.Base}/{id:D}", session);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    // ---- Add -------------------------------------------------------------------------------------

    [Fact]
    public async Task T23_60_AWordAndACategory_AreAdded_With201_AndOneAuditRowEach()
    {
        var session = await AdminSessionAsync(_host);

        Guid category;
        using (var response = await ProhibitedListSupport.AddAsync(_host, session, new { kind = "category", text = "  Made-up things ", outcome = "hold" }))
        {
            var body = await JsonOfAsync(response, HttpStatusCode.Created);
            category = body.GetProperty("id").GetGuid();
            Assert.Equal($"{ProhibitedListSupport.Base}/{category:D}", response.Headers.Location?.ToString());
            Assert.Equal((await ProhibitedListSupport.EntryAsync(_host, session, category)).ETag, Assert.Single(response.Headers.GetValues("ETag")));
            Assert.Equal(
                ("category", "Made-up things", "hold"),
                (body.GetProperty("kind").GetString(), body.GetProperty("text").GetString(), body.GetProperty("outcome").GetString()));
        }

        var created = Assert.Single(await AuditAsync(category));
        Assert.Equal((AdminAuditActions.EntityCreate, "ProhibitedEntry", TestCoreOwner.Email), (created.Action, created.EntityType, created.ActorEmail));
        Assert.Null(created.BeforeSnapshot);
        Assert.Equal(("category", "Made-up things", null, "hold"), ProhibitedListSupport.KeptOf(created.AfterSnapshot));
        Assert.Equal(0, VersionOf(created.AfterSnapshot));

        // A word that takes its category's outcome, and one with no category and its own.
        var word = await ProhibitedListSupport.AddOkAsync(_host, session, "Invented Thing", category);
        var alone = await ProhibitedListSupport.AddOkAsync(_host, session, "другая вещь", outcome: "block");
        var (read, _) = await ProhibitedListSupport.EntryAsync(_host, session, word);
        Assert.Equal((null, "hold"), (read.GetProperty("outcome").GetString(), read.GetProperty("effectiveOutcome").GetString()!));
        Assert.Equal("invented thing", (await ProhibitedListSupport.RowAsync(_host, word)).Normalized);
        Assert.Equal(
            ("term", "Invented Thing", category.ToString("D"), null),
            ProhibitedListSupport.KeptOf(Assert.Single(await AuditAsync(word)).AfterSnapshot));
        Assert.Equal(
            ("term", "другая вещь", null, "block"),
            ProhibitedListSupport.KeptOf(Assert.Single(await AuditAsync(alone)).AfterSnapshot));
        Assert.Equal(StartingRows + 3, await ProhibitedListSupport.LiveCountAsync(_host));
    }

    public static TheoryData<string, string, string> AddRefusals => new()
    {
        { """{"kind":"word","text":"x","outcome":"hold"}""", "kind", AdminProhibitedListCopy.KindUnknown },
        { """{"text":"x","outcome":"hold"}""", "kind", AdminProhibitedListCopy.KindUnknown },
        { """{"kind":"term","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextEmpty },
        { """{"kind":"term","text":"  ","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextEmpty },
        { """{"kind":"term","text":"!!! --","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextEmpty },
        // Marks and invisible characters only: nothing is left in the matching form.
        { """{"kind":"term","text":"\u200b\u3164\u0301","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextEmpty },
        { "{\"kind\":\"term\",\"text\":\"" + new string('a', 101) + "\",\"outcome\":\"hold\"}", "text", AdminProhibitedListCopy.TextLong },
        { """{"kind":"term","text":"a\u0000b","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextUnreadable },
        { """{"kind":"term","text":"a\nb","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextUnreadable },
        { """{"kind":"term","text":"x","outcome":"pass"}""", "outcome", AdminProhibitedListCopy.OutcomeUnknown },
        { """{"kind":"term","text":"x"}""", "outcome", AdminProhibitedListCopy.OutcomeMissing },
        { """{"kind":"category","text":"x"}""", "outcome", AdminProhibitedListCopy.OutcomeMissing },
        { "{\"kind\":\"category\",\"text\":\"x\",\"outcome\":\"hold\",\"categoryId\":\"" + ProhibitedListStart.Weapons.ToString("D") + "\"}", "categoryId", AdminProhibitedListCopy.CategoryInCategory },
        { """{"kind":"term","text":"x","categoryId":"weapons"}""", "categoryId", AdminProhibitedListCopy.CategoryUnknown },
        { """{"kind":"term","text":"x","categoryId":"0b6c1f0e-3a54-4c58-9f0e-6f1d2c3b4a59"}""", "categoryId", AdminProhibitedListCopy.CategoryUnknown },
        // A word is no category.
        { "{\"kind\":\"term\",\"text\":\"x\",\"categoryId\":\"" + ProhibitedListSupport.StartingId("rifle").ToString("D") + "\"}", "categoryId", AdminProhibitedListCopy.CategoryUnknown },
        // Repeats, in whatever way they are written.
        { """{"kind":"term","text":"rifle","outcome":"block"}""", "text", AdminProhibitedListCopy.TextRepeated },
        { """{"kind":"term","text":"-RÍFLE-","outcome":"block"}""", "text", AdminProhibitedListCopy.TextRepeated },
        { """{"kind":"category","text":"WEAPONS","outcome":"hold"}""", "text", AdminProhibitedListCopy.TextRepeated }
    };

    [Theory]
    [MemberData(nameof(AddRefusals))]
    public async Task T23_60_AnAddThatBreaksARule_Is400_WithTheMemberNamed_AndWritesNothing(string body, string member, string sentence)
    {
        var session = await AdminSessionAsync(_host);
        var audits = await ProhibitedListSupport.AuditCountAsync(_host);

        using var response = await AdminSendAsync(_host, HttpMethod.Post, ProhibitedListSupport.Base, session, body);

        Assert.Equal(new Dictionary<string, string> { [member] = sentence }, await FieldsAsync(response));
        Assert.Equal(StartingRows, await ProhibitedListSupport.LiveCountAsync(_host));
        Assert.Equal(audits, await ProhibitedListSupport.AuditCountAsync(_host));
    }

    [Theory]
    [InlineData("""{"kind":"term","text":"x","outcome":"hold","colour":"red"}""")]
    [InlineData("""{"kind":"term","text":"x","text":"y","outcome":"hold"}""")]
    [InlineData("""{"kind":"term","text":5,"outcome":"hold"}""")]
    [InlineData("""["term"]""")]
    [InlineData("""{"kind":"term","text":"\ud800","outcome":"hold"}""")]
    [InlineData("not json")]
    public async Task T23_60_ABodyNoRuleKnows_IsTheGeneric400(string body)
    {
        var session = await AdminSessionAsync(_host);
        using (var add = await AdminSendAsync(_host, HttpMethod.Post, ProhibitedListSupport.Base, session, body))
            await AssertGenericAsync(add);
        var rifle = ProhibitedListSupport.StartingId("rifle");
        var (_, etag) = await ProhibitedListSupport.EntryAsync(_host, session, rifle);
        using (var change = await AdminSendAsync(_host, HttpMethod.Patch, $"{ProhibitedListSupport.Base}/{rifle:D}", session, body, etag))
            await AssertGenericAsync(change);
        Assert.Equal(StartingRows, await ProhibitedListSupport.LiveCountAsync(_host));
    }

    [Fact]
    public async Task T23_60_AFullList_TakesNoMore_AndADeletedRowFreesItsPlace()
    {
        var session = await AdminSessionAsync(_host);
        await FillToAsync(ProhibitedListRules.MaxLive);
        using (var refused = await ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = "one more", outcome = "hold" }))
            await AssertSentenceAsync(refused, AdminProhibitedListCopy.ListFull);
        Assert.Equal(ProhibitedListRules.MaxLive, await ProhibitedListSupport.LiveCountAsync(_host));

        await ProhibitedListSupport.DeleteOkAsync(_host, session, ProhibitedListSupport.StartingId("rifle"));
        await ProhibitedListSupport.AddOkAsync(_host, session, "one more", outcome: "hold");
    }

    // ---- Change ----------------------------------------------------------------------------------

    [Fact]
    public async Task T23_60_AChange_NeedsTheRowsToken_ThenSaves_WithOneAuditRowOfBeforeAndAfter()
    {
        var session = await AdminSessionAsync(_host);
        var id = ProhibitedListSupport.StartingId("rifle");
        var (_, etag) = await ProhibitedListSupport.EntryAsync(_host, session, id);

        using (var missing = await ProhibitedListSupport.PatchAsync(_host, session, id, new { text = "long rifle" }, ifMatch: null))
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        using (var malformed = await ProhibitedListSupport.PatchAsync(_host, session, id, new { text = "long rifle" }, "no-token"))
            await AssertGenericAsync(malformed);
        Assert.Empty(await AuditAsync(id));

        // The members left out stay.
        using (var saved = await ProhibitedListSupport.PatchAsync(_host, session, id, new { text = "long rifle" }, etag))
        {
            var body = await JsonOfAsync(saved, HttpStatusCode.OK);
            Assert.Equal(
                ("long rifle", ProhibitedListStart.Weapons, "hold", 1),
                (body.GetProperty("text").GetString(), body.GetProperty("categoryId").GetGuid(), body.GetProperty("outcome").GetString(), body.GetProperty("version").GetInt32()));
            Assert.Matches("^\"1-[0-9a-f]{16}\"$", Assert.Single(saved.Headers.GetValues("ETag")));
        }

        var edit = Assert.Single(await AuditAsync(id));
        Assert.Equal((AdminAuditActions.EntityEdit, "ProhibitedEntry"), (edit.Action, edit.EntityType));
        var weapons = ProhibitedListStart.Weapons.ToString("D");
        Assert.Equal(("term", "rifle", weapons, "hold"), ProhibitedListSupport.KeptOf(edit.BeforeSnapshot));
        Assert.Equal(("term", "long rifle", weapons, "hold"), ProhibitedListSupport.KeptOf(edit.AfterSnapshot));
        Assert.Equal((0, 1), (VersionOf(edit.BeforeSnapshot), VersionOf(edit.AfterSnapshot)));
        var row = await ProhibitedListSupport.RowAsync(_host, id);
        Assert.Equal("long rifle", row.Normalized);
        // The rule after a release compares this time with the release's.
        Assert.True(row.UpdatedAt > ProhibitedListStart.At);

        // The first token is stale now.
        using (var stale = await ProhibitedListSupport.PatchAsync(_host, session, id, new { text = "short rifle" }, etag))
            await AssertSentenceAsync(stale, AdminEditCopy.Conflict);
        Assert.Single(await AuditAsync(id));

        // The word it had is free; its own words stay its own.
        await ProhibitedListSupport.AddOkAsync(_host, session, "rifle", outcome: "hold");
        using (var spelled = await ProhibitedListSupport.PatchAsync(_host, session, id, new { text = "Long-Rifle" }, (await ProhibitedListSupport.EntryAsync(_host, session, id)).ETag))
            Assert.Equal("Long-Rifle", (await JsonOfAsync(spelled, HttpStatusCode.OK)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task T23_60_AWord_MovesToAnotherCategory_TakesItsOutcome_AndLeavesEveryCategory()
    {
        var session = await AdminSessionAsync(_host);
        var id = ProhibitedListSupport.StartingId("stolen");

        async Task<JsonElement> ChangeAsync(object body)
        {
            using var response = await ProhibitedListSupport.PatchAsync(_host, session, id, body, (await ProhibitedListSupport.EntryAsync(_host, session, id)).ETag);
            return await JsonOfAsync(response, HttpStatusCode.OK);
        }

        var moved = await ChangeAsync(new { categoryId = ProhibitedListStart.StolenProperty, outcome = (string?)null });
        Assert.Equal((null, "block"), (moved.GetProperty("outcome").GetString(), moved.GetProperty("effectiveOutcome").GetString()!));

        // The category's own change is what its words then do; no row of theirs changes.
        var (_, etag) = await ProhibitedListSupport.EntryAsync(_host, session, ProhibitedListStart.StolenProperty);
        using (var held = await ProhibitedListSupport.PatchAsync(_host, session, ProhibitedListStart.StolenProperty, new { outcome = "hold" }, etag))
            Assert.Equal("hold", (await JsonOfAsync(held, HttpStatusCode.OK)).GetProperty("effectiveOutcome").GetString());
        var (read, _) = await ProhibitedListSupport.EntryAsync(_host, session, id);
        Assert.Equal(("hold", 1), (read.GetProperty("effectiveOutcome").GetString()!, read.GetProperty("version").GetInt32()));

        var alone = await ChangeAsync(new { categoryId = (string?)null, outcome = "block" });
        Assert.Equal(JsonValueKind.Null, alone.GetProperty("categoryId").ValueKind);
        Assert.Equal(2, (await AuditAsync(id)).Count);
    }

    [Fact]
    public async Task T23_60_AChangeThatBreaksARule_Is400_WithTheMemberNamed_AndChangesNothing()
    {
        var session = await AdminSessionAsync(_host);
        var word = ProhibitedListSupport.StartingId("rifle");
        var alone = ProhibitedListSupport.StartingId("counterfeit");
        var audits = await ProhibitedListSupport.AuditCountAsync(_host);

        foreach (var (id, body, member, sentence) in new (Guid, object, string, string)[]
                 {
                     (word, new { kind = "category" }, "kind", AdminProhibitedListCopy.KindFixed),
                     (word, new { text = "…" }, "text", AdminProhibitedListCopy.TextEmpty),
                     (word, new { text = (string?)null }, "text", AdminProhibitedListCopy.TextEmpty),
                     (word, new { text = "PISTOL" }, "text", AdminProhibitedListCopy.TextRepeated),
                     (word, new { outcome = "refuse" }, "outcome", AdminProhibitedListCopy.OutcomeUnknown),
                     (word, new { categoryId = alone }, "categoryId", AdminProhibitedListCopy.CategoryUnknown),
                     (word, new { categoryId = "none" }, "categoryId", AdminProhibitedListCopy.CategoryUnknown),
                     (alone, new { outcome = (string?)null }, "outcome", AdminProhibitedListCopy.OutcomeMissing),
                     (ProhibitedListStart.Weapons, new { outcome = (string?)null }, "outcome", AdminProhibitedListCopy.OutcomeMissing),
                     (ProhibitedListStart.Weapons, new { categoryId = ProhibitedListStart.StolenProperty }, "categoryId", AdminProhibitedListCopy.CategoryInCategory),
                     (ProhibitedListStart.Weapons, new { text = "stolen property" }, "text", AdminProhibitedListCopy.TextRepeated),
                     (word, new { text = " rifle " }, AdminEditCopy.FormKey, AdminEditCopy.NoChanges),
                     (word, new { }, AdminEditCopy.FormKey, AdminEditCopy.NoChanges)
                 })
        {
            using var response = await ProhibitedListSupport.PatchAsync(_host, session, id, body, (await ProhibitedListSupport.EntryAsync(_host, session, id)).ETag);
            Assert.Equal(new Dictionary<string, string> { [member] = sentence }, await FieldsAsync(response));
        }

        foreach (var id in new[] { word, alone, ProhibitedListStart.Weapons })
            Assert.Equal(0u, (await ProhibitedListSupport.RowAsync(_host, id)).Version);
        Assert.Equal(audits, await ProhibitedListSupport.AuditCountAsync(_host));

        using (var unknown = await ProhibitedListSupport.PatchAsync(_host, session, Guid.NewGuid(), new { text = "x" }, "\"0-0123456789abcdef\""))
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ---- Delete ----------------------------------------------------------------------------------

    [Fact]
    public async Task T23_60_ADelete_TakesTwoSteps_IsSoft_AndLeavesOneAuditRow()
    {
        var session = await AdminSessionAsync(_host);
        var id = ProhibitedListSupport.StartingId("rifle");
        string token;
        using (var intent = await ProhibitedListSupport.IntentAsync(_host, session, id))
        {
            var body = await JsonOfAsync(intent, HttpStatusCode.OK);
            Assert.Equal("no-store", intent.Headers.CacheControl?.ToString());
            Assert.Equal(("prohibited-list", id), (body.GetProperty("entityType").GetString(), body.GetProperty("id").GetGuid()));
            Assert.Equal("rifle", body.GetProperty("identity").GetProperty("text").GetString());
            token = body.GetProperty("confirmToken").GetString()!;
        }

        using (var none = await ProhibitedListSupport.DeleteAsync(_host, session, id, token: null))
            Assert.Equal(HttpStatusCode.PreconditionRequired, none.StatusCode);
        using (var malformed = await ProhibitedListSupport.DeleteAsync(_host, session, id, "abc"))
            await AssertGenericAsync(malformed);
        using (var unknown = await ProhibitedListSupport.DeleteAsync(_host, session, id, new string('0', 64)))
            await AssertTokenRefusedAsync(unknown);
        // Made for this row in this session, and for no other.
        using (var other = await ProhibitedListSupport.DeleteAsync(_host, session, ProhibitedListSupport.StartingId("pistol"), token))
            await AssertTokenRefusedAsync(other);
        using (var elsewhere = await ProhibitedListSupport.DeleteAsync(_host, await AdminSessionAsync(_host), id, token))
            await AssertTokenRefusedAsync(elsewhere);
        using (var inTheAddress = await AdminSendAsync(_host, HttpMethod.Delete, $"{ProhibitedListSupport.Base}/{id:D}?token={token}", session))
            await AssertGenericAsync(inTheAddress);
        Assert.Null((await ProhibitedListSupport.RowAsync(_host, id)).DeletedAt);
        Assert.Empty(await AuditAsync(id));

        using (var deleted = await ProhibitedListSupport.DeleteAsync(_host, session, id, token))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var row = await ProhibitedListSupport.RowAsync(_host, id);
        Assert.Equal((true, 1u), (row.DeletedAt is not null, row.Version));
        var audit = Assert.Single(await AuditAsync(id));
        Assert.Equal((AdminAuditActions.EntityDelete, "ProhibitedEntry"), (audit.Action, audit.EntityType));
        Assert.Equal("rifle", ProhibitedListSupport.KeptOf(audit.BeforeSnapshot).Text);
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(audit.BeforeSnapshot!).RootElement.GetProperty("SoftDeletedAt").ValueKind);
        Assert.Equal(JsonValueKind.String, JsonDocument.Parse(audit.AfterSnapshot!).RootElement.GetProperty("SoftDeletedAt").ValueKind);

        using (var again = await ProhibitedListSupport.DeleteAsync(_host, session, id, token))
            await AssertTokenRefusedAsync(again);
        using (var gone = await ProhibitedListSupport.IntentAsync(_host, session, id))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        // The word can be added again, as a row of its own.
        Assert.NotEqual(id, await ProhibitedListSupport.AddOkAsync(_host, session, "rifle", outcome: "hold"));
    }

    [Fact]
    public async Task T23_60_ARowChangedAfterTheDeleteWasOpened_IsNotDeleted()
    {
        var session = await AdminSessionAsync(_host);
        var id = ProhibitedListSupport.StartingId("rifle");
        var token = await ProhibitedListSupport.TokenAsync(_host, session, id);
        using (var changed = await ProhibitedListSupport.PatchAsync(_host, session, id, new { outcome = "block" }, (await ProhibitedListSupport.EntryAsync(_host, session, id)).ETag))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        using (var refused = await ProhibitedListSupport.DeleteAsync(_host, session, id, token))
            await AssertSentenceAsync(refused, AdminDeleteCopy.Changed);
        Assert.Null((await ProhibitedListSupport.RowAsync(_host, id)).DeletedAt);
    }

    [Fact]
    public async Task T23_60_ACategoryWithWords_IsNotDeleted_AnEmptyOneIs()
    {
        var session = await AdminSessionAsync(_host);
        using (var words = await ProhibitedListSupport.IntentAsync(_host, session, ProhibitedListStart.StolenProperty))
            await AssertSentenceAsync(words, AdminProhibitedListCopy.CategoryHasWords);

        // Empty when the delete was opened, with a word when it is sent.
        var category = await ProhibitedListSupport.AddOkAsync(_host, session, "Made-up things", outcome: "hold", kind: "category");
        var token = await ProhibitedListSupport.TokenAsync(_host, session, category);
        var word = await ProhibitedListSupport.AddOkAsync(_host, session, "invented thing", category);
        using (var late = await ProhibitedListSupport.DeleteAsync(_host, session, category, token))
            await AssertSentenceAsync(late, AdminProhibitedListCopy.CategoryHasWords);
        Assert.Null((await ProhibitedListSupport.RowAsync(_host, category)).DeletedAt);

        await ProhibitedListSupport.DeleteOkAsync(_host, session, word);
        await ProhibitedListSupport.DeleteOkAsync(_host, session, category);
        // A deleted category takes no word.
        using (var orphan = await ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = "another thing", categoryId = category }))
            Assert.Equal(AdminProhibitedListCopy.CategoryUnknown, (await FieldsAsync(orphan))["categoryId"]);
        Assert.Equal(StartingRows, await ProhibitedListSupport.LiveCountAsync(_host));
    }

    // ---- The field policy --------------------------------------------------------------------------

    [Fact]
    public async Task T23_60_WithoutTheFieldPolicysWord_NothingIsReadOrWritten()
    {
        var session = await AdminSessionAsync(_host);
        var id = ProhibitedListSupport.StartingId("rifle");
        var (_, etag) = await ProhibitedListSupport.EntryAsync(_host, session, id);
        var token = await ProhibitedListSupport.TokenAsync(_host, session, id);

        await using (var noWrite = ProhibitedListSupport.Without(_host, FieldAction.Write))
        {
            using var add = await ProhibitedListSupport.AddAsync(noWrite, await AdminSessionAsync(noWrite), new { kind = "term", text = "x", outcome = "hold" });
            await AssertGenericAsync(add);
            using var change = await ProhibitedListSupport.PatchAsync(noWrite, session, id, new { text = "x" }, etag);
            await AssertGenericAsync(change);
            using var intent = await ProhibitedListSupport.IntentAsync(noWrite, session, id);
            await AssertGenericAsync(intent);
            using var delete = await ProhibitedListSupport.DeleteAsync(noWrite, session, id, token);
            await AssertGenericAsync(delete);
        }

        await using (var noRead = ProhibitedListSupport.Without(_host, FieldAction.Read))
        {
            using var read = await AdminSendAsync(noRead, HttpMethod.Get, $"{ProhibitedListSupport.Base}/{id:D}", session);
            await AssertGenericAsync(read);
        }

        await using (var noList = ProhibitedListSupport.Without(_host, FieldAction.List))
        {
            using var list = await AdminSendAsync(noList, HttpMethod.Get, ProhibitedListSupport.Base, session);
            await AssertGenericAsync(list);
        }

        Assert.Equal(0u, (await ProhibitedListSupport.RowAsync(_host, id)).Version);
        Assert.Empty(await AuditAsync(id));
    }

    // ---- T23-61, T23-62 ----------------------------------------------------------------------------

    [Fact]
    public async Task T23_61_APublishedListingNobodyEdits_StaysAsItIs_WhenItsWordComesOnTheList()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body("An entirely invented thing"));
        var before = await ListingAsync(_host, listing);
        Assert.Equal(ListingStatus.Active, before.Status);
        var session = await AdminSessionAsync(_host);

        await ProhibitedListSupport.AddOkAsync(_host, session, "invented thing", outcome: "block");

        var after = await ListingAsync(_host, listing);
        Assert.Equal((before.Status, before.Version, before.UpdatedAt), (after.Status, after.Version, after.UpdatedAt));
        Assert.Empty(await HoldsAsync(_host, listing));
    }

    [Fact]
    public async Task T23_62_AStartingWordTheOperatorDeleted_IsNotBackWhenTheEngineStartsAgain()
    {
        var session = await AdminSessionAsync(_host);
        var id = ProhibitedListSupport.StartingId("rifle");
        await ProhibitedListSupport.DeleteOkAsync(_host, session, id);

        // Another start of the engine on the same store.
        await using var again = _host.WithWebHostBuilder(_ => { });
        using var response = await AdminSendAsync(again, HttpMethod.Get, ProhibitedListSupport.Base, await AdminSessionAsync(again));

        var items = (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(StartingRows - 1, items.Count);
        Assert.DoesNotContain(items, i => i.GetProperty("text").GetString() == "rifle");
    }

    /// <summary>
    /// No category is kept from a delete, the one whose row holds the list's writes included: its row
    /// stands, deleted, and an add, a change and a delete go on after it.
    /// </summary>
    [Fact]
    public async Task T23_60_EveryStartingCategory_CanBeDeletedOnceEmpty_AndTheListStillTakesWrites()
    {
        var session = await AdminSessionAsync(_host);
        var categories = ProhibitedListStart.Rows.Where(r => r.Kind == ProhibitedEntry.KindCategory).Select(r => r.Id).ToList();
        Assert.Contains(ProhibitedListStart.Weapons, categories);
        foreach (var category in categories)
            await EmptyAndDeleteAsync(session, category);

        Assert.NotNull((await ProhibitedListSupport.RowAsync(_host, ProhibitedListStart.Weapons)).DeletedAt);
        Assert.Equal(3, await ProhibitedListSupport.LiveCountAsync(_host));
        var id = await ProhibitedListSupport.AddOkAsync(_host, session, "invented thing", outcome: "hold");
        using (var changed = await ProhibitedListSupport.PatchAsync(_host, session, id, new { outcome = "block" }, (await ProhibitedListSupport.EntryAsync(_host, session, id)).ETag))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await ProhibitedListSupport.DeleteOkAsync(_host, session, id);
        Assert.Equal(3, await ProhibitedListSupport.LiveCountAsync(_host));
    }

    // ---- Writes at once ------------------------------------------------------------------------------

    /// <summary>The writes queue on the row of the category Weapons, so each race runs with it live and with it deleted.</summary>
    [PostgresOnlyFact]
    public Task T23_60_TwoAddsAtOnce_CannotPassTheLimit_NorStoreOneWordTwice()
        => TwoAddsAtOnceAsync(weaponsDeleted: false);

    [PostgresOnlyFact]
    public Task T23_60_TwoAddsAtOnce_WithWeaponsDeleted_CannotPassTheLimit_NorStoreOneWordTwice()
        => TwoAddsAtOnceAsync(weaponsDeleted: true);

    private async Task TwoAddsAtOnceAsync(bool weaponsDeleted)
    {
        var session = await AdminSessionAsync(_host);
        if (weaponsDeleted)
            await EmptyAndDeleteAsync(session, ProhibitedListStart.Weapons);
        var same = await BothAsync(
            () => ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = "invented thing", outcome = "hold" }),
            () => ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = "Invented-Thing", outcome = "block" }));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.BadRequest], same);

        await FillToAsync(ProhibitedListRules.MaxLive - 1);
        var last = await BothAsync(
            () => ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = "last thing", outcome = "hold" }),
            () => ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = "very last thing", outcome = "hold" }));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], last);
        Assert.Equal(ProhibitedListRules.MaxLive, await ProhibitedListSupport.LiveCountAsync(_host));
    }

    [PostgresOnlyFact]
    public Task T23_60_AWordAddedWhileItsCategoryIsDeleted_NeverStandsInADeletedCategory()
        => AWordAddedWhileItsCategoryIsDeletedAsync(weaponsDeleted: false);

    [PostgresOnlyFact]
    public Task T23_60_AWordAddedWhileItsCategoryIsDeleted_WithWeaponsDeleted_NeverStandsInADeletedCategory()
        => AWordAddedWhileItsCategoryIsDeletedAsync(weaponsDeleted: true);

    private async Task AWordAddedWhileItsCategoryIsDeletedAsync(bool weaponsDeleted)
    {
        var session = await AdminSessionAsync(_host);
        if (weaponsDeleted)
            await EmptyAndDeleteAsync(session, ProhibitedListStart.Weapons);
        for (var round = 0; round < 5; round++)
        {
            var category = await ProhibitedListSupport.AddOkAsync(_host, session, $"Made-up things {round}", outcome: "hold", kind: "category");
            var token = await ProhibitedListSupport.TokenAsync(_host, session, category);
            var statuses = await BothAsync(
                () => ProhibitedListSupport.AddAsync(_host, session, new { kind = "term", text = $"invented thing {round}", categoryId = category }),
                () => ProhibitedListSupport.DeleteAsync(_host, session, category, token));

            // The add first: the delete meets a category with a word. The delete first: the add meets no category.
            var deleted = (await ProhibitedListSupport.RowAsync(_host, category)).DeletedAt is not null;
            Assert.Equal(deleted ? [HttpStatusCode.NoContent, HttpStatusCode.BadRequest] : [HttpStatusCode.Created, HttpStatusCode.Conflict], statuses);
            Assert.Equal(deleted ? 0 : 1, await ReadAsync(_host, db => db.ProhibitedEntries.CountAsync(e => e.CategoryId == category && e.DeletedAt == null)));
        }
    }

    // ---- harness -------------------------------------------------------------------------------------

    /// <summary>The audit rows this test left about a row of the list.</summary>
    private async Task<List<AdminAuditEntry>> AuditAsync(Guid id)
        => (await ProhibitedListSupport.AuditAsync(_host, id)).Where(a => !_earlierAudits.Contains(a.Id)).ToList();

    /// <summary>Deletes a starting category through the console: its words first, then itself.</summary>
    private async Task EmptyAndDeleteAsync(Guid session, Guid category)
    {
        foreach (var word in ProhibitedListStart.Rows.Where(r => r.CategoryId == category))
            await ProhibitedListSupport.DeleteOkAsync(_host, session, word.Id);
        await ProhibitedListSupport.DeleteOkAsync(_host, session, category);
        Assert.NotNull((await ProhibitedListSupport.RowAsync(_host, category)).DeletedAt);
    }

    /// <summary>Two requests at once: their statuses, the lower one first.</summary>
    private static async Task<HttpStatusCode[]> BothAsync(Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        var replies = await Task.WhenAll(Task.Run(first), Task.Run(second));
        var statuses = replies.Select(r => r.StatusCode).Order().ToArray();
        foreach (var reply in replies)
            reply.Dispose();
        return statuses;
    }

    private async Task FillToAsync(int live)
    {
        var missing = live - await ProhibitedListSupport.LiveCountAsync(_host);
        await ReadAsync(_host, db =>
        {
            for (var i = 0; i < missing; i++)
                db.ProhibitedEntries.Add(ProhibitedEntry.Term($"filler {i}", null, ProhibitedOutcome.Hold, DateTimeOffset.UtcNow));
            return db.SaveChangesAsync();
        });
        Assert.Equal(live, await ProhibitedListSupport.LiveCountAsync(_host));
    }

    private static async Task AssertTokenRefusedAsync(HttpResponseMessage response)
    {
        var body = await JsonOfAsync(response, HttpStatusCode.Conflict);
        Assert.Equal(AdminDeleteCopy.TokenInvalidError, body.GetProperty("error").GetString());
    }
}
