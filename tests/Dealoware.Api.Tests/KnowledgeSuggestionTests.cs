using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Settings;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-14, T47-15 and the suggestion routes of T47-25 (E9.4, KNO-7, KNO-8, task document 2.7, 3.1 to
/// 3.4): what an assistant suggested, at its owner. The list and the read; an approval, which adds
/// the lines with 2.7's join and one revision, all or nothing; a rejection, which leaves the file; a
/// decision repeated, and the other one; an ended suggestion and one from a cancelled bot; a public
/// file's checks and the size, asked again at the approval; who decides, and how it is recorded.
/// The suggestions are stored as their domain makes them, not through the assistant's tool. Runs on
/// SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgeSuggestionTests : IClassFixture<KnowledgeHost>
{
    private const string NoLongerWaiting = "This suggestion is no longer waiting.";
    private const string FileTooLong = "Adding this suggestion would make the file longer than 16,000 characters. Shorten the file first.";
    private const string HiddenCharacters = "Public knowledge cannot contain hidden characters.";
    private const string BadStatus = "status must be waiting or all.";
    private const string BadCursor = "cursor is not valid.";

    private static readonly string[] Members =
    [
        "id", "subject", "audience", "lines", "status", "botId", "fromCancelledBot", "negotiationId",
        "createdAt", "decidedAt", "decidedVia", "decidedByBotId"
    ];

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly KnowledgeHost _host;

    public KnowledgeSuggestionTests(KnowledgeHost host)
    {
        _host = host;
    }

    /// <summary>An owner with an assistant, and what that assistant suggests for their files.</summary>
    private sealed record Owner(DoorwayParty Party, Guid Id)
    {
        public HttpClient Client => Party.Client;

        public Guid BotId => Party.BotId;

        public KnowledgeSuggestion ForOwn(string lines, string audience = Private, int minute = 0, Guid? negotiation = null)
            => For(KnowledgeSubjectKind.Participant, Id, lines, audience, minute, negotiation);

        public KnowledgeSuggestion ForBot(string lines, string audience = Private, int minute = 0)
            => For(KnowledgeSubjectKind.Bot, BotId, lines, audience, minute);

        public KnowledgeSuggestion ForListing(Guid listing, string lines, string audience = Private, int minute = 0)
            => For(KnowledgeSubjectKind.Listing, listing, lines, audience, minute);

        private KnowledgeSuggestion For(string kind, Guid subject, string lines, string audience, int minute, Guid? negotiation = null)
            => KnowledgeSuggestion.Waits(Id, kind, subject, audience, lines, BotId, negotiation, Start.AddMinutes(minute));
    }

    private async Task<Owner> OwnerAsync()
    {
        var party = await DoorwayTestSupport.PartyAsync(_host, "owner");
        return new Owner(party, await ParticipantIdAsync(_host, party.Sub));
    }

    private static Task<HttpResponseMessage> ApproveAsync(HttpClient client, Guid id) => client.PostAsync($"{SuggestionOf(id)}/approve", null);

    private static Task<HttpResponseMessage> RejectAsync(HttpClient client, Guid id) => client.PostAsync($"{SuggestionOf(id)}/reject", null);

    /// <summary>An approval that must be made: the suggestion and the file, as the answer holds them.</summary>
    private static async Task<(JsonElement Suggestion, JsonElement File)> ApproveOkAsync(HttpClient client, Guid id)
    {
        using var response = await ApproveAsync(client, id);
        var answer = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(["suggestion", "file"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        return (answer.GetProperty("suggestion"), answer.GetProperty("file"));
    }

    private static async Task<JsonElement> RejectOkAsync(HttpClient client, Guid id)
    {
        using var response = await RejectAsync(client, id);
        var answer = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(["suggestion"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        return answer.GetProperty("suggestion");
    }

    private static async Task AssertRefusedAsync(Task<HttpResponseMessage> decision, string reason)
    {
        using var response = await decision;
        await AssertErrorAsync(response, HttpStatusCode.Conflict, reason);
    }

    private static async Task<List<Guid>> IdsAsync(HttpClient client, string query = "")
        => (await ReadJsonAsync(client, Suggestions + query)).GetProperty("suggestions").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).ToList();

    private static string? StatusOf(JsonElement suggestion) => suggestion.GetProperty("status").GetString();

    /// <summary>Not decided, in the store and at its owner.</summary>
    private async Task AssertStillWaitsAsync(HttpClient client, Guid id)
    {
        var stored = await StoredSuggestionAsync(_host, id);
        Assert.Equal(
            (KnowledgeSuggestion.Waiting, (DateTimeOffset?)null, (string?)null, (Guid?)null, 0u),
            (stored.Status, stored.DecidedAt, stored.DecidedVia, stored.DecidedByBotId, stored.Version));
        Assert.Equal("waiting", StatusOf(await ReadJsonAsync(client, SuggestionOf(id))));
        Assert.Contains(id, await IdsAsync(client));
    }

    // ---- T47-14: the join (2.7) ------------------------------------------------------------------

    [Theory]
    [InlineData("", "Added.")]
    [InlineData("Before.", "Before.\nAdded.")]
    [InlineData("Before.\n", "Before.\nAdded.")]
    [InlineData("Before.\r\n", "Before.\r\nAdded.")]
    [InlineData("Before.\n\n", "Before.\n\nAdded.")]
    // A carriage return alone ends a line in Markdown (CommonMark 2.1), so none is added after it.
    [InlineData("Before.\r", "Before.\rAdded.")]
    // Markdown takes neither of these as the end of a line: the added line would run on.
    [InlineData("Before.\u2028", "Before.\u2028\nAdded.")]
    [InlineData("Before.\u0085", "Before.\u0085\nAdded.")]
    [InlineData(" ", " \nAdded.")]
    public void T47_14_TheJoin_PutsOneLineBreakBetween_OnlyWhereTheBodyDoesNotEndWithOne(string body, string joined)
        => Assert.Equal(joined, KnowledgeSuggestion.Join(body, "Added."));

    [Fact]
    public async Task T47_14_AnApproval_AfterABodyThatEndsWithACarriageReturnAlone_AddsNoBreak()
    {
        var owner = await OwnerAsync();
        await WriteOkAsync(owner.Client, $"{OwnFiles}/private", "Before.\r");
        var suggestion = await StoreAsync(_host, owner.ForOwn("Added."));
        var (_, file) = await ApproveOkAsync(owner.Client, suggestion.Id);
        Assert.Equal("Before.\rAdded.", file.GetProperty("body").GetString());
        Assert.Equal("Before.\rAdded.", Assert.Single(await StoredFilesAsync(_host, owner.Id)).Body);
    }

    // ---- T47-14: the list and the read ---------------------------------------------------------

    [Fact]
    public async Task T47_14_TheList_HoldsTheCallersOwn_NewestFirst_ThoseThatWaitOrAll_EachAsItReads()
    {
        var owner = await OwnerAsync();
        var other = await OwnerAsync();
        Assert.Equal("""{"privateAdditionsWait":true,"suggestions":[],"nextCursor":null}""", await TextAsync(owner.Client, Suggestions));

        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(other.Client, listing);
        var forOwn = owner.ForOwn("Prefers pick-up on weekdays.\nCollection from the workshop.", minute: 1, negotiation: negotiation);
        var forListing = owner.ForListing(listing, "The frame size is 54 cm.", Public, minute: 3);
        var forBot = owner.ForBot("Answers in the morning.", minute: 2);
        var approved = owner.ForOwn("To approve.", minute: 4);
        var rejected = owner.ForOwn("To reject.", minute: 5);
        var added = KnowledgeSuggestion.AddedAtOnce(
            owner.Id, KnowledgeSubjectKind.Participant, owner.Id, "Added at once.", owner.BotId, null, Start.AddMinutes(6));
        await StoreAsync(_host, forOwn, forListing, forBot, approved, rejected, added, other.ForOwn("Another person's.", minute: 7));
        await ApproveOkAsync(owner.Client, approved.Id);
        await RejectOkAsync(owner.Client, rejected.Id);

        var waiting = await TextAsync(owner.Client, Suggestions);
        Assert.Equal(waiting, await TextAsync(owner.Client, Suggestions + "?status=waiting"));
        Assert.Equal([forListing.Id, forBot.Id, forOwn.Id], await IdsAsync(owner.Client));
        var all = (await ReadJsonAsync(owner.Client, Suggestions + "?status=all")).GetProperty("suggestions").EnumerateArray().ToList();
        Assert.Equal(
            [(added.Id, "added"), (rejected.Id, "rejected"), (approved.Id, "approved"), (forListing.Id, "waiting"), (forBot.Id, "waiting"), (forOwn.Id, "waiting")],
            all.Select(s => (s.GetProperty("id").GetGuid(), StatusOf(s)!)).ToArray());
        Assert.DoesNotContain("Another person's.", await TextAsync(owner.Client, Suggestions + "?status=all"), StringComparison.Ordinal);

        // Each of the list is the one its own route reads, whatever its status.
        foreach (var item in all)
        {
            Assert.Equal(Members, item.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(item.GetRawText(), await TextAsync(owner.Client, SuggestionOf(item.GetProperty("id").GetGuid())));
        }

        var read = await ReadJsonAsync(owner.Client, SuggestionOf(forOwn.Id));
        Assert.Equal("""{"kind":"participant"}""", read.GetProperty("subject").GetRawText());
        Assert.Equal("private", read.GetProperty("audience").GetString());
        Assert.Equal(
            ["Prefers pick-up on weekdays.", "Collection from the workshop."], read.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!).ToArray());
        Assert.Equal((owner.BotId, negotiation), (read.GetProperty("botId").GetGuid(), read.GetProperty("negotiationId").GetGuid()));
        Assert.False(read.GetProperty("fromCancelledBot").GetBoolean());
        Assert.Equal(Start.AddMinutes(1), read.GetProperty("createdAt").GetDateTimeOffset());
        foreach (var undecided in new[] { "decidedAt", "decidedVia", "decidedByBotId" })
            Assert.Equal(JsonValueKind.Null, read.GetProperty(undecided).ValueKind);

        read = await ReadJsonAsync(owner.Client, SuggestionOf(forListing.Id));
        Assert.Equal(("listing", listing), (read.GetProperty("subject").GetProperty("kind").GetString(), read.GetProperty("subject").GetProperty("id").GetGuid()));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("negotiationId").ValueKind);
        read = await ReadJsonAsync(owner.Client, SuggestionOf(forBot.Id));
        Assert.Equal(("bot", owner.BotId), (read.GetProperty("subject").GetProperty("kind").GetString(), read.GetProperty("subject").GetProperty("id").GetGuid()));

        await Assert404Async(owner.Client, HttpMethod.Get, SuggestionOf(Guid.NewGuid()));
    }

    [Fact]
    public async Task T47_14_TheList_SaysWhetherPrivateAdditionsWait_AndTurningItOffDecidesNone()
    {
        var owner = await OwnerAsync();
        var suggestion = await StoreAsync(_host, owner.ForOwn("Prefers pick-up on weekdays."));
        try
        {
            await WaitingAcceptSupport.SetSwitchAsync(_host, AssistantSetting.PrivateAdditionsWaitKey, on: false);
            Assert.False((await ReadJsonAsync(owner.Client, Suggestions)).GetProperty("privateAdditionsWait").GetBoolean());
            await AssertStillWaitsAsync(owner.Client, suggestion.Id);
            AssertNeverWritten(await ReadJsonAsync(owner.Client, $"{OwnFiles}/private"));

            await WaitingAcceptSupport.SetSwitchAsync(_host, AssistantSetting.PrivateAdditionsWaitKey, on: true);
            Assert.True((await ReadJsonAsync(owner.Client, Suggestions)).GetProperty("privateAdditionsWait").GetBoolean());
        }
        finally
        {
            await _host.ReadAsync(db => db.EngineSettings.Where(s => s.Key == AssistantSetting.PrivateAdditionsWaitKey).ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task T47_14_TheList_Is50APage_AndItsCursorGoesOn_WithNoneTwiceOrMissing()
    {
        var owner = await OwnerAsync();
        // Two a minute, so a page ends between two of one time; every third is decided.
        var stored = Enumerable.Range(0, 151).Select(i => owner.ForOwn($"Line {i}.", minute: i / 2)).ToArray();
        await StoreAsync(_host, stored);
        var decided = stored.Where((_, i) => i % 3 == 0).Select(s => s.Id).ToList();
        await _host.ReadAsync(db => db.KnowledgeSuggestions.Where(s => decided.Contains(s.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, KnowledgeSuggestion.Rejected)));

        foreach (var (query, sizes, expected) in new[]
                 {
                     ("?status=waiting", new[] { 50, 50 }, stored.Where(s => !decided.Contains(s.Id)).ToList()),
                     ("?status=all", new[] { 50, 50, 50, 1 }, stored.ToList())
                 })
        {
            var pages = new List<List<JsonElement>>();
            string? cursor = null;
            do
            {
                var page = await ReadJsonAsync(owner.Client, Suggestions + query + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
                Assert.True(page.GetProperty("privateAdditionsWait").GetBoolean());
                pages.Add(page.GetProperty("suggestions").EnumerateArray().ToList());
                cursor = page.GetProperty("nextCursor").GetString();
            }
            while (cursor is not null);

            Assert.Equal(sizes, pages.Select(p => p.Count).ToArray());
            var shown = pages.SelectMany(p => p).ToList();
            Assert.Equal(expected.Select(s => s.Id).Order(), shown.Select(s => s.GetProperty("id").GetGuid()).Order());
            var times = shown.Select(s => s.GetProperty("createdAt").GetDateTimeOffset()).ToList();
            Assert.Equal(times.OrderDescending(), times);
        }
    }

    // ---- T47-14: the decisions -----------------------------------------------------------------

    [Theory]
    [InlineData(null, "The frame is 54 cm.\nCollection only.")]
    [InlineData("", "The frame is 54 cm.\nCollection only.")]
    [InlineData("We restore bicycles.", "We restore bicycles.\nThe frame is 54 cm.\nCollection only.")]
    [InlineData("We restore bicycles.\n", "We restore bicycles.\nThe frame is 54 cm.\nCollection only.")]
    [InlineData("We restore bicycles.\r\n", "We restore bicycles.\r\nThe frame is 54 cm.\nCollection only.")]
    [InlineData("We restore bicycles.\n ", "We restore bicycles.\n \nThe frame is 54 cm.\nCollection only.")]
    public async Task T47_14_AnApproval_AddsTheLinesWithTheJoin_AndOneRevision_ToTheNamedFileAlone(string? before, string after)
    {
        const string lines = "The frame is 54 cm.\nCollection only.";
        var owner = await OwnerAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        foreach (var audience in Audiences)
        {
            foreach (var (files, suggestion) in new[]
                     {
                         (OwnFiles, owner.ForOwn(lines, audience)), (BotFiles(owner.BotId), owner.ForBot(lines, audience)),
                         (ListingFiles(listing), owner.ForListing(listing, lines, audience))
                     })
            {
                var path = $"{files}/{audience}";
                if (before is not null)
                    await WriteOkAsync(owner.Client, path, before);
                await StoreAsync(_host, suggestion);
                var others = await FilesButAsync(owner.Id, suggestion);

                var (answer, file) = await ApproveOkAsync(owner.Client, suggestion.Id);

                var version = before is null ? 1u : 2u;
                Assert.Equal((after, version), (file.GetProperty("body").GetString(), file.GetProperty("version").GetUInt32()));
                Assert.Equal(file.GetRawText(), await TextAsync(owner.Client, path));
                Assert.Equal(Members, answer.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.Equal(("approved", "full"), (StatusOf(answer), answer.GetProperty("decidedVia").GetString()));
                Assert.Equal(answer.GetRawText(), await TextAsync(owner.Client, SuggestionOf(suggestion.Id)));

                // One revision more, the suggestion's, made at the decision.
                var history = (await ReadJsonAsync(owner.Client, path + "/history")).GetProperty("revisions");
                Assert.Equal((int)version, history.GetArrayLength());
                var revision = history[0];
                Assert.Equal((version, after), (revision.GetProperty("version").GetUInt32(), revision.GetProperty("body").GetString()));
                Assert.Equal(("suggestion", "full"), (revision.GetProperty("source").GetString(), revision.GetProperty("via").GetString()));
                Assert.Equal((owner.BotId, suggestion.Id), (revision.GetProperty("botId").GetGuid(), revision.GetProperty("suggestionId").GetGuid()));
                Assert.Equal(answer.GetProperty("decidedAt").GetDateTimeOffset(), revision.GetProperty("at").GetDateTimeOffset());
                Assert.Equal(answer.GetProperty("decidedAt").GetDateTimeOffset(), file.GetProperty("updatedAt").GetDateTimeOffset());

                Assert.Equal(others, await FilesButAsync(owner.Id, suggestion));
            }
        }

        Assert.Empty(await IdsAsync(owner.Client));
    }

    /// <summary>Every stored file of an owner but the one a suggestion is for.</summary>
    private async Task<List<(Guid, string, uint)>> FilesButAsync(Guid owner, KnowledgeSuggestion suggestion)
        => (await StoredFilesAsync(_host, owner))
            .Where(f => (f.SubjectKind, f.SubjectId, f.Audience) != (suggestion.SubjectKind, suggestion.SubjectId, suggestion.Audience))
            .Select(f => (f.Id, f.Body, f.Version))
            .Order()
            .ToList();

    [Fact]
    public async Task T47_14_ARejection_LeavesTheFile_AndTheHistory()
    {
        var owner = await OwnerAsync();
        await WriteOkAsync(owner.Client, $"{OwnFiles}/private", "Mine.");
        var (written, never) = (owner.ForOwn("Not this."), owner.ForOwn("Nor this.", Public));
        await StoreAsync(_host, written, never);
        var (file, history) = (await TextAsync(owner.Client, $"{OwnFiles}/private"), await TextAsync(owner.Client, $"{OwnFiles}/private/history"));

        foreach (var suggestion in new[] { written, never })
        {
            var answer = await RejectOkAsync(owner.Client, suggestion.Id);
            Assert.Equal(("rejected", "full"), (StatusOf(answer), answer.GetProperty("decidedVia").GetString()));
            Assert.Equal(answer.GetRawText(), await TextAsync(owner.Client, SuggestionOf(suggestion.Id)));
        }

        Assert.Equal((file, history), (await TextAsync(owner.Client, $"{OwnFiles}/private"), await TextAsync(owner.Client, $"{OwnFiles}/private/history")));
        AssertNeverWritten(await ReadJsonAsync(owner.Client, $"{OwnFiles}/public"));
        Assert.Empty(await IdsAsync(owner.Client));
    }

    [Fact]
    public async Task T47_14_ADecisionRepeated_Is200AndChangesNothing_TheOtherOneIs409()
    {
        var owner = await OwnerAsync();
        var file = $"{OwnFiles}/private";
        var (approved, rejected) = (owner.ForOwn("To approve."), owner.ForOwn("To reject."));
        var added = KnowledgeSuggestion.AddedAtOnce(owner.Id, KnowledgeSubjectKind.Participant, owner.Id, "Added at once.", owner.BotId, null, Start);
        await StoreAsync(_host, approved, rejected, added);
        var (first, _) = await ApproveOkAsync(owner.Client, approved.Id);
        var no = await RejectOkAsync(owner.Client, rejected.Id);
        var stored = new List<KnowledgeSuggestion>();
        foreach (var suggestion in new[] { approved, rejected, added })
            stored.Add(await StoredSuggestionAsync(_host, suggestion.Id));

        // The repeat answers the row as it was decided and the file as it is now.
        await WriteOkAsync(owner.Client, file, "Rewritten since.", version: 1);
        var (again, now) = await ApproveOkAsync(owner.Client, approved.Id);
        Assert.Equal((first.GetRawText(), await TextAsync(owner.Client, file)), (again.GetRawText(), now.GetRawText()));
        Assert.Equal(no.GetRawText(), (await RejectOkAsync(owner.Client, rejected.Id)).GetRawText());

        await AssertRefusedAsync(RejectAsync(owner.Client, approved.Id), NoLongerWaiting);
        await AssertRefusedAsync(ApproveAsync(owner.Client, rejected.Id), NoLongerWaiting);
        await AssertRefusedAsync(ApproveAsync(owner.Client, added.Id), NoLongerWaiting);
        await AssertRefusedAsync(RejectAsync(owner.Client, added.Id), NoLongerWaiting);

        var written = Assert.Single(await StoredFilesAsync(_host, owner.Id));
        Assert.Equal(("Rewritten since.", 2u), (written.Body, written.Version));
        foreach (var row in stored)
        {
            var after = await StoredSuggestionAsync(_host, row.Id);
            Assert.Equal((row.Status, row.DecidedAt, row.DecidedVia, row.DecidedByBotId, row.Version), (after.Status, after.DecidedAt, after.DecidedVia, after.DecidedByBotId, after.Version));
        }
    }

    [Fact]
    public async Task T47_14_AnEndedSuggestion_ReadsEnded_IsNotApproved_AndCanBeRejected()
    {
        var owner = await OwnerAsync();
        var removed = await ListingTestHarness.CreateIdAsync(owner.Client);
        var kept = await ListingTestHarness.CreateIdAsync(owner.Client);
        var ended = new[] { owner.ForListing(removed, "Gone soon.", Public, 1), owner.ForListing(removed, "Gone too.", minute: 2), owner.ForBot("The bot's.", minute: 3) };
        var waits = owner.ForListing(kept, "Still there.", minute: 4);
        var before = owner.ForListing(removed, "Approved in time.", minute: 5);
        await StoreAsync(_host, [.. ended, waits, before]);
        await ApproveOkAsync(owner.Client, before.Id);
        await ListingTestHarness.RemoveOkAsync(owner.Client, removed);
        await CancelBotAsync(_host, owner.BotId);
        var files = (await StoredFilesAsync(_host, owner.Id)).Select(f => (f.Id, f.Version)).ToList();

        Assert.Equal([waits.Id], await IdsAsync(owner.Client));
        Assert.Equal(["approved", "waiting", "ended", "ended", "ended"],
            (await ReadJsonAsync(owner.Client, Suggestions + "?status=all")).GetProperty("suggestions").EnumerateArray().Select(s => StatusOf(s)!).ToArray());
        foreach (var suggestion in ended)
        {
            Assert.Equal("ended", StatusOf(await ReadJsonAsync(owner.Client, SuggestionOf(suggestion.Id))));
            await AssertRefusedAsync(ApproveAsync(owner.Client, suggestion.Id), NoLongerWaiting);
            // The end is read, never written.
            Assert.Equal(KnowledgeSuggestion.Waiting, (await StoredSuggestionAsync(_host, suggestion.Id)).Status);

            Assert.Equal("rejected", StatusOf(await RejectOkAsync(owner.Client, suggestion.Id)));
            Assert.Equal(KnowledgeSuggestion.Rejected, (await StoredSuggestionAsync(_host, suggestion.Id)).Status);
            await AssertRefusedAsync(ApproveAsync(owner.Client, suggestion.Id), NoLongerWaiting);
        }

        // A repeated approval still answers its row; the file is no longer its owner's to read.
        var (again, file) = await ApproveOkAsync(owner.Client, before.Id);
        Assert.Equal(("approved", JsonValueKind.Null), (StatusOf(again), file.ValueKind));
        Assert.Equal(files, (await StoredFilesAsync(_host, owner.Id)).Select(f => (f.Id, f.Version)).ToList());
    }

    [Fact]
    public async Task T47_14_ASuggestionOfACancelledBot_ForItsOwnersFileOrListing_WaitsOn_AndIsMarked()
    {
        var owner = await OwnerAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var helper = await PlatformTestSupport.CreateBotAsync(_host, owner.Party.Sub, "assistant");
        var suggestions = new[]
        {
            KnowledgeSuggestion.Waits(owner.Id, KnowledgeSubjectKind.Participant, owner.Id, Private, "Prefers mornings.", helper.BotId, null, Start),
            KnowledgeSuggestion.Waits(owner.Id, KnowledgeSubjectKind.Listing, listing, Public, "The frame is 54 cm.", helper.BotId, null, Start.AddMinutes(1)),
            // Another bot's file outlives the bot that suggested.
            KnowledgeSuggestion.Waits(owner.Id, KnowledgeSubjectKind.Bot, owner.BotId, Private, "Answers at noon.", helper.BotId, null, Start.AddMinutes(2))
        };
        await StoreAsync(_host, suggestions);
        await CancelBotAsync(_host, helper.BotId);

        Assert.Equal(suggestions.Reverse().Select(s => s.Id), await IdsAsync(owner.Client));
        foreach (var suggestion in suggestions)
        {
            var read = await ReadJsonAsync(owner.Client, SuggestionOf(suggestion.Id));
            Assert.Equal(("waiting", true), (StatusOf(read), read.GetProperty("fromCancelledBot").GetBoolean()));
            var (approved, file) = await ApproveOkAsync(owner.Client, suggestion.Id);
            Assert.True(approved.GetProperty("fromCancelledBot").GetBoolean());
            Assert.Equal(suggestion.Lines, file.GetProperty("body").GetString());
        }
    }

    // ---- T47-14: the checks at the approval ------------------------------------------------------

    [Fact]
    public async Task T47_14_APublicFile_IsCheckedAgainAsItWouldBe_409WithTheReason_AndTheSuggestionWaits()
    {
        var asked = new System.Collections.Concurrent.ConcurrentQueue<(string Text, bool InTransaction)>();
        await using var host = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IPublicKnowledgeCheck>(scope => new KnowledgePublicCheckTests.Refusing(
                scope.GetRequiredService<Dealoware.Infrastructure.Persistence.DealowareDbContext>(), asked))));
        var owner = await OwnerAsync();
        using var client = ListingTestHarness.ClientOf(host, owner.Party.Person);
        var file = $"{OwnFiles}/public";

        // Neither text holds what a browser reads as a comment; the file with the lines added, one block of HTML, would.
        await WriteOkAsync(client, file, "<p>We restore old bicycles.");
        var weight = await StoreAsync(_host, owner.ForOwn("Weight <! 5 kg", Public));
        asked.Clear();
        await AssertRefusedAsync(ApproveAsync(client, weight.Id), HiddenCharacters);
        Assert.Empty(asked);
        await AssertStillWaitsAsync(client, weight.Id);

        // A registered check: asked with the whole new body, with no transaction open; its reason is the answer and no log's.
        var fireworks = await StoreAsync(_host, owner.ForOwn("We also sell fireworks.", Public));
        _host.LogCollector.Clear();
        const string joined = "<p>We restore old bicycles.\nWe also sell fireworks.";
        await AssertRefusedAsync(ApproveAsync(client, fireworks.Id), $"Not allowed: \"{joined}\"");
        Assert.Equal([(joined, false)], asked);
        await AssertStillWaitsAsync(client, fireworks.Id);
        var lines = _host.LogCollector.Lines;
        Assert.DoesNotContain(lines, line => line.Contains("fireworks", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, line => line.StartsWith(KnowledgeEndpoints.LogCategory + "|", StringComparison.Ordinal)
                                       && line.Contains("a registered check of public text", StringComparison.Ordinal));
        Assert.Equal(1u, Assert.Single(await StoredFilesAsync(_host, owner.Id)).Version);

        // Its owner rewrites the file, and approves what may stand there now. A private file is not asked.
        asked.Clear();
        await WriteOkAsync(client, file, "We restore old bicycles.", version: 1);
        var (_, written) = await ApproveOkAsync(client, weight.Id);
        Assert.Equal("We restore old bicycles.\nWeight <! 5 kg", written.GetProperty("body").GetString());
        asked.Clear();
        var own = await StoreAsync(_host, owner.ForOwn("We also sell fireworks. 07700\n900123"));
        await ApproveOkAsync(client, own.Id);
        Assert.Empty(asked);
    }

    /// <summary>
    /// T23-80: a public file with contact details takes an approved suggestion and keeps them, also
    /// where the lines added make a number whole. What the assistant itself sent still loses its own
    /// contact details before it waits (T47-10, T47-13).
    /// </summary>
    [Fact]
    public async Task T23_80_AtTheApproval_ThePersonsOwnContactDetailsStay_AndTheAssistantsNeverWaited()
    {
        var owner = await OwnerAsync();
        const string file = $"{OwnFiles}/public", own = "Write to anna@example.com, call 202-555-0143 or see www.example.org. 07700";
        await WriteOkAsync(owner.Client, file, own);

        var number = await StoreAsync(_host, owner.ForOwn("900123 is the frame's own number.", Public));
        var (_, joined) = await ApproveOkAsync(owner.Client, number.Id);
        const string both = own + "\n900123 is the frame's own number.";
        Assert.Equal(both, joined.GetProperty("body").GetString());

        var sent = await DoorwayKnowledgeSupport.WaitsAsync(DoorwayKnowledgeSupport.SuggestAsync(
            owner.Party.Assistant, KnowledgeSubjectKind.Participant, Public, "Collection on weekdays.\nWrite to bert@example.net\nor call 202-555-0177"));
        var (suggestion, approved) = await ApproveOkAsync(owner.Client, sent.Id);
        var body = approved.GetProperty("body").GetString()!;
        Assert.StartsWith(both + "\nCollection on weekdays.", body, StringComparison.Ordinal);
        foreach (var text in new[] { suggestion.GetProperty("lines").GetRawText(), body })
        {
            Assert.DoesNotContain("bert", text, StringComparison.Ordinal);
            Assert.DoesNotContain("example.net", text, StringComparison.Ordinal);
            Assert.DoesNotContain("0177", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(Public)]
    [InlineData(Private)]
    public async Task T47_14_AFileWithNoRoom_Is409_TheBreakCounted_AndTheSuggestionWaitsUntilThereIs(string audience)
    {
        var owner = await OwnerAsync();
        var file = $"{OwnFiles}/{audience}";
        const string lines = "Steel tube";
        // With the break, one character past the limit.
        var body = string.Concat(Enumerable.Repeat("The frame is made of steel. ", 600))[..(KnowledgeText.MaxLength - lines.Length)];
        await WriteOkAsync(owner.Client, file, body);
        var suggestion = await StoreAsync(_host, owner.ForOwn(lines, audience));

        await AssertRefusedAsync(ApproveAsync(owner.Client, suggestion.Id), FileTooLong);
        await AssertStillWaitsAsync(owner.Client, suggestion.Id);
        var stored = Assert.Single(await StoredFilesAsync(_host, owner.Id));
        Assert.Equal((body, 1u), (stored.Body, stored.Version));
        Assert.Single(await StoredHistoryAsync(_host, stored.Id));

        // One character shorter it fits exactly.
        await WriteOkAsync(owner.Client, file, body[..^1], version: 1);
        var (_, full) = await ApproveOkAsync(owner.Client, suggestion.Id);
        Assert.Equal((KnowledgeText.MaxLength, body[..^1] + "\n" + lines), (full.GetProperty("size").GetInt32(), full.GetProperty("body").GetString()));
    }

    // ---- T47-14: what happens while an approval is on its way (the races are T47-21's) -------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task T47_14_AFileRewrittenDuringTheApproval_Is409_AndTheSuggestionWaits(int version)
    {
        var owner = await OwnerAsync();
        var file = $"{OwnFiles}/private";
        if (version > 0)
            await WriteOkAsync(owner.Client, file, "Before.");
        var suggestion = await StoreAsync(_host, owner.ForOwn("From the assistant."));
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(
            _host, NegotiationDealHelper.PostEndingWith("/approve"),
            beforeWrite: () => WriteOkAsync(owner.Client, file, "By the owner's hand.", (uint)version));
        using var client = ListingTestHarness.ClientOf(host, owner.Party.Person);

        await AssertRefusedAsync(ApproveAsync(client, suggestion.Id), EngineWriteConflictMiddleware.Message);
        await AssertStillWaitsAsync(client, suggestion.Id);
        Assert.Equal("By the owner's hand.", (await ReadJsonAsync(client, file)).GetProperty("body").GetString());

        // Approved again, it is added to the file as it is now.
        var (_, written) = await ApproveOkAsync(client, suggestion.Id);
        Assert.Equal("By the owner's hand.\nFrom the assistant.", written.GetProperty("body").GetString());
    }

    [Fact]
    public async Task T47_14_ASuggestionDecidedOrEndedDuringAnApproval_IsNotAddedTwice_NorAfterARejection()
    {
        var owner = await OwnerAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var (rejected, approved) = (owner.ForOwn("Rejected meanwhile."), owner.ForOwn("Approved meanwhile."));
        var ended = owner.ForListing(listing, "Removed meanwhile.");
        await StoreAsync(_host, rejected, approved, ended);
        async Task<HttpResponseMessage> ApproveAfterAsync(Guid id, Func<Task> first)
        {
            await using var host = NegotiationDealHelper.WithEngineWriteHooks(_host, NegotiationDealHelper.PostEndingWith("/approve"), beforeWrite: first);
            using var client = ListingTestHarness.ClientOf(host, owner.Party.Person);
            return await ApproveAsync(client, id);
        }

        await AssertRefusedAsync(ApproveAfterAsync(rejected.Id, () => RejectOkAsync(owner.Client, rejected.Id)), NoLongerWaiting);
        await AssertRefusedAsync(ApproveAfterAsync(ended.Id, () => ListingTestHarness.RemoveOkAsync(owner.Client, listing)), NoLongerWaiting);
        Assert.Empty(await StoredFilesAsync(_host, owner.Id));

        // Approved twice at one moment: the second is the first's repeat.
        using (var second = await ApproveAfterAsync(approved.Id, () => ApproveOkAsync(owner.Client, approved.Id)))
        {
            var answer = await JsonOfAsync(second, HttpStatusCode.OK);
            Assert.Equal(await TextAsync(owner.Client, SuggestionOf(approved.Id)), answer.GetProperty("suggestion").GetRawText());
            Assert.Equal(await TextAsync(owner.Client, $"{OwnFiles}/private"), answer.GetProperty("file").GetRawText());
        }

        var file = Assert.Single(await StoredFilesAsync(_host, owner.Id));
        Assert.Equal(("Approved meanwhile.", 1u), (file.Body, file.Version));
        Assert.Single(await StoredHistoryAsync(_host, file.Id));
    }

    [Fact]
    public async Task T47_14_TheLogs_SayWhatWasDecided_AndHoldNoLineAndNoBody()
    {
        var owner = await OwnerAsync();
        var marker = "Marker" + TestIds.Letters(10);
        await WriteOkAsync(owner.Client, $"{OwnFiles}/private", $"{marker} body");
        var (approved, rejected) = (owner.ForOwn($"{marker} approved"), owner.ForOwn($"{marker} rejected"));
        await StoreAsync(_host, approved, rejected);
        _host.LogCollector.Clear();

        await ApproveOkAsync(owner.Client, approved.Id);
        await RejectOkAsync(owner.Client, rejected.Id);
        await AssertRefusedAsync(ApproveAsync(owner.Client, rejected.Id), NoLongerWaiting);

        var lines = _host.LogCollector.Lines;
        Assert.DoesNotContain(lines, line => line.Contains(marker, StringComparison.Ordinal));
        var size = $"{marker} body\n{marker} approved".Length;
        foreach (var said in new[]
                 {
                     $"Knowledge suggestion approved: participant private, version 2, {size} characters, by full",
                     "Knowledge suggestion rejected: participant private, by full",
                     $"Knowledge suggestion's decision refused: participant private, by full: {NoLongerWaiting}"
                 })
            Assert.Single(lines, line => line.StartsWith(KnowledgeEndpoints.LogCategory + "|", StringComparison.Ordinal) && line.Contains(said, StringComparison.Ordinal));
    }

    // ---- T47-15: who decides -------------------------------------------------------------------

    private sealed record Caller(string Via, Guid? Bot, Func<HttpMethod, string, Task<HttpResponseMessage>> SendAsync);

    private static Caller By(string via, HttpClient client, Guid? bot = null)
        => new(via, bot, (method, path) => StrategyTestSupport.SendAsync(client, method, path));

    [Fact]
    public async Task T47_15_AFullBotKey_ItsToken_AndThePass_Decide_AndTheDecisionSaysWhich_NeverTheAssistantKey()
    {
        var owner = await OwnerAsync();
        var full = await _host.ReadAsync(db => db.Bots.Where(b => b.ParticipantId == owner.Id && b.Id != owner.BotId).Select(b => b.Id).SingleAsync());
        using var bearer = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, owner.Party.Person.ApiKey));
        var pass = await PlatformTestSupport.IssuePassAsync(_host, owner.Party.Sub, PlatformTestSupport.NewSession());
        await AssertDecidesAsync(_host, owner.Id, owner.BotId,
        [
            By("full", owner.Client, full),
            By("full", bearer, full),
            new Caller("pass", null, (method, path) => PlatformTestSupport.WithPassAsync(_host, pass, method, path))
        ]);

        using var assistantBearer = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, owner.Party.AssistantKey));
        await AssertGatedAsync(_host, owner.Id, owner.BotId, [owner.Party.Assistant, assistantBearer]);
    }

    // With a participant key: an engine with no Platform identity.
    [Fact]
    public async Task T47_15_AParticipantKey_AndItsToken_Decide_NeverAnAssistantKey()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var assistantKey = await PlatformTestSupport.StoredBotKeyAsync(host, owner.Sub, "assistant");
        var bot = await host.ReadAsync(db => db.Bots.Where(b => b.ParticipantId == owner.Id).Select(b => b.Id).SingleAsync());
        using var bearer = SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, owner.ApiKey));
        await AssertDecidesAsync(host, owner.Id, bot, [By("participant", owner.Client), By("participant", bearer)]);

        using var assistant = PlatformTestSupport.KeyClient(host, assistantKey);
        await AssertGatedAsync(host, owner.Id, bot, [assistant]);
    }

    /// <summary>Each caller reads one suggestion, approves it and rejects another, and the row and the revision say how.</summary>
    private static async Task AssertDecidesAsync(PlatformTestHost host, Guid owner, Guid bot, IReadOnlyList<Caller> callers)
    {
        foreach (var caller in callers)
        {
            var yes = KnowledgeSuggestion.Waits(owner, KnowledgeSubjectKind.Participant, owner, Private, "Yes.", bot, null, Start);
            var no = KnowledgeSuggestion.Waits(owner, KnowledgeSubjectKind.Participant, owner, Private, "No.", bot, null, Start);
            await StoreAsync(host, yes, no);
            using (var list = await caller.SendAsync(HttpMethod.Get, Suggestions))
                Assert.Equal(2, (await JsonOfAsync(list, HttpStatusCode.OK)).GetProperty("suggestions").GetArrayLength());
            using (var read = await caller.SendAsync(HttpMethod.Get, SuggestionOf(yes.Id)))
                Assert.Equal("waiting", StatusOf(await JsonOfAsync(read, HttpStatusCode.OK)));

            foreach (var (suggestion, decision, status) in new[] { (yes, "approve", "approved"), (no, "reject", "rejected") })
            {
                using var decided = await caller.SendAsync(HttpMethod.Post, $"{SuggestionOf(suggestion.Id)}/{decision}");
                var answer = (await JsonOfAsync(decided, HttpStatusCode.OK)).GetProperty("suggestion");
                Assert.Equal((status, caller.Via), (StatusOf(answer), answer.GetProperty("decidedVia").GetString()));
                Assert.Equal(caller.Bot, answer.GetProperty("decidedByBotId") is { ValueKind: JsonValueKind.String } by ? by.GetGuid() : null);
                var stored = await StoredSuggestionAsync(host, suggestion.Id);
                Assert.Equal((status, caller.Via, caller.Bot), (stored.Status, stored.DecidedVia, stored.DecidedByBotId));
                Assert.Equal(answer.GetProperty("decidedAt").GetDateTimeOffset(), stored.DecidedAt);
            }

            var file = Assert.Single(await StoredFilesAsync(host, owner));
            var revision = (await StoredHistoryAsync(host, file.Id))[^1];
            Assert.Equal((KnowledgeRevision.SourceSuggestion, caller.Via, bot, yes.Id), (revision.Source, revision.Via, revision.BotId, revision.SuggestionId));
        }
    }

    /// <summary>The four routes with an assistant key: the gate's 403, and the suggestion waits on.</summary>
    private static async Task AssertGatedAsync(PlatformTestHost host, Guid owner, Guid bot, IReadOnlyList<HttpClient> assistants)
    {
        var suggestion = await StoreAsync(
            host, KnowledgeSuggestion.Waits(owner, KnowledgeSubjectKind.Participant, owner, Private, "My own idea.", bot, null, Start));
        foreach (var assistant in assistants)
        {
            foreach (var (method, path) in Routes(suggestion.Id).Prepend((HttpMethod.Get, Suggestions)))
            {
                using var refused = await StrategyTestSupport.SendAsync(assistant, method, path);
                await AssertErrorAsync(refused, HttpStatusCode.Forbidden, "An assistant key works only at the assistant doorway.");
            }
        }

        Assert.Equal(KnowledgeSuggestion.Waiting, (await StoredSuggestionAsync(host, suggestion.Id)).Status);
    }

    /// <summary>The three routes of one suggestion.</summary>
    private static (HttpMethod Method, string Path)[] Routes(Guid id)
        => [(HttpMethod.Get, SuggestionOf(id)), (HttpMethod.Post, $"{SuggestionOf(id)}/approve"), (HttpMethod.Post, $"{SuggestionOf(id)}/reject")];

    [Fact]
    public async Task T47_15_AnotherParticipantsSuggestion_IsAnUnknownOne_AndNoSignInIs401()
    {
        var owner = await OwnerAsync();
        var buyer = await OwnerAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var waits = owner.ForOwn("Will take less.", negotiation: negotiation);
        var approved = owner.ForListing(listing, "The frame is 54 cm.", Public);
        await StoreAsync(_host, waits, approved);
        await ApproveOkAsync(owner.Client, approved.Id);

        // The other party of the negotiation it names is anybody else.
        foreach (var id in new[] { waits.Id, approved.Id, Guid.NewGuid() })
        {
            foreach (var (method, path) in Routes(id))
                await Assert404Async(buyer.Client, method, path);
        }

        Assert.Empty(await IdsAsync(buyer.Client, "?status=all"));

        using var nobody = _host.ClientFrom();
        foreach (var (method, path) in Routes(waits.Id).Prepend((HttpMethod.Get, Suggestions)))
        {
            using var unsigned = await StrategyTestSupport.SendAsync(nobody, method, path);
            Assert.True(unsigned.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path}: {(int)unsigned.StatusCode}");
            using var alone = await PlatformTestSupport.SignedAsync(_host, method, path);
            Assert.True(alone.StatusCode == HttpStatusCode.Unauthorized, $"the Platform alone, {method} {path}: {(int)alone.StatusCode}");
        }

        await AssertStillWaitsAsync(owner.Client, waits.Id);
    }

    // ---- T47-25 --------------------------------------------------------------------------------

    [Fact]
    public async Task T47_25_AStatusOrACursorTheRouteDoesNotKnow_Is400WithItsText()
    {
        var owner = await OwnerAsync();
        for (var i = 0; i < 51; i++)
            await StoreAsync(_host, owner.ForOwn($"Line {i}.", minute: i));
        var cursor = (await ReadJsonAsync(owner.Client, Suggestions)).GetProperty("nextCursor").GetString()!;

        foreach (var (query, faults) in new (string, string[])[]
                 {
                     ("?status=ended", [BadStatus]),
                     ("?status=Waiting", [BadStatus]),
                     ("?status=", [BadStatus]),
                     ("?status=%00", [BadStatus]),
                     ("?status=waiting%00", [BadStatus]),
                     ("?status=waiting&status=all", [BadStatus]),
                     ("?status=" + new string('a', 4_000), [BadStatus]),
                     ("?cursor=%00", [BadCursor]),
                     ("?cursor=1", [BadCursor]),
                     ("?cursor=" + new string('a', 4_000), [BadCursor]),
                     ($"?cursor={cursor}{cursor}", [BadCursor]),
                     ($"?cursor={cursor[..^1]}", [BadCursor]),
                     // The files' list writes other cursors.
                     ("?cursor=" + Convert.ToBase64String(Encoding.ASCII.GetBytes($"1:f:{Start.UtcTicks}:{Guid.NewGuid():N}")).TrimEnd('='), [BadCursor]),
                     ("?status=ended&cursor=%00", [BadStatus, BadCursor])
                 })
        {
            using var refused = await owner.Client.GetAsync(Suggestions + query);
            Assert.Equal(faults, await FaultsOfAsync(refused));
        }

        Assert.Single(await IdsAsync(owner.Client, "?cursor=" + cursor));
        Assert.Single(await IdsAsync(owner.Client, "?status=all&cursor=" + cursor));
    }

    [Fact]
    public async Task T47_25_AnIdThatIsNone_Is404_AndADecisionReadsNoBody_WhateverIsSent()
    {
        var owner = await OwnerAsync();
        // U+0000 in a path is the server's own to refuse: no request with one reaches a route.
        foreach (var id in new[] { "1", "not-an-id", "%EF%BF%BE", Guid.Empty.ToString(), $"{Guid.NewGuid()}{Guid.NewGuid()}" })
        {
            foreach (var (method, path) in new[] { (HttpMethod.Get, ""), (HttpMethod.Post, "/approve"), (HttpMethod.Post, "/reject") })
                await Assert404Async(owner.Client, method, $"{Suggestions}/{id}{path}");
        }

        string[] bodies = ["", "{", "null", "[]", "\"\\uD800\"", "{\"body\":\"\\u0000\"}", "\0", """{"status":"rejected","lines":["Mine."]}"""];
        foreach (var body in bodies)
        {
            foreach (var (decision, status) in new[] { ("approve", "approved"), ("reject", "rejected") })
            {
                var suggestion = await StoreAsync(_host, owner.ForOwn("As it stands."));
                using var decided = await owner.Client.PostAsync(
                    $"{SuggestionOf(suggestion.Id)}/{decision}", new StringContent(body, Encoding.UTF8, "application/json"));
                Assert.Equal(status, StatusOf((await JsonOfAsync(decided, HttpStatusCode.OK)).GetProperty("suggestion")));
            }
        }

        Assert.Equal(
            string.Join('\n', bodies.Select(_ => "As it stands.")),
            Assert.Single(await StoredFilesAsync(_host, owner.Id)).Body);
    }
}
