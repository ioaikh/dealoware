using System.Net;
using System.Text.Json;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Persistence;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-03 (E9.1, KNO-13, task document 2.2, 2.4, 3.2): a file's history. Each change adds one
/// revision with the body after it, what made it, how the owner acted, the bot and the suggestion;
/// the owner reads them newest first, 20 a page; the 101st change removes the oldest, in this file
/// alone. A revision from a suggestion or an assistant is made here by the one writer of the files,
/// as the calls that approve and add make it. Runs on SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgeHistoryTests : IClassFixture<KnowledgeHost>
{
    private readonly KnowledgeHost _host;

    public KnowledgeHistoryTests(KnowledgeHost host)
    {
        _host = host;
    }

    private const string File = $"{OwnFiles}/private";

    private static KnowledgeChange Change(Guid participant, uint version, string body, string audience = Private)
        => new(participant, KnowledgeSubjectKind.Participant, participant, audience, body, version, new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero).AddMinutes(version));

    private static List<JsonElement> RevisionsOf(JsonElement page) => page.GetProperty("revisions").EnumerateArray().ToList();

    private static Guid? IdOf(JsonElement revision, string member)
        => revision.GetProperty(member) is { ValueKind: JsonValueKind.String } id ? id.GetGuid() : null;

    [Fact]
    public async Task T47_03_EachChange_AddsOneRevision_WithItsSource_HowTheOwnerActed_TheBotAndTheSuggestion()
    {
        var (sub, id) = await PlatformTestSupport.CreateParticipantAsync(_host);
        var full = await PlatformTestSupport.CreateBotAsync(_host, sub);
        var assistant = await PlatformTestSupport.CreateBotAsync(_host, sub, "assistant");
        using var client = PlatformTestSupport.KeyClient(_host, full.ApiKey);
        Assert.Equal("""{"revisions":[],"nextCursor":null}""", await TextAsync(client, File + "/history"));

        // With a full bot key, its token and the pass, through the route.
        await WriteOkAsync(client, File, "By the full bot key.");
        using (var bearer = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, full.ApiKey)))
            await WriteOkAsync(bearer, File, "By its token.", version: 1);
        var pass = await PlatformTestSupport.IssuePassAsync(_host, sub, PlatformTestSupport.NewSession());
        using (var passed = await PlatformTestSupport.WithPassAsync(_host, pass, HttpMethod.Put, File, new { body = "By the pass.", version = 2 }))
            await JsonOfAsync(passed, HttpStatusCode.OK);
        // An approved suggestion, and an assistant's addition made at once.
        var (approved, added) = (Guid.NewGuid(), Guid.NewGuid());
        await ChangeAsync(_host, Change(id, 3, "By a suggestion."),
            f => KnowledgeRevision.FromSuggestion(f.Id, f.Version, f.Body, WaitingAccept.ViaPass, assistant.BotId, approved, f.UpdatedAt));
        await ChangeAsync(_host, Change(id, 4, "By the assistant."),
            f => KnowledgeRevision.ByAssistant(f.Id, f.Version, f.Body, assistant.BotId, added, f.UpdatedAt));
        // A write that was refused is no change.
        using (var stale = await PutAsync(client, File, "Never stored.", 4))
            await AssertChangedAsync(stale, 5);

        var page = await ReadJsonAsync(client, File + "/history");
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        var revisions = RevisionsOf(page);
        Assert.All(revisions, r => Assert.Equal(
            ["version", "body", "source", "via", "botId", "suggestionId", "at"], r.EnumerateObject().Select(p => p.Name).ToArray()));
        Assert.Equal(
            new (uint, string?, string?, string?, Guid?, Guid?)[]
            {
                (5, "By the assistant.", "assistant", null, assistant.BotId, added),
                (4, "By a suggestion.", "suggestion", "pass", assistant.BotId, approved),
                (3, "By the pass.", "owner", "pass", null, null),
                (2, "By its token.", "owner", "full", full.BotId, null),
                (1, "By the full bot key.", "owner", "full", full.BotId, null)
            },
            revisions.Select(r => (r.GetProperty("version").GetUInt32(), r.GetProperty("body").GetString(), r.GetProperty("source").GetString(),
                r.GetProperty("via").GetString(), IdOf(r, "botId"), IdOf(r, "suggestionId"))));

        // The newest is the file: its body, its version and its time.
        var file = await ReadJsonAsync(client, File);
        Assert.Equal(("By the assistant.", 5u), (file.GetProperty("body").GetString(), file.GetProperty("version").GetUInt32()));
        Assert.Equal(file.GetProperty("updatedAt").GetDateTimeOffset(), revisions[0].GetProperty("at").GetDateTimeOffset());
    }

    [Fact]
    public async Task T47_03_AParticipantKeyAndItsToken_AreNamedParticipant_WithNoBot()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var person = await SpeedTestSupport.RegisterAsync(host);
        await WriteOkAsync(person.Client, File, "By the key.");
        using (var bearer = SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, person.ApiKey)))
            await WriteOkAsync(bearer, File, "By its token.", version: 1);

        var revisions = RevisionsOf(await ReadJsonAsync(person.Client, File + "/history"));
        Assert.Equal(2, revisions.Count);
        Assert.All(revisions, r => Assert.Equal(
            ("owner", "participant", null, null),
            (r.GetProperty("source").GetString(), r.GetProperty("via").GetString(), IdOf(r, "botId"), IdOf(r, "suggestionId"))));
    }

    [Fact]
    public async Task T47_03_TheHistory_Is20APage_TheNewestFirst_AndTheCursorIsGoodForItsFileAlone()
    {
        var (sub, id) = await PlatformTestSupport.CreateParticipantAsync(_host);
        using var client = PlatformTestSupport.KeyClient(_host, (await PlatformTestSupport.CreateBotAsync(_host, sub)).ApiKey);
        for (uint version = 0; version < 45; version++)
            await ChangeAsync(_host, Change(id, version, $"Change {version + 1}."));
        for (uint version = 0; version < 21; version++)
            await ChangeAsync(_host, Change(id, version, $"Public change {version + 1}.", Public));

        var cursors = new List<string>();
        var seen = new List<uint>();
        string? cursor = null;
        do
        {
            var page = await ReadJsonAsync(client, File + "/history" + (cursor is null ? string.Empty : "?cursor=" + Uri.EscapeDataString(cursor)));
            var revisions = RevisionsOf(page);
            Assert.Equal(seen.Count < 40 ? 20 : 5, revisions.Count);
            Assert.All(revisions, r => Assert.Equal($"Change {r.GetProperty("version").GetUInt32()}.", r.GetProperty("body").GetString()));
            seen.AddRange(revisions.Select(r => r.GetProperty("version").GetUInt32()));
            cursor = page.GetProperty("nextCursor").GetString();
            if (cursor is not null)
                cursors.Add(cursor);
        }
        while (cursor is not null);

        Assert.Equal(Enumerable.Range(1, 45).Reverse().Select(v => (uint)v), seen);
        Assert.Equal(2, cursors.Count);

        // The other file's cursor, the list's, and one sent for a file never written: none is this file's.
        var other = (await ReadJsonAsync(client, $"{OwnFiles}/public/history")).GetProperty("nextCursor").GetString()!;
        var bot = await PlatformTestSupport.CreateBotAsync(_host, sub);
        foreach (var (path, foreign) in new[] { (File, other), ($"{OwnFiles}/public", cursors[0]), ($"{BotFiles(bot.BotId)}/public", cursors[0]) })
        {
            using var refused = await client.GetAsync($"{path}/history?cursor={Uri.EscapeDataString(foreign)}");
            Assert.Equal(["cursor is not valid."], await FaultsOfAsync(refused));
        }

        using var list = await client.GetAsync("/knowledge/files?cursor=" + Uri.EscapeDataString(cursors[0]));
        Assert.Equal(["cursor is not valid."], await FaultsOfAsync(list));
    }

    [Fact]
    public async Task T47_03_The101stChange_RemovesTheOldestRevision_OfItsFileAlone()
    {
        var (sub, id) = await PlatformTestSupport.CreateParticipantAsync(_host);
        using var client = PlatformTestSupport.KeyClient(_host, (await PlatformTestSupport.CreateBotAsync(_host, sub)).ApiKey);
        await WriteOkAsync(client, $"{OwnFiles}/public", "The other file.");
        var file = await ChangeAsync(_host, Change(id, 0, "Change 1."));
        for (uint version = 1; version < 100; version++)
            await ChangeAsync(_host, Change(id, version, $"Change {version + 1}."));
        Assert.Equal(Enumerable.Range(1, 100).Select(v => (uint)v), (await StoredHistoryAsync(_host, file.Id)).Select(r => r.Version));

        await WriteOkAsync(client, File, "Change 101.", version: 100);
        Assert.Equal(Enumerable.Range(2, 100).Select(v => (uint)v), (await StoredHistoryAsync(_host, file.Id)).Select(r => r.Version));
        await WriteOkAsync(client, File, "Change 102.", version: 101);

        var kept = await StoredHistoryAsync(_host, file.Id);
        Assert.Equal(Enumerable.Range(3, 100).Select(v => ((uint)v, $"Change {v}.")), kept.Select(r => (r.Version, r.Body)));
        Assert.Single(RevisionsOf(await ReadJsonAsync(client, $"{OwnFiles}/public/history")));
    }
}
