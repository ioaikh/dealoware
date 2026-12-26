using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.FieldChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-23 (E1.8, A6, task document 2.7, 3.3): the queue of words the AI model proposed. A word does
/// nothing while it waits. The operator's approve adds the entry in the same transaction, two audit
/// rows under one correlation ID; a reject keeps nothing of the word but its hash, in the row, in the
/// answer and in the audit log. Both take the word's token (428, 409), and a word is decided once.
/// The intake: a word the model proposed waits once for its kind, never when it is an entry or was
/// decided before, 200 at most, and what goes wrong there is not the write's.
/// Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class FieldTermProposalTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private readonly FieldCheckHost _host;

    public FieldTermProposalTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    [Fact]
    public void T61_23_AProposal_KeepsItsMatchingFormAndHash_IsDecidedOnce_AndARejectedOneLosesItsWord()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var proposal = FieldTermProposal.Propose(FieldKinds.Subject, FieldTermLists.Refuse, " Text--ME! ", FieldCheckAdapters.Model, now);
        Assert.Equal(("text me", FieldTermProposal.Pending, 0u), (proposal.Term, proposal.State, proposal.Version));
        Assert.Matches("^[0-9a-f]{64}$", proposal.TermHash);
        // The same word however it is written, and no other word.
        Assert.Equal(proposal.TermHash, FieldTermProposal.HashOf("TEXT me"));
        Assert.NotEqual(proposal.TermHash, FieldTermProposal.HashOf("text my"));

        Assert.True(proposal.Reject(now.AddMinutes(1)));
        Assert.Equal((null, FieldTermProposal.Rejected, 1u, now.AddMinutes(1)), (proposal.Term, proposal.State, proposal.Version, proposal.DecidedAt));
        Assert.Equal(FieldTermProposal.HashOf("text me"), proposal.TermHash);
        Assert.False(proposal.Reject(now));
        Assert.False(proposal.Approve(now));

        var approved = FieldTermProposal.Propose(FieldKinds.Subject, FieldTermLists.Accept, "lamp", FieldCheckAdapters.Model, now);
        Assert.True(approved.Approve(now));
        Assert.Equal(("lamp", FieldTermProposal.Approved), (approved.Term, approved.State));
        Assert.False(approved.Reject(now));
        Assert.Equal("lamp", approved.Term);
    }

    [Fact]
    public async Task T61_23_TheQueue_ListsTheWordsThatWait_OldestFirst_InPages_AndNoneOfThemActs()
    {
        var session = await AdminSessionAsync(_host);
        var words = new List<FieldTermProposal>();
        foreach (var word in new[] { "zyxw", "yxwv", "xwvu" })
            words.Add(await AddProposalAsync(_host, word));

        var page = await QueueAsync(session, string.Empty);
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(words.Select(w => w.Id), items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(
            ["id", "kind", "list", "term", "adapter", "state", "createdAt", "decidedAt", "version", "etag"],
            items[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            (FieldKinds.Description, FieldTermLists.Refuse, "zyxw", FieldCheckAdapters.Model, FieldTermProposal.Pending, 0, TagOf(words[0])),
            (items[0].GetProperty("kind").GetString(), items[0].GetProperty("list").GetString(), items[0].GetProperty("term").GetString(),
                items[0].GetProperty("adapter").GetString(), items[0].GetProperty("state").GetString(), items[0].GetProperty("version").GetInt32(),
                items[0].GetProperty("etag").GetString()));
        var second = await QueueAsync(session, "?limit=1&offset=1");
        Assert.Equal((3, words[1].Id), (second.GetProperty("total").GetInt32(), Assert.Single(second.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid()));

        var owner = await RegisterAsync(_host, "owner");
        await CreateIdAsync(owner.Client, WithDescription("a zyxw text"));
    }

    [Fact]
    public async Task T61_23_AnApprove_AddsTheEntry_WithTwoAuditRowsUnderOneCorrelationId_AndActsOnTheNextWrite()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var proposal = await AddProposalAsync(_host, "zyxw");
        await AssertRefusedWithoutItsTokenAsync(session, proposal.Id, "approve");

        Guid entry;
        using (var response = await DecideAsync(session, proposal.Id, "approve", TagOf(proposal)))
        {
            var body = await JsonOfAsync(response, HttpStatusCode.OK);
            Assert.Equal(("approved", "zyxw", 1), (body.GetProperty("state").GetString(), body.GetProperty("term").GetString(), body.GetProperty("version").GetInt32()));
            Assert.Equal(JsonValueKind.String, body.GetProperty("decidedAt").ValueKind);
            var added = body.GetProperty("entry");
            Assert.Equal((FieldKinds.Description, FieldTermLists.Refuse, "zyxw"), (added.GetProperty("kind").GetString(), added.GetProperty("list").GetString(), added.GetProperty("term").GetString()));
            entry = added.GetProperty("id").GetGuid();
        }

        var stored = Assert.Single(await ReadAsync(_host, db => db.FieldCheckTerms.AsNoTracking().ToListAsync()));
        Assert.Equal((entry, FieldKinds.Description, FieldTermLists.Refuse, "zyxw"), (stored.Id, stored.Kind, stored.List, stored.Term));
        Assert.Equal((FieldTermProposal.Approved, "zyxw", 1u), await StoredAsync(proposal.Id));
        Assert.Equal(0, (await QueueAsync(session, string.Empty)).GetProperty("total").GetInt32());

        // The entry refuses from the next write on, in its own kind of field only.
        using (var refused = await PostJsonAsync(owner.Client, "/artifacts", WithDescription("a zyxw text")))
            await AssertInvalidAsync(refused, "errors", "Entities[0]: Description cannot contain \"zyxw\".");
        await CreateIdAsync(owner.Client, Body("a zyxw name"));

        var decision = Assert.Single(await AuditAsync(proposal.Id));
        Assert.Equal((AdminAuditActions.EntityEdit, "FieldTermProposal", TestCoreOwner.Email), (decision.Action, decision.EntityType, decision.ActorEmail));
        Assert.Equal("""{"kind":"description","list":"refuse","state":"pending","term":"zyxw"}""", SetupOf(decision.BeforeSnapshot).GetRawText());
        Assert.Equal("""{"kind":"description","list":"refuse","state":"approved","term":"zyxw"}""", SetupOf(decision.AfterSnapshot).GetRawText());
        Assert.Equal((0, 1), (VersionOf(decision.BeforeSnapshot), VersionOf(decision.AfterSnapshot)));
        var create = Assert.Single(await AuditAsync(entry));
        Assert.Equal((AdminAuditActions.EntityCreate, "FieldCheckTerm"), (create.Action, create.EntityType));
        Assert.Equal("""{"kind":"description","list":"refuse","term":"zyxw"}""", SetupOf(create.AfterSnapshot).GetRawText());
        Assert.NotNull(decision.CorrelationId);
        Assert.Equal(decision.CorrelationId, create.CorrelationId);

        // Decided: its old token is stale, and with its new one it is not decided again.
        foreach (var what in new[] { "approve", "reject" })
        {
            using (var stale = await DecideAsync(session, proposal.Id, what, TagOf(proposal)))
                await AssertSentenceAsync(stale, AdminEditCopy.Conflict);
            using (var again = await DecideAsync(session, proposal.Id, what, TagOf(await RowAsync(proposal.Id))))
                await AssertSentenceAsync(again, AdminFieldChecksCopy.AlreadyDecided);
        }

        Assert.Equal((FieldTermProposal.Approved, "zyxw", 1u), await StoredAsync(proposal.Id));
        Assert.Single(await AuditAsync(proposal.Id));
    }

    [Fact]
    public async Task T61_23_AReject_KeepsOnlyTheHash_InTheRow_TheAnswerAndTheAuditLog_AndAddsNoEntry()
    {
        var session = await AdminSessionAsync(_host);
        var proposal = await AddProposalAsync(_host, "zyxw");
        await AssertRefusedWithoutItsTokenAsync(session, proposal.Id, "reject");

        using (var response = await DecideAsync(session, proposal.Id, "reject", TagOf(proposal)))
        {
            var body = await JsonOfAsync(response, HttpStatusCode.OK);
            Assert.Equal(("rejected", null, 1), (body.GetProperty("state").GetString(), body.GetProperty("term").GetString(), body.GetProperty("version").GetInt32()));
            Assert.False(body.TryGetProperty("entry", out _));
            Assert.DoesNotContain("zyxw", body.GetRawText(), StringComparison.Ordinal);
        }

        var row = await RowAsync(proposal.Id);
        Assert.Equal((FieldTermProposal.Rejected, null, FieldTermProposal.HashOf("zyxw")), (row.State, row.Term, row.TermHash));
        Assert.Equal(0, await ReadAsync(_host, db => db.FieldCheckTerms.CountAsync()));
        Assert.Equal(0, (await QueueAsync(session, string.Empty)).GetProperty("total").GetInt32());

        var audit = Assert.Single(await AuditAsync(proposal.Id));
        Assert.Null(audit.CorrelationId);
        Assert.Equal("""{"kind":"description","list":"refuse","state":"pending"}""", SetupOf(audit.BeforeSnapshot).GetRawText());
        Assert.Equal("""{"kind":"description","list":"refuse","state":"rejected"}""", SetupOf(audit.AfterSnapshot).GetRawText());

        // Remembered by its hash: the same word cannot wait for the same kind again.
        await Assert.ThrowsAsync<DbUpdateException>(() => AddProposalAsync(_host, "ZYXW!"));
        await AddProposalAsync(_host, "zyxw", FieldKinds.Subject);
    }

    [Fact]
    public async Task T61_23_AnApprove_OfAWordThatIsAnEntryByNow_OrWithFullLists_Is409_AndTheWordStillWaits()
    {
        var session = await AdminSessionAsync(_host);
        var known = await AddProposalAsync(_host, "zyxw");
        await AddTermAsync(_host, FieldKinds.Description, FieldTermLists.Accept, "zyxw");

        using (var response = await DecideAsync(session, known.Id, "approve", TagOf(known)))
            await AssertSentenceAsync(response, AdminFieldChecksCopy.ProposalIsEntry);
        Assert.Equal((FieldTermProposal.Pending, "zyxw", 0u), await StoredAsync(known.Id));
        Assert.Equal(1, await ReadAsync(_host, db => db.FieldCheckTerms.CountAsync()));

        var late = await AddProposalAsync(_host, "yxwv");
        await ReadAsync(_host, db =>
        {
            for (var i = 1; i < FieldCheckTerm.MaxEntries; i++)
                db.FieldCheckTerms.Add(FieldCheckTerm.Create(FieldKinds.Every, FieldTermLists.Refuse, $"entry {i}", DateTimeOffset.UtcNow));
            return db.SaveChangesAsync();
        });
        using (var response = await DecideAsync(session, late.Id, "approve", TagOf(late)))
            await AssertSentenceAsync(response, AdminFieldChecksCopy.TooManyTerms);
        Assert.Equal((FieldTermProposal.Pending, "yxwv", 0u), await StoredAsync(late.Id));
        Assert.Empty(await AuditAsync(known.Id));
        Assert.Empty(await AuditAsync(late.Id));

        // A reject needs no room.
        using (var response = await DecideAsync(session, late.Id, "reject", TagOf(late)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [PostgresOnlyFact]
    public async Task T61_23_AnApproveAndARejectOfOneWord_AtOnce_OneWins_TheOther409()
    {
        var session = await AdminSessionAsync(_host);
        var proposal = await AddProposalAsync(_host, "zyxw");

        var replies = await Task.WhenAll(
            Task.Run(() => DecideAsync(session, proposal.Id, "approve", TagOf(proposal))),
            Task.Run(() => DecideAsync(session, proposal.Id, "reject", TagOf(proposal))));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], replies.Select(r => r.StatusCode).Order());
        var approved = replies[0].StatusCode == HttpStatusCode.OK;
        var (state, term, version) = await StoredAsync(proposal.Id);
        Assert.Equal((approved ? FieldTermProposal.Approved : FieldTermProposal.Rejected, approved ? "zyxw" : null, 1u), (state, term, version));
        Assert.Equal(approved ? 1 : 0, await ReadAsync(_host, db => db.FieldCheckTerms.CountAsync()));
        Assert.Single(await AuditAsync(proposal.Id));
    }

    // ---- harness ----

    // ---- The intake -------------------------------------------------------------------------------------

    private static FieldCheckResult Proposing(string word, string kind = FieldKinds.Description, string list = FieldTermLists.Refuse)
        => FieldCheckResult.Allowed with { Suggestions = [new FieldTermSuggestion(kind, list, word, FieldCheckAdapters.Model)] };

    private FieldTermIntake Intake => _host.Services.GetRequiredService<FieldTermIntake>();

    private Task<List<string>> WaitingAsync() => ReadAsync(_host, db => db.FieldTermProposals.AsNoTracking()
        .Where(p => p.State == FieldTermProposal.Pending).OrderBy(p => p.Kind).ThenBy(p => p.Term)
        .Select(p => p.Kind + " " + p.List + " " + p.Term + " " + p.Adapter).ToListAsync());

    [Fact]
    public async Task T61_23_AProposedWord_IsKeptOnceForItsKind_AndNotWhenItIsAnEntry_OrWasDecidedBefore()
    {
        await Intake.KeepAsync(FieldCheckResult.Allowed);
        Assert.Empty(await WaitingAsync());

        await Intake.KeepAsync(Proposing("cash app"));
        await Intake.KeepAsync(Proposing("cash app"));
        await Intake.KeepAsync(Proposing("cash app", list: FieldTermLists.Accept));
        await Intake.KeepAsync(Proposing("cash app", FieldKinds.Value));
        Assert.Equal(["description refuse cash app model", "value refuse cash app model"], await WaitingAsync());

        // An entry for the kind or for every kind, whichever list it is on.
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Accept, "gift card");
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "crypto only");
        await Intake.KeepAsync(Proposing("gift card", FieldKinds.Subject));
        await Intake.KeepAsync(Proposing("crypto only", FieldKinds.Subject));
        await Intake.KeepAsync(Proposing("gift card"));
        Assert.Equal(["description refuse cash app model", "description refuse gift card model", "value refuse cash app model"], await WaitingAsync());

        // Rejected, only its hash is left, and it does not come back; approved, it is an entry.
        var session = await AdminSessionAsync(_host);
        var rows = await ReadAsync(_host, db => db.FieldTermProposals.AsNoTracking().Where(p => p.Kind == FieldKinds.Description).ToListAsync());
        foreach (var row in rows)
        {
            using var decided = await DecideAsync(session, row.Id, row.Term == "cash app" ? "reject" : "approve", TagOf(row));
            Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        }

        await Intake.KeepAsync(Proposing("cash app"));
        await Intake.KeepAsync(Proposing("gift card"));
        Assert.Equal(["value refuse cash app model"], await WaitingAsync());
    }

    [Fact]
    public async Task T61_23_AtMost200WordsWait()
    {
        await ReadAsync(_host, db =>
        {
            db.FieldTermProposals.AddRange(Enumerable.Range(0, FieldTermProposal.MaxPending).Select(i => FieldTermProposal.Propose(
                FieldKinds.Value, FieldTermLists.Accept, $"word {i}", FieldCheckAdapters.Model, DateTimeOffset.UtcNow)));
            return db.SaveChangesAsync();
        });
        Assert.Equal(200, FieldTermProposal.MaxPending);
        await Intake.KeepAsync(Proposing("one more"));
        Assert.Equal(200, (await WaitingAsync()).Count);

        await ReadAsync(_host, async db =>
        {
            (await db.FieldTermProposals.FirstAsync()).Reject(DateTimeOffset.UtcNow);
            return await db.SaveChangesAsync();
        });
        await Intake.KeepAsync(Proposing("one more"));
        Assert.Contains("description refuse one more model", await WaitingAsync());
        await Intake.KeepAsync(Proposing("and another"));
        Assert.Equal(200, (await WaitingAsync()).Count);
    }

    [Fact]
    public async Task T61_23_TheSameWordAtTheSameMoment_WaitsOnce_AndNothingIsWarnedOf()
    {
        _host.LogCollector.Clear();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Intake.KeepAsync(Proposing("at once")))));
        Assert.Equal(["description refuse at once model"], await WaitingAsync());
        Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains("proposed word could not be stored", StringComparison.Ordinal));
    }

    /// <summary>A word that cannot be stored is dropped with a warning that names the kind of failure alone.</summary>
    [Fact]
    public async Task T61_23_AFailureOfTheIntake_IsNeverTheWrites()
    {
        var logs = new CollectingLoggerProvider();
        using var factory = LoggerFactory.Create(l => l.AddProvider(logs));
        var warnings = new FieldCheckWarnings(TimeProvider.System, factory.CreateLogger<FieldCheckWarnings>());
        var intake = new FieldTermIntake(new NoScopes(), warnings, TimeProvider.System);

        await intake.KeepAsync(Proposing("zyxwword"));

        var line = Assert.Single(logs.Lines);
        Assert.Contains("|Warning|[FieldCheck] A proposed word could not be stored (InvalidOperationException).", line, StringComparison.Ordinal);
        Assert.DoesNotContain("zyxwword", line, StringComparison.Ordinal);
    }

    private sealed class NoScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("zyxwword");
    }

    /// <summary>
    /// Through the engine's own route and the model's own adapter: the word waits after a stored write
    /// and after one refused for another reason, and none is kept from a text refused for a hidden
    /// contact detail. It acts on nothing, and no log line holds it.
    /// </summary>
    [Fact]
    public async Task T61_23_AWordTheModelProposes_WaitsAfterTheWrite_AndNoneFromATextWithHiddenContactDetails()
    {
        var services = new FakeServices { Proposes = sent => [new { key = sent.Texts.Keys.Single(), list = "refuse", word = "Zyxwword--Deal" }] };
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = ClientOf(copy, await RegisterAsync(_host, "owner"));
        _host.LogCollector.Clear();

        services.Says = _ => "contact-details";
        using (var refused = await PostJsonAsync(owner, "/artifacts", WithDescription("a zyxwword deal, ask me where")))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(await WaitingAsync());

        services.Says = _ => "wrong-kind";
        using (var refused = await PostJsonAsync(owner, "/artifacts", WithDescription("a zyxwword deal, only today")))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(["description refuse zyxwword deal model"], await WaitingAsync());

        await ReadAsync(_host, db => db.FieldTermProposals.ExecuteDeleteAsync());
        services.Says = _ => "fits";
        Assert.Equal("Active", (await CreateAsync(owner, WithDescription("a zyxwword deal, only today"))).GetProperty("status").GetString());
        Assert.Equal(["description refuse zyxwword deal model"], await WaitingAsync());
        // It waits, so the same words pass again.
        Assert.Equal("Active", (await CreateAsync(owner, WithDescription("a zyxwword deal, only today"))).GetProperty("status").GetString());
        Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains("zyxwword", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>No token 428, a token that is none 400, another word's 409, a word that is not there 404: nothing is written.</summary>
    private async Task AssertRefusedWithoutItsTokenAsync(Guid session, Guid id, string what)
    {
        var other = await AddProposalAsync(_host, "another", FieldKinds.Value);
        using (var missing = await DecideAsync(session, id, what, null))
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        using (var malformed = await DecideAsync(session, id, what, "not-a-token"))
            await AssertGenericAsync(malformed);
        using (var others = await DecideAsync(session, id, what, TagOf(other)))
            await AssertSentenceAsync(others, AdminEditCopy.Conflict);
        using (var none = await DecideAsync(session, Guid.NewGuid(), what, TagOf(other)))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal((FieldTermProposal.Pending, 0u), ((await RowAsync(id)).State, (await RowAsync(id)).Version));
        Assert.Empty(await AuditAsync(id));
        await ReadAsync(_host, db => db.FieldTermProposals.Where(p => p.Id == other.Id).ExecuteDeleteAsync());
    }

    private static string WithDescription(string description)
        => Body().Replace("\"description\": \"A listed item\"", $"\"description\": {JsonSerializer.Serialize(description)}", StringComparison.Ordinal);

    private static string TagOf(FieldTermProposal proposal) => AdminEditToken.ToHeader(AdminEditToken.For(proposal));

    private Task<HttpResponseMessage> DecideAsync(Guid session, Guid id, string what, string? ifMatch)
        => AdminSendAsync(_host, HttpMethod.Post, $"{AdminFieldChecksEndpoints.ProposalsPath}/{id:D}/{what}", session, ifMatch: ifMatch);

    private async Task<JsonElement> QueueAsync(Guid session, string query)
    {
        using var response = await AdminSendAsync(_host, HttpMethod.Get, AdminFieldChecksEndpoints.ProposalsPath + query, session);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private Task<FieldTermProposal> RowAsync(Guid id)
        => ReadAsync(_host, db => db.FieldTermProposals.AsNoTracking().SingleAsync(p => p.Id == id));

    private async Task<(string State, string? Term, uint Version)> StoredAsync(Guid id)
    {
        var row = await RowAsync(id);
        return (row.State, row.Term, row.Version);
    }

    private Task<List<AdminAuditEntry>> AuditAsync(Guid id)
        => ReadAsync(_host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == id).ToListAsync());
}
