using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Dealoware.Api.Knowledge;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>T47: the Platform's test host (a generated secret, open sign-up off), one for each knowledge class.</summary>
public sealed class KnowledgeHost : PlatformTestHost;

/// <summary>
/// T47 (task document 2.8): a store of platform knowledge that answers one marker for every subject,
/// and keeps what it was asked, so a test finds the marker in no answer and sees that no call asked.
/// </summary>
public sealed class MarkedStore : IPlatformKnowledgeReader
{
    private readonly ConcurrentQueue<PlatformKnowledgeSubject> _asked = new();

    /// <summary>Letters alone, so no way of writing a text changes it.</summary>
    public string Marker { get; } = "platformnote" + TestIds.Letters(16);

    public IReadOnlyList<PlatformKnowledgeSubject> Asked => _asked.ToArray();

    public Task<IReadOnlyList<PlatformKnowledgeNote>> ReadAsync(PlatformKnowledgeSubject subject, CancellationToken cancellationToken = default)
    {
        _asked.Enqueue(subject);
        return Task.FromResult<IReadOnlyList<PlatformKnowledgeNote>>([new PlatformKnowledgeNote($"A note: {Marker}.", DateTimeOffset.UtcNow, Marker)]);
    }

    /// <summary>
    /// The store is the one <paramref name="host"/> asks, and it holds the marker for every kind of
    /// subject; without this a test that finds no marker would prove nothing. What it was asked is
    /// forgotten.
    /// </summary>
    public async Task AssertIsTheHostsAsync(WebApplicationFactory<Program> host)
    {
        var reader = host.Services.GetRequiredService<IPlatformKnowledgeReader>();
        Assert.Same(this, reader);
        foreach (var kind in KnowledgeSubjectKind.All)
            Assert.Contains(Marker, Assert.Single(await reader.ReadAsync(new PlatformKnowledgeSubject(kind, Guid.NewGuid()))).Text, StringComparison.Ordinal);
        _asked.Clear();
    }
}

/// <summary>
/// T47's shared steps (task document 3.1 to 3.4): the paths of the files, a read, a rewrite and
/// their answers, the rows as stored, a change made by the one writer of the files for what no
/// owner's call makes, and a suggestion stored as its domain makes it, for the owner's decisions.
/// </summary>
internal static class KnowledgeTestSupport
{
    public const string Public = KnowledgeAudience.Public;
    public const string Private = KnowledgeAudience.Private;

    /// <summary>The caller's own participant files.</summary>
    public const string OwnFiles = "/knowledge/participant";

    public static readonly string[] Audiences = [Public, Private];

    public static string BotFiles(Guid bot) => $"/knowledge/bots/{bot}";

    public static string ListingFiles(Guid listing) => $"/knowledge/artifacts/{listing}";

    /// <summary>A listing's public file, as others read it.</summary>
    public static string BesideListing(Guid listing) => $"/artifacts/{listing}/knowledge";

    public static string InNegotiation(Guid negotiation) => $"/negotiations/{negotiation}/knowledge";

    /// <summary>The caller's suggestions that wait.</summary>
    public const string Suggestions = "/knowledge/suggestions";

    public static string SuggestionOf(Guid id) => $"{Suggestions}/{id}";

    public static string Rewrite(string body, uint version) => JsonSerializer.Serialize(new { body, version });

    public static Task<HttpResponseMessage> PutAsync(HttpClient client, string file, string body, uint version)
        => SendAsync(client, HttpMethod.Put, file, Rewrite(body, version));

    /// <summary>A rewrite that must be made: 200, the next version and the body as sent; the answer.</summary>
    public static async Task<JsonElement> WriteOkAsync(HttpClient client, string file, string body, uint version = 0)
    {
        using var response = await PutAsync(client, file, body, version);
        var answer = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(version + 1, answer.GetProperty("version").GetUInt32());
        Assert.Equal(body, answer.GetProperty("body").GetString());
        return answer;
    }

    /// <summary>The 200 of a read, as sent.</summary>
    public static async Task<string> TextAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {text}");
        return text;
    }

    public static async Task<JsonElement> ReadJsonAsync(HttpClient client, string path)
        => JsonDocument.Parse(await TextAsync(client, path)).RootElement.Clone();

    public static async Task Assert404Async(HttpClient client, HttpMethod method, string path, string? json = null)
    {
        using var response = await SendAsync(client, method, path, json);
        await AssertBare404Async(response);
    }

    /// <summary>An owner's file never written: empty, at version 0, with no time.</summary>
    public static void AssertNeverWritten(JsonElement file)
    {
        Assert.Equal((string.Empty, 0u, 0), (file.GetProperty("body").GetString(), file.GetProperty("version").GetUInt32(), file.GetProperty("size").GetInt32()));
        Assert.Equal(JsonValueKind.Null, file.GetProperty("updatedAt").ValueKind);
    }

    /// <summary>2.4: the 409 of a rewrite from a version that is not the file's, with the stored one.</summary>
    public static Task AssertChangedAsync(HttpResponseMessage response, uint stored)
        => AssertErrorAsync(response, HttpStatusCode.Conflict, "This file has changed since you read it. Read it again.", stored);

    public static Task<Guid> ParticipantIdAsync(WebApplicationFactory<Program> host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());

    /// <summary>Every file a participant owns, as stored; whoever wrote the body last wrote its size with it (3.6).</summary>
    public static async Task<List<KnowledgeFile>> StoredFilesAsync(WebApplicationFactory<Program> host, Guid participantId)
    {
        var files = await ListingTestHarness.ReadAsync(host, db => db.KnowledgeFiles.AsNoTracking().Where(f => f.ParticipantId == participantId).ToListAsync());
        Assert.All(files, f => Assert.Equal(f.Body.Length, f.Size));
        return files;
    }

    /// <summary>A file's revisions as stored, the oldest first.</summary>
    public static Task<List<KnowledgeRevision>> StoredHistoryAsync(WebApplicationFactory<Program> host, Guid fileId)
        => ListingTestHarness.ReadAsync(host, db => db.KnowledgeRevisions.AsNoTracking().Where(r => r.FileId == fileId).OrderBy(r => r.Version).ToListAsync());

    /// <summary>One change made by <see cref="KnowledgeRepository"/> in its transaction, as every call that writes a file makes it.</summary>
    public static async Task<KnowledgeFile> ChangeAsync(
        WebApplicationFactory<Program> host, KnowledgeChange change, Func<KnowledgeFile, KnowledgeRevision>? revisionOf = null)
    {
        using var scope = host.Services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<KnowledgeRepository>();
        KnowledgeFile? written = null;
        await scope.ServiceProvider.GetRequiredService<IEngineUnitOfWork>().ExecuteAsync(async ct =>
        {
            written = await files.WriteAsync(
                change,
                revisionOf ?? (f => KnowledgeRevision.ByOwner(f.Id, f.Version, f.Body, WaitingAccept.ViaParticipant, null, f.UpdatedAt)),
                ct);
            return true;
        });
        return written!;
    }

    /// <summary>The suggestions stored and committed, in one write; the first of them.</summary>
    public static async Task<KnowledgeSuggestion> StoreAsync(WebApplicationFactory<Program> host, params KnowledgeSuggestion[] suggestions)
    {
        await ListingTestHarness.ReadAsync(host, db =>
        {
            db.KnowledgeSuggestions.AddRange(suggestions);
            return db.SaveChangesAsync();
        });
        return suggestions[0];
    }

    public static Task<KnowledgeSuggestion> StoredSuggestionAsync(WebApplicationFactory<Program> host, Guid id)
        => ListingTestHarness.ReadAsync(host, db => db.KnowledgeSuggestions.AsNoTracking().SingleAsync(s => s.Id == id));

    /// <summary>The owner told of a stored suggestion, in a request's own scope, as the code that stored it asks once it has committed.</summary>
    public static async Task TellAsync(WebApplicationFactory<Program> host, KnowledgeSuggestion stored)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KnowledgeWaitingTeller>().TellAsync(stored);
    }

    /// <summary>The events of a participant that name neither a negotiation nor a listing, in number order.</summary>
    public static Task<List<EngineEvent>> EventsNamingOnlyAsync(WebApplicationFactory<Program> host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.NegotiationId == null && e.ArtifactId == null && e.ActorSub == sub)
            .OrderBy(e => e.Sequence)
            .ToListAsync());

    /// <summary>Marks a participant inactive, or deleted, in the store, as the operator's moves do.</summary>
    public static Task SetStateAsync(WebApplicationFactory<Program> host, string sub, bool active, DateTimeOffset? deletedAt = null)
        => ListingTestHarness.ReadAsync(host, db => db.Participants.Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, active).SetProperty(p => p.DeletedAt, deletedAt)));

    public static async Task CancelBotAsync(PlatformTestHost host, Guid bot)
    {
        using var response = await PlatformTestSupport.SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot}/cancel");
        Assert.True(response.IsSuccessStatusCode, $"cancel: {(int)response.StatusCode}");
    }

    /// <summary>The operator's move of a listing (T13 spec 11.3), which must be made.</summary>
    public static async Task MoveListingAsync(WebApplicationFactory<Program> host, Guid listing, string newOwner, Guid session)
    {
        using var response = await NegotiationDealHelper.OwnerMoveAsync(host, listing, newOwner, session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"move: {(int)response.StatusCode} {text}");
    }
}
