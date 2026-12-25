using System.Net;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Speed;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63b (E5.8, answer Q4, task document 2.6, 3.1 to 3.4): a person's own default, the mark.
/// <c>PUT</c> and <c>DELETE /strategies/{id}/default</c>, <c>isDefault</c> on every answer of an
/// original, and the delete of the marked original removing the mark. On both databases (the
/// PostgreSQL CI job runs this class by name). T63-02.
/// </summary>
[Collection("WebAppTests")]
public class StrategyDefaultMarkTests
{
    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyDefaultMarkTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "strategy-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    private static string MarkOf(Guid id) => $"/strategies/{id}/default";

    private static Task<HttpResponseMessage> MarkAsync(HttpClient client, Guid id) => SendAsync(client, HttpMethod.Put, MarkOf(id));

    private static Task<HttpResponseMessage> UnmarkAsync(HttpClient client, Guid id) => SendAsync(client, HttpMethod.Delete, MarkOf(id));

    private static async Task<JsonElement> MarkOkAsync(HttpClient client, Guid id)
    {
        using var response = await MarkAsync(client, id);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task UnmarkOkAsync(HttpClient client, Guid id)
    {
        using var response = await UnmarkAsync(client, id);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The caller's choices row, as stored.</summary>
    private static Task<ParticipantDefaultChoices?> ChoicesAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => (
                from c in db.ParticipantDefaultChoices.AsNoTracking()
                join p in db.Participants on c.ParticipantId equals p.Id
                where p.Sub == sub
                select c)
            .SingleOrDefaultAsync());

    private static async Task<Dictionary<Guid, JsonElement>> ListAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/strategies");
        return (await JsonOfAsync(response, HttpStatusCode.OK)).EnumerateArray().ToDictionary(s => s.GetProperty("id").GetGuid());
    }

    private static bool IsDefault(JsonElement original) => original.GetProperty("isDefault").GetBoolean();

    [Fact]
    public async Task T63_02_ThePutMarks_IsDefaultTrueOnTheListAndTheRead_FalseOnTheOthers_TheOriginalsVersionDoesNotMove()
    {
        var owner = await PartyAsync();
        var marked = await CreateAsync(owner.Client, """{"name":"TEST marked","strategyBody":"Hold at the asking price."}""");
        var id = marked.GetProperty("id").GetGuid();
        var other = await CreateIdAsync(owner.Client);
        Assert.False(IsDefault(marked));
        Assert.Null(await ChoicesAsync(_factory, owner.Sub));

        var answer = await MarkOkAsync(owner.Client, id);

        // The original in T21's shape, with isDefault true; the hold moved nothing.
        Assert.Equal(
            ["id", "ownerParticipantId", "name", "strategyBody", "includesStrategyBody", "createdAt", "updatedAt", "version", "guardrails", "copies", "isDefault"],
            answer.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.True(IsDefault(answer));
        Assert.Equal(ContentOf(marked), ContentOf(answer));
        Assert.Equal(marked.GetProperty("version").GetUInt32(), answer.GetProperty("version").GetUInt32());
        Assert.Equal(marked.GetProperty("updatedAt").GetDateTimeOffset(), answer.GetProperty("updatedAt").GetDateTimeOffset());
        var stored = (await StoredAsync(_factory, id))!;
        Assert.Equal(0u, stored.Version);

        var list = await ListAsync(owner.Client);
        Assert.True(IsDefault(list[id]));
        Assert.False(IsDefault(list[other]));
        Assert.True(IsDefault(await GetAsync(owner.Client, id)));
        Assert.False(IsDefault(await GetAsync(owner.Client, other)));

        var row = (await ChoicesAsync(_factory, owner.Sub))!;
        Assert.Equal((id, (string?)null), (row.DefaultStrategyId, row.Goal));
        Assert.Equal(row.CreatedAt, row.UpdatedAt);

        // Marking it again changes nothing but the time.
        Assert.True(IsDefault(await MarkOkAsync(owner.Client, id)));
        Assert.Equal(id, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);
    }

    [Fact]
    public async Task T63_02_MarkingAnother_MovesTheMark_OnePerPerson_TheEditsAnswersCarryIt()
    {
        var owner = await PartyAsync();
        var first = await CreateIdAsync(owner.Client);
        var second = await CreateIdAsync(owner.Client);
        await MarkOkAsync(owner.Client, first);

        Assert.True(IsDefault(await MarkOkAsync(owner.Client, second)));

        var list = await ListAsync(owner.Client);
        Assert.Equal((false, true), (IsDefault(list[first]), IsDefault(list[second])));
        Assert.Equal(second, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);

        // Every answer of an original carries it: the edits, and a new one (never marked).
        using (var put = await PutAsync(owner.Client, second, """{"name":"TEST renamed"}"""))
            Assert.True(IsDefault(await JsonOfAsync(put, HttpStatusCode.OK)));
        using (var patch = await PatchAsync(owner.Client, first, """{"name":"TEST renamed too"}"""))
            Assert.False(IsDefault(await JsonOfAsync(patch, HttpStatusCode.OK)));
        Assert.False(IsDefault(await CreateAsync(owner.Client, """{"name":"TEST new"}""")));

        // Another person's mark is theirs alone.
        var other = await PartyAsync();
        var theirs = await CreateIdAsync(other.Client);
        await MarkOkAsync(other.Client, theirs);
        Assert.Equal(second, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);
        Assert.Equal(theirs, (await ChoicesAsync(_factory, other.Sub))!.DefaultStrategyId);
    }

    [Fact]
    public async Task T63_02_TheDeleteUnmarks_204_AlsoWhenNotMarked_AndWhenAnotherIsMarked()
    {
        var owner = await PartyAsync();
        var marked = await CreateIdAsync(owner.Client);
        var other = await CreateIdAsync(owner.Client);

        // Nothing marked yet: 204, and no row is made.
        await UnmarkOkAsync(owner.Client, marked);
        Assert.Null(await ChoicesAsync(_factory, owner.Sub));

        await MarkOkAsync(owner.Client, marked);

        // Another original, and an ID that is nobody's: 204, the mark stays.
        await UnmarkOkAsync(owner.Client, other);
        await UnmarkOkAsync(owner.Client, Guid.NewGuid());
        Assert.Equal(marked, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);

        // Another participant cannot unmark it.
        var stranger = await PartyAsync();
        await UnmarkOkAsync(stranger.Client, marked);
        Assert.Equal(marked, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);

        await UnmarkOkAsync(owner.Client, marked);
        var row = (await ChoicesAsync(_factory, owner.Sub))!;
        Assert.Null(row.DefaultStrategyId);
        Assert.False(IsDefault(await GetAsync(owner.Client, marked)));

        // Again: 204.
        await UnmarkOkAsync(owner.Client, marked);
    }

    [Fact]
    public async Task T63_02_AnothersADeletedOrAnUnknownOriginal_404NoBody_TheMarkUnchanged()
    {
        var owner = await PartyAsync();
        var other = await PartyAsync();
        var kept = await CreateIdAsync(owner.Client);
        var deleted = await CreateIdAsync(owner.Client);
        var theirs = await CreateIdAsync(other.Client);
        await MarkOkAsync(owner.Client, kept);
        using (var delete = await SendAsync(owner.Client, HttpMethod.Delete, $"/strategies/{deleted}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        foreach (var id in new[] { theirs, deleted, Guid.NewGuid() })
        {
            using var response = await MarkAsync(owner.Client, id);
            await AssertBare404Async(response);
        }

        Assert.Equal(kept, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);
        Assert.Null(await ChoicesAsync(_factory, other.Sub));
        Assert.False(IsDefault(await GetAsync(other.Client, theirs)));
    }

    [Fact]
    public async Task T63_02_DeletingTheMarkedOriginal_RemovesTheMark_AndLeavesItsCopies()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var marked = await CreateIdAsync(owner.Client);
        var other = await CreateIdAsync(owner.Client);
        var copy = await AttachOkAsync(owner.Client, OnListing(listing), marked, new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } });
        await MarkOkAsync(owner.Client, marked);

        // Deleting another original leaves the mark.
        using (var delete = await SendAsync(owner.Client, HttpMethod.Delete, $"/strategies/{other}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(marked, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);

        using (var delete = await SendAsync(owner.Client, HttpMethod.Delete, $"/strategies/{marked}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var row = (await ChoicesAsync(_factory, owner.Sub))!;
        Assert.Null(row.DefaultStrategyId);
        Assert.True(row.UpdatedAt >= row.CreatedAt);
        var live = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal((copy.GetProperty("copyId").GetGuid(), (DateTimeOffset?)null), (live.Id, live.DetachedAt));
        var read = await ReadTargetAsync(owner.Client, OnListing(listing));
        Assert.Equal("deleted", read.GetProperty("copy").GetProperty("copiedFrom").GetProperty("state").GetString());
    }

    [Fact]
    public async Task T63_02_APolicyThatDeniesWritingStrategyDefaults_MakesBothRoutes404_NothingChanged()
    {
        var owner = await PartyAsync();
        var marked = await CreateIdAsync(owner.Client);
        var other = await CreateIdAsync(owner.Client);
        await MarkOkAsync(owner.Client, marked);

        await using var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Write, FieldClass.StrategyDefaults));
        using var client = ListingTestHarness.ClientOf(host, owner);
        using (var mark = await MarkAsync(client, other))
            await AssertBare404Async(mark);
        using (var unmark = await UnmarkAsync(client, marked))
            await AssertBare404Async(unmark);
        Assert.Equal(marked, (await ChoicesAsync(_factory, owner.Sub))!.DefaultStrategyId);

        // The original's other routes are not refused for it, and still read the mark.
        Assert.True(IsDefault(await GetAsync(client, marked)));
    }

    [Fact]
    public async Task T63_02_APolicyThatDeniesReadingStrategyDefaults_LeavesIsDefaultOutOfEveryAnswer()
    {
        var owner = await PartyAsync();
        var marked = await CreateIdAsync(owner.Client);
        await MarkOkAsync(owner.Client, marked);

        await using var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyDefaults));
        using var client = ListingTestHarness.ClientOf(host, owner);
        Assert.Equal(JsonValueKind.Null, (await GetAsync(client, marked)).GetProperty("isDefault").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ListAsync(client))[marked].GetProperty("isDefault").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await MarkOkAsync(client, marked)).GetProperty("isDefault").ValueKind);
    }

    [Fact]
    public async Task T63_02_AnAssistantKeyAndItsToken_403_ThePlatformAlone_401_APassActsAsItsOwner()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformTestSupport.PlatformPartyAsync(host);
        var marked = await CreateIdAsync(owner.Client);
        var other = await CreateIdAsync(owner.Client);
        await MarkOkAsync(owner.Client, marked);
        var assistant = await PlatformTestSupport.CreateBotAsync(host, owner.Sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);

        foreach (var client in new[] { PlatformTestSupport.KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                foreach (var (method, id) in new[] { (HttpMethod.Put, other), (HttpMethod.Delete, marked) })
                {
                    using var response = await SendAsync(client, method, MarkOf(id));
                    Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (response.StatusCode, await response.Content.ReadAsStringAsync()));
                }
            }
        }

        foreach (var (method, id) in new[] { (HttpMethod.Put, other), (HttpMethod.Delete, marked) })
        {
            using var response = await PlatformTestSupport.SignedAsync(host, method, MarkOf(id), null);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(marked, (await ChoicesAsync(host, owner.Sub))!.DefaultStrategyId);

        // A signed pass acts as its owner.
        var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
        using (var byPass = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Put, MarkOf(other)))
            Assert.Equal(HttpStatusCode.OK, byPass.StatusCode);
        Assert.Equal(other, (await ChoicesAsync(host, owner.Sub))!.DefaultStrategyId);
        using (var byPass = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Delete, MarkOf(other)))
            Assert.Equal(HttpStatusCode.NoContent, byPass.StatusCode);
        Assert.Null((await ChoicesAsync(host, owner.Sub))!.DefaultStrategyId);
    }

    [Fact]
    public async Task T63_02_T18CountsTheMarkAndTheUnmark_AsChanges()
    {
        await using var host = new SpeedWebApplicationFactory(SpeedTestSupport.Limits(changes: 120));
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host, secondsLeft: 40);
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var id = await CreateIdAsync(owner.Client);
        var subject = owner.Id.ToString("D");
        async Task<int> CountedAsync()
        {
            var windows = (await SpeedTestSupport.CountersAsync(host, SpeedWindow.ChangesKind)).Where(w => w.Subject == subject).ToList();
            return windows.Count == 0 ? 0 : windows.MaxBy(w => w.WindowStartedAt)!.Count;
        }

        var before = await CountedAsync();
        using (var mark = await MarkAsync(owner.Client, id))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        using (var unmark = await UnmarkAsync(owner.Client, id))
            Assert.Equal(HttpStatusCode.NoContent, unmark.StatusCode);
        using (var get = await owner.Client.GetAsync($"/strategies/{id}"))
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(before + 2, await CountedAsync());
    }

    private WebApplicationFactory<Program> WithPolicy(IFieldPolicy policy)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton(policy);
        }));
}
