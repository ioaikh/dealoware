using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-01, T47-02, T47-04 and the owner routes' part of T47-25 (E9.1, E9.3, KNO-5, task document
/// 2.2, 2.4, 3.1 to 3.4): the owner reads, rewrites and lists the public and the private file of
/// their participant, of each bot and of each listing. A file never written is empty at version 0;
/// each write moves the version by one; a write from another version is 409 and changes nothing;
/// the body is stored as sent; a malformed call is 400 with its text and never 500. Runs on SQLite
/// and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgeFileTests : IClassFixture<KnowledgeHost>
{
    private readonly KnowledgeHost _host;

    public KnowledgeFileTests(KnowledgeHost host)
    {
        _host = host;
    }

    private Task<DoorwayParty> OwnerAsync() => DoorwayTestSupport.PartyAsync(_host, "owner");

    // ---- T47-01 -------------------------------------------------------------------------------

    [Fact]
    public async Task T47_01_AParticipant_ABot_AndAListing_EachHaveAPublicAndAPrivateFile_EmptyUntilWritten()
    {
        var owner = await OwnerAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var id = await ParticipantIdAsync(_host, owner.Sub);
        var texts = new List<string>();
        foreach (var (files, kind, subject) in new[]
                 {
                     (OwnFiles, "participant", (Guid?)null), (BotFiles(owner.BotId), "bot", owner.BotId), (ListingFiles(listing), "listing", listing)
                 })
        {
            foreach (var audience in Audiences)
            {
                var path = $"{files}/{audience}";
                var empty = await ReadJsonAsync(owner.Client, path);
                AssertShape(empty, kind, subject, audience);
                AssertNeverWritten(empty);

                var first = await WriteOkAsync(owner.Client, path, $"The {audience} file of the {kind}.");
                AssertShape(first, kind, subject, audience);
                Assert.Equal(first.GetRawText(), await TextAsync(owner.Client, path));

                var text = $"The {audience} file of the {kind}, changed.";
                var second = await WriteOkAsync(owner.Client, path, text, version: 1);
                AssertShape(second, kind, subject, audience);
                Assert.Equal(text.Length, second.GetProperty("size").GetInt32());
                Assert.True(second.GetProperty("updatedAt").GetDateTimeOffset() >= first.GetProperty("updatedAt").GetDateTimeOffset());
                Assert.Equal(second.GetRawText(), await TextAsync(owner.Client, path));
                texts.Add(text);
            }
        }

        // One row for each, each with its own text and its owner's ID.
        var stored = await StoredFilesAsync(_host, id);
        Assert.Equal(texts.Order(StringComparer.Ordinal), stored.Select(f => f.Body).Order(StringComparer.Ordinal));
        Assert.All(stored, f => Assert.Equal(2u, f.Version));
        Assert.Equal(
            new[] { ("bot", owner.BotId), ("listing", listing), ("participant", id) },
            stored.Select(f => (f.SubjectKind, f.SubjectId)).Distinct().OrderBy(s => s.SubjectKind, StringComparer.Ordinal));
    }

    private static void AssertShape(JsonElement file, string kind, Guid? id, string audience)
    {
        Assert.Equal(["subject", "audience", "body", "version", "size", "limit", "updatedAt"], file.EnumerateObject().Select(p => p.Name).ToArray());
        AssertSubject(file, kind, id);
        Assert.Equal((audience, 16_000), (file.GetProperty("audience").GetString(), file.GetProperty("limit").GetInt32()));
    }

    private static void AssertSubject(JsonElement file, string kind, Guid? id)
    {
        var subject = file.GetProperty("subject");
        Assert.Equal(kind, subject.GetProperty("kind").GetString());
        Assert.Equal(id is null ? ["kind"] : ["kind", "id"], subject.EnumerateObject().Select(p => p.Name).ToArray());
        if (id is not null)
            Assert.Equal(id, subject.GetProperty("id").GetGuid());
    }

    // PRD ACC-13: a bot's files belong to the bot, not to its key.
    [Fact]
    public async Task T47_01_ABotsFiles_StayAfterItsKeyIsReplaced_AndAfterItIsCancelled_ItsOwnersToReadAndRewrite()
    {
        var owner = await OwnerAsync();
        var path = $"{BotFiles(owner.BotId)}/private";
        await WriteOkAsync(owner.Client, path, "Answers on weekdays.");
        var before = await TextAsync(owner.Client, path);

        using (var replaced = await PlatformTestSupport.SignedAsync(_host, HttpMethod.Post, $"/platform/bots/{owner.BotId}/key"))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(before, await TextAsync(owner.Client, path));

        await CancelBotAsync(_host, owner.BotId);
        Assert.Equal(before, await TextAsync(owner.Client, path));
        await WriteOkAsync(owner.Client, path, "No longer answers.", version: 1);
        Assert.Equal(2, (await ReadJsonAsync(owner.Client, path + "/history")).GetProperty("revisions").GetArrayLength());
    }

    [Fact]
    public async Task T47_01_TheList_HoldsTheWrittenFilesTheCallerCanReach_NewestFirst_WithNoBodies()
    {
        var owner = await OwnerAsync();
        var other = await OwnerAsync();
        Assert.Equal("""{"files":[],"nextCursor":null}""", await TextAsync(owner.Client, "/knowledge/files"));

        var kept = await ListingTestHarness.CreateIdAsync(owner.Client);
        var removed = await ListingTestHarness.CreateIdAsync(owner.Client);
        await WriteOkAsync(owner.Client, $"{OwnFiles}/public", "We restore old bicycles.");
        await WriteOkAsync(owner.Client, $"{BotFiles(owner.BotId)}/private", "\U0001F6B2 only");
        await WriteOkAsync(owner.Client, $"{ListingFiles(kept)}/public", "Frame size 54 cm.");
        await WriteOkAsync(owner.Client, $"{ListingFiles(removed)}/public", "Gone soon.");
        await WriteOkAsync(owner.Client, $"{OwnFiles}/public", string.Empty, version: 1);
        await WriteOkAsync(other.Client, $"{OwnFiles}/public", "Another person's.");
        await ListingTestHarness.RemoveOkAsync(owner.Client, removed);
        await CancelBotAsync(_host, owner.BotId);

        var text = await TextAsync(owner.Client, "/knowledge/files");
        var list = JsonDocument.Parse(text).RootElement;
        Assert.Equal(JsonValueKind.Null, list.GetProperty("nextCursor").ValueKind);
        var files = list.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(3, files.Count);

        // The latest first written is first; a rewrite moves none.
        AssertSubject(files[0], "listing", kept);
        AssertSubject(files[1], "bot", owner.BotId);
        AssertSubject(files[2], "participant", null);
        Assert.Equal(
            new[] { (Public, 1u, 17), (Private, 1u, 7), (Public, 2u, 0) },
            files.Select(f => (f.GetProperty("audience").GetString()!, f.GetProperty("version").GetUInt32(), f.GetProperty("size").GetInt32())));
        string[] members = ["subject", "audience", "version", "size", "updatedAt"];
        Assert.Equal(members, files[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(members, files[2].EnumerateObject().Select(p => p.Name));
        // Only a cancelled bot's file says so.
        Assert.Equal([.. members, "cancelled"], files[1].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.True(files[1].GetProperty("cancelled").GetBoolean());
        Assert.DoesNotContain("54 cm", text, StringComparison.Ordinal);
    }

    /// <summary>The statements that read the files.</summary>
    private sealed class FileReads : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Texts { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"KnowledgeFiles\"", StringComparison.Ordinal))
                Texts.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // A page of the longest files would be megabytes: the size answered is the row's own, counted as the
    // limit is, which is not how either database counts a text's length.
    [Fact]
    public async Task T47_01_TheList_AnswersEachSize_AndReadsNoBody()
    {
        var reads = new FileReads();
        await using var host = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(reads))));
        var owner = await OwnerAsync();
        using var client = ListingTestHarness.ClientOf(host, owner.Person);
        var texts = new[] { string.Concat(Enumerable.Repeat("\U0001F6B2", 8_000)), "\U0001F6B2 \u00E9\u4E2D e\u0301" };
        await WriteOkAsync(client, $"{OwnFiles}/public", "First.");
        await WriteOkAsync(client, $"{OwnFiles}/public", texts[0], 1);
        await WriteOkAsync(client, $"{OwnFiles}/private", texts[1]);
        // The other two ways a body is written: an approval, and an addition at once.
        var id = await ParticipantIdAsync(_host, owner.Sub);
        var suggestion = await StoreAsync(_host, KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Bot, owner.BotId, Private, "\U0001F6B2.", owner.BotId, null, DateTimeOffset.UtcNow));
        using (var approved = await client.PostAsync($"{SuggestionOf(suggestion.Id)}/approve", null))
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        await DoorwayKnowledgeSupport.WithAdditionsAtOnceAsync(_host, () =>
            DoorwayKnowledgeSupport.AddedAsync(DoorwayKnowledgeSupport.SuggestAsync(owner.Assistant, KnowledgeSubjectKind.Bot, Private, "\U0001F6B2\U0001F6B2.")));

        reads.Texts.Clear();
        var sizes = (await ReadJsonAsync(client, "/knowledge/files")).GetProperty("files").EnumerateArray()
            .Select(f => (f.GetProperty("subject").GetProperty("kind").GetString(), f.GetProperty("audience").GetString(), f.GetProperty("size").GetInt32()))
            .Order().ToArray();

        Assert.Equal([("bot", "private", 9), ("participant", "private", texts[1].Length), ("participant", "public", 16_000)], sizes);
        Assert.Contains("\"Size\"", Assert.Single(reads.Texts), StringComparison.Ordinal);
        Assert.DoesNotContain("\"Body\"", Assert.Single(reads.Texts), StringComparison.Ordinal);
        Assert.Equal(3, (await StoredFilesAsync(_host, id)).Count);
    }

    [Fact]
    public async Task T47_01_TheList_Is100APage_AndItsCursorGoesOn_WithNoFileTwiceOrMissing()
    {
        var owner = await OwnerAsync();
        var id = await ParticipantIdAsync(_host, owner.Sub);
        // Two files a time, so a page ends between two of one time.
        var start = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await _host.ReadAsync(db =>
        {
            for (var i = 0; i < 101; i++)
            {
                var bot = Bot.Create(id, PlatformTestSupport.NewRef("bot"), $"Bot {i}", Bot.ScopeFull, start);
                db.Bots.Add(bot);
                var at = start.AddMinutes(i / 2);
                db.KnowledgeFiles.Add(KnowledgeFile.FirstWrite(id, KnowledgeSubjectKind.Bot, bot.Id, Public, $"File {i}.", at));
            }

            return db.SaveChangesAsync();
        });

        var first = await ReadJsonAsync(owner.Client, "/knowledge/files");
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await ReadJsonAsync(owner.Client, "/knowledge/files?cursor=" + Uri.EscapeDataString(cursor!));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);

        var pages = new[] { first, second }.Select(p => p.GetProperty("files").EnumerateArray().ToList()).ToArray();
        Assert.Equal([100, 1], pages.Select(p => p.Count).ToArray());
        var all = pages.SelectMany(p => p).ToList();
        Assert.Equal(101, all.Select(f => f.GetProperty("subject").GetProperty("id").GetGuid()).Distinct().Count());
        var times = all.Select(f => f.GetProperty("updatedAt").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderDescending(), times);
    }

    // ---- T47-02 -------------------------------------------------------------------------------

    [Theory]
    [InlineData(Public)]
    [InlineData(Private)]
    public async Task T47_02_TheBody_16000CharactersAtMost_EmptyAllowed_NoNul_AndValidText(string audience)
    {
        var owner = await OwnerAsync();
        var path = $"{OwnFiles}/{audience}";
        // Characters, not bytes: 16,000 of two bytes each, and 8,000 emoji of two characters.
        var full = await WriteOkAsync(owner.Client, path, new string('\u00E9', 16_000));
        Assert.Equal(16_000, full.GetProperty("size").GetInt32());
        var emoji = await WriteOkAsync(owner.Client, path, string.Concat(Enumerable.Repeat("\U0001F6B2", 8_000)), version: 1);
        Assert.Equal(16_000, emoji.GetProperty("size").GetInt32());
        var cleared = await WriteOkAsync(owner.Client, path, string.Empty, version: 2);
        Assert.Equal(0, cleared.GetProperty("size").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, cleared.GetProperty("updatedAt").ValueKind);

        using (var tooLong = await PutAsync(owner.Client, path, new string('a', 16_001), 3))
            Assert.Equal(["A knowledge file holds at most 16,000 characters."], await FaultsOfAsync(tooLong));
        foreach (var (json, fault) in new[]
                 {
                     ("""{"body":"a\u0000b","version":3}""", "Body must not contain the character U+0000."),
                     ("""{"body":"half a pair \ud83d","version":3}""", "Body must be valid text."),
                     ("""{"body":"\udeb2\ud83d the wrong way round","version":3}""", "Body must be valid text.")
                 })
        {
            using var refused = await SendAsync(owner.Client, HttpMethod.Put, path, json);
            Assert.Equal([fault], await FaultsOfAsync(refused));
        }

        // Bytes that are not UTF-8.
        using (var bytes = new ByteArrayContent([.. "{\"body\":\"a"u8, 0xFF, .. "b\",\"version\":3}"u8]))
        {
            bytes.Headers.ContentType = new("application/json");
            using var refused = await owner.Client.PutAsync(path, bytes);
            Assert.Equal(["Body must be valid text."], await FaultsOfAsync(refused));
        }

        // None of them changed the file.
        Assert.Equal(cleared.GetRawText(), await TextAsync(owner.Client, path));
    }

    [Fact]
    public async Task T47_02_Markdown_IsStoredAndAnsweredExactlyAsSent()
    {
        var owner = await OwnerAsync();
        const string sent = "\uFEFF# Bicycles  \r\n\r\n* *steel*,\t54 cm\n* <b>\"new\"</b> & `code` \\ / {}\r\n\r\n> \u00E9 \u05D0\u05D5 \U0001F468\u200D\U0001F467 \u2764\uFE0F  \n\n";
        foreach (var audience in Audiences)
        {
            var path = $"{OwnFiles}/{audience}";
            await WriteOkAsync(owner.Client, path, sent);
            Assert.Equal(sent, (await ReadJsonAsync(owner.Client, path)).GetProperty("body").GetString());
            var revision = Assert.Single((await ReadJsonAsync(owner.Client, path + "/history")).GetProperty("revisions").EnumerateArray());
            Assert.Equal(sent, revision.GetProperty("body").GetString());
        }

        Assert.All(await StoredFilesAsync(_host, await ParticipantIdAsync(_host, owner.Sub)), f => Assert.Equal(sent, f.Body));
    }

    // ---- T47-04 -------------------------------------------------------------------------------

    [Fact]
    public async Task T47_04_ARewriteFromAVersionThatIsNotTheFiles_Is409WithTheStoredOne_AndChangesNothing()
    {
        var owner = await OwnerAsync();
        var path = $"{OwnFiles}/private";

        // Never written: only version 0 writes it.
        using (var early = await PutAsync(owner.Client, path, "Too early.", 1))
            await AssertChangedAsync(early, 0);
        AssertNeverWritten(await ReadJsonAsync(owner.Client, path));

        await WriteOkAsync(owner.Client, path, "One.");
        await WriteOkAsync(owner.Client, path, "Two.", version: 1);
        var before = await TextAsync(owner.Client, path);
        foreach (var version in new[] { 0u, 1u, 3u, uint.MaxValue })
        {
            using var stale = await PutAsync(owner.Client, path, "Another text.", version);
            await AssertChangedAsync(stale, 2);
        }

        Assert.Equal(before, await TextAsync(owner.Client, path));
        var file = Assert.Single(await StoredFilesAsync(_host, await ParticipantIdAsync(_host, owner.Sub)));
        Assert.Equal(["One.", "Two."], (await StoredHistoryAsync(_host, file.Id)).Select(r => r.Body));

        // The checks come before the version.
        using var both = await PutAsync(owner.Client, path, new string('a', 16_001), 1);
        Assert.Equal([KnowledgeText.TooLong], await FaultsOfAsync(both));
    }

    // 2.13: on PostgreSQL two writers can both pass the version and meet on an index; the other
    // writer's row stands here beside the write's own, so both databases say what the index says.
    [Fact]
    public async Task T47_04_AnInsertThatMeetsAnother_OnEitherUniqueIndex_IsTheSameChangedFile_AndRollsBack()
    {
        var id = await ParticipantIdAsync(_host, (await OwnerAsync()).Sub);
        var now = DateTimeOffset.UtcNow;
        var write = new KnowledgeChange(id, KnowledgeSubjectKind.Participant, id, Private, "Mine.", 0, now);

        await AssertMeetsAsync(write, db => db.KnowledgeFiles.Add(KnowledgeFile.FirstWrite(id, KnowledgeSubjectKind.Participant, id, Private, "Theirs.", now)));
        Assert.Empty(await StoredFilesAsync(_host, id));

        var file = await ChangeAsync(_host, write);
        await AssertMeetsAsync(
            write with { VersionRead = 1 },
            db => db.KnowledgeRevisions.Add(KnowledgeRevision.ByOwner(file.Id, 2, "Theirs.", WaitingAccept.ViaPass, null, now)));
        var stored = Assert.Single(await StoredFilesAsync(_host, id));
        Assert.Equal(("Mine.", 1u), (stored.Body, stored.Version));
        Assert.Single(await StoredHistoryAsync(_host, file.Id));

        // The writer keeps a file and its history in one transaction, or does not write.
        using var scope = _host.Services.CreateScope();
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<KnowledgeRepository>()
            .WriteAsync(write with { VersionRead = 1 }, f => KnowledgeRevision.ByOwner(f.Id, f.Version, f.Body, WaitingAccept.ViaPass, null, now)));
    }

    private async Task AssertMeetsAsync(KnowledgeChange change, Action<DealowareDbContext> another)
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var files = scope.ServiceProvider.GetRequiredService<KnowledgeRepository>();
        await Assert.ThrowsAsync<KnowledgeFileChangedException>(() => scope.ServiceProvider.GetRequiredService<IEngineUnitOfWork>().ExecuteAsync(async ct =>
        {
            another(db);
            await files.WriteAsync(change, f => KnowledgeRevision.ByOwner(f.Id, f.Version, f.Body, WaitingAccept.ViaParticipant, null, change.Now), ct);
            return true;
        }));
    }

    // ---- T47-25: the owner routes --------------------------------------------------------------

    private static readonly string[] BothFaults = [KnowledgeEndpoints.BodyMustBeText, KnowledgeEndpoints.VersionMustBeWhole];

    /// <summary>Bodies of a rewrite, each with the faults it is refused for.</summary>
    private static readonly (string Json, string[] Faults)[] Malformed =
    [
        (string.Empty, BothFaults),
        ("not json", BothFaults),
        ("{\"body\":\"cut", BothFaults),
        ("null", BothFaults),
        ("[]", BothFaults),
        ("\"text\"", BothFaults),
        ("{}", BothFaults),
        ("""{"body":null,"version":null}""", BothFaults),
        ("""{"body":["text"],"version":{}}""", BothFaults),
        ("""{"\ud800":1}""", BothFaults),
        ("""{"body":5,"version":0}""", [KnowledgeEndpoints.BodyMustBeText]),
        ("""{"version":0}""", [KnowledgeEndpoints.BodyMustBeText]),
        ("""{"body":"text"}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"text","version":"0"}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"text","version":-1}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"text","version":0.5}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"text","version":4294967296}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"text","version":99999999999999999999999}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"text","version":true}""", [KnowledgeEndpoints.VersionMustBeWhole]),
        ("""{"body":"a\u0000b","version":0}""", ["Body must not contain the character U+0000."]),
    ];

    [Fact]
    public async Task T47_25_AMalformedRewrite_Is400WithEachFaultsText_OnEveryFile_AndWritesNothing()
    {
        Assert.Equal("body must be text.", KnowledgeEndpoints.BodyMustBeText);
        Assert.Equal("version must be a whole number from 0 to 4,294,967,295: the version you read.", KnowledgeEndpoints.VersionMustBeWhole);
        var owner = await OwnerAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        foreach (var files in new[] { OwnFiles, BotFiles(owner.BotId), ListingFiles(listing) })
        {
            foreach (var audience in Audiences)
            {
                foreach (var (json, faults) in Malformed)
                {
                    using var refused = await SendAsync(owner.Client, HttpMethod.Put, $"{files}/{audience}", json);
                    Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{files}/{audience} {json}: {(int)refused.StatusCode}");
                    Assert.Equal(faults, await FaultsOfAsync(refused));
                }
            }
        }

        Assert.Empty(await StoredFilesAsync(_host, await ParticipantIdAsync(_host, owner.Sub)));

        // Names without regard to case, the last of two, and a member the call does not know: as the engine's other bodies.
        using var taken = await SendAsync(owner.Client, HttpMethod.Put, $"{OwnFiles}/public", """{"Body":"First","VERSION":7,"body":"Last","version":0,"note":1}""");
        Assert.Equal("Last", (await JsonOfAsync(taken, HttpStatusCode.OK)).GetProperty("body").GetString());
    }

    [Fact]
    public async Task T47_25_ACursorNoRouteGave_Is400_AndABlankOneIsTheFirstPage()
    {
        var owner = await OwnerAsync();
        await WriteOkAsync(owner.Client, $"{OwnFiles}/public", "Text.");
        foreach (var path in new[] { "/knowledge/files", $"{OwnFiles}/public/history", $"{BotFiles(owner.BotId)}/private/history" })
        {
            foreach (var cursor in new[] { "x", "%00", "AAAA", Uri.EscapeDataString(new string('A', 5_000)), Uri.EscapeDataString("\uFFFE") })
            {
                using var refused = await owner.Client.GetAsync($"{path}?cursor={cursor}");
                Assert.Equal(["cursor is not valid."], await FaultsOfAsync(refused));
            }

            Assert.Equal(await TextAsync(owner.Client, path), await TextAsync(owner.Client, path + "?cursor=%20"));
        }
    }

    // 3.4: sign-in, the gate, the path, the body, the subject's owner, the checks of the text.
    [Fact]
    public async Task T47_25_TheOrderOfTheChecks()
    {
        var owner = await OwnerAsync();
        var other = await OwnerAsync();
        var theirs = $"{BotFiles(other.BotId)}/public";
        var tooLong = Rewrite(new string('a', 16_001), 0);
        using var nobody = _host.ClientFrom();

        foreach (var (method, path) in new[] { (HttpMethod.Get, $"{OwnFiles}/other"), (HttpMethod.Put, $"{OwnFiles}/other"), (HttpMethod.Get, $"{OwnFiles}/other/history") })
        {
            var json = method == HttpMethod.Put ? "{}" : null;
            using (var unsigned = await SendAsync(nobody, method, path, json))
                Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
            using (var gated = await SendAsync(owner.Assistant, method, path, json))
                Assert.Equal(HttpStatusCode.Forbidden, gated.StatusCode);
            // Not public or private, and not in another case: no such file, whatever the body.
            await Assert404Async(owner.Client, method, path, json);
            await Assert404Async(owner.Client, method, path.Replace("/other", "/Public", StringComparison.Ordinal), json);
        }

        using (var body = await SendAsync(owner.Client, HttpMethod.Put, theirs, "{}"))
            Assert.Equal(BothFaults, await FaultsOfAsync(body));
        await Assert404Async(owner.Client, HttpMethod.Put, theirs, tooLong);
        await Assert404Async(owner.Client, HttpMethod.Put, theirs, """{"body":"\ud83d","version":0}""");
        // An ID in the query is no path: the caller's own file.
        Assert.Equal(
            await TextAsync(owner.Client, $"{OwnFiles}/public"),
            await TextAsync(owner.Client, $"{OwnFiles}/public?id={other.BotId}"));

        // Paths of no route.
        foreach (var path in new[] { "/knowledge", "/knowledge/participants/public", "/knowledge/bots/not-an-id/public", $"/knowledge/listings/{Guid.NewGuid()}/public" })
            await Assert404Async(owner.Client, HttpMethod.Get, path);
    }
}
