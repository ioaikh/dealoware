using System.Net;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Speed;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62e (E5.2, PRD decisions 117 and 118, task document 2.15, 3.1 to 3.4): a person's own
/// default parameters, <c>GET</c> and <c>PUT /profile/strategy-defaults</c>, and the field class
/// <c>StrategyDefaults</c>. On both databases (the PostgreSQL CI job runs this class by name).
/// T62-28.
/// </summary>
[Collection("WebAppTests")]
public class StrategyDefaultsTests
{
    private const string Route = "/profile/strategy-defaults";

    private static readonly string[] Members = ["endsAfterMinutes", "lowestValue", "highestValue", "currency", "noLimit", "version", "updatedAt"];

    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyDefaultsTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "strategy-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, object body)
        => SendAsync(client, HttpMethod.Put, Route, JsonSerializer.Serialize(body));

    private static async Task<JsonElement> PutOkAsync(HttpClient client, object body)
    {
        using var response = await PutAsync(client, body);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> GetOkAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Route);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static Task<ParticipantStrategyDefaults?> RowAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => (
                from d in db.ParticipantStrategyDefaults.AsNoTracking()
                join p in db.Participants on d.ParticipantId equals p.Id
                where p.Sub == sub
                select d)
            .SingleOrDefaultAsync());

    private static void AssertEmpty(JsonElement answer)
    {
        Assert.Equal(Members, answer.EnumerateObject().Select(p => p.Name).ToArray());
        foreach (var member in new[] { "endsAfterMinutes", "lowestValue", "highestValue", "currency", "updatedAt" })
            Assert.Equal(JsonValueKind.Null, answer.GetProperty(member).ValueKind);
        Assert.Equal(0, answer.GetProperty("noLimit").GetArrayLength());
        Assert.Equal(0u, answer.GetProperty("version").GetUInt32());
    }

    private static string[] NoLimitOf(JsonElement answer)
        => answer.GetProperty("noLimit").EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public async Task T62_28_AnEmptySet_ThenTheSetStored_CreatedAtSetOnce_AMemberLeftOutClearsIt()
    {
        var owner = await PartyAsync();
        AssertEmpty(await GetOkAsync(owner.Client));
        Assert.Null(await RowAsync(_factory, owner.Sub));

        var first = await PutOkAsync(owner.Client, new { endsAfterMinutes = 10080, lowestValue = 8000, currency = "eur", noLimit = new[] { "highestValue", "highestValue" } });
        Assert.Equal(Members, first.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(10080, first.GetProperty("endsAfterMinutes").GetInt32());
        Assert.Equal(8000m, first.GetProperty("lowestValue").GetDecimal());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("highestValue").ValueKind);
        Assert.Equal("EUR", first.GetProperty("currency").GetString());
        Assert.Equal(["highestValue"], NoLimitOf(first));
        Assert.Equal(1u, first.GetProperty("version").GetUInt32());
        Assert.Equal(first.GetRawText(), (await GetOkAsync(owner.Client)).GetRawText());
        var stored = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal(stored.CreatedAt, stored.UpdatedAt);

        // The whole set replaced: the members left out are cleared.
        var second = await PutOkAsync(owner.Client, new { highestValue = 100, currency = "USD", noLimit = new[] { "lowestValue", "endTime" }, version = 1 });
        Assert.Equal(JsonValueKind.Null, second.GetProperty("endsAfterMinutes").ValueKind);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("lowestValue").ValueKind);
        Assert.Equal(100m, second.GetProperty("highestValue").GetDecimal());
        Assert.Equal(["endTime", "lowestValue"], NoLimitOf(second));
        Assert.Equal(2u, second.GetProperty("version").GetUInt32());
        var again = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal(stored.CreatedAt, again.CreatedAt);
        Assert.True(again.UpdatedAt >= stored.UpdatedAt);

        // An empty body clears every default; the row stays, its version moves.
        var cleared = await PutOkAsync(owner.Client, new { });
        Assert.Equal(3u, cleared.GetProperty("version").GetUInt32());
        Assert.Equal(0, cleared.GetProperty("noLimit").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("currency").ValueKind);
    }

    [Theory]
    [InlineData("""{"lowestValue":5}""", StrategyRules.CurrencyNeeded)]
    [InlineData("""{"lowestValue":50,"highestValue":40,"currency":"USD"}""", StrategyRules.LowestAboveHighest)]
    [InlineData("""{"currency":"EURO"}""", StrategyRules.CurrencyNotThreeLetters)]
    [InlineData("""{"endsAfterMinutes":0}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"endsAfterMinutes":525601}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"noLimit":["currency"]}""", StrategyRules.NoLimitFault)]
    [InlineData("""{"lowestValue":5,"currency":"USD","noLimit":["lowestValue"]}""", StrategyRules.NoLimitFault)]
    [InlineData("""{"latestEndAt":"2031-01-31T10:00:00Z"}""", StrategyRules.LatestEndAtNotOnStrategy)]
    [InlineData("""{"version":-1}""", StrategyRules.VersionNotAWholeNumber)]
    public async Task T62_28_ValidatedAsAnOriginalsDefaults_400_NothingStored(string body, string fault)
    {
        var owner = await PartyAsync();
        using var response = await SendAsync(owner.Client, HttpMethod.Put, Route, body);
        Assert.Equal([fault], await FaultsOfAsync(response));
        Assert.Null(await RowAsync(_factory, owner.Sub));
    }

    [Fact]
    public async Task T62_28_AnOutOfDateVersion_409_WithTheStoredVersion_Version0OnlyWhileThereIsNone()
    {
        var owner = await PartyAsync();
        // Version 0: none saved yet, so it is the version read.
        Assert.Equal(1u, (await PutOkAsync(owner.Client, new { endsAfterMinutes = 60, version = 0 })).GetProperty("version").GetUInt32());
        Assert.Equal(2u, (await PutOkAsync(owner.Client, new { endsAfterMinutes = 61, version = 1 })).GetProperty("version").GetUInt32());

        foreach (var stale in new[] { 0, 1, 3 })
        {
            using var response = await PutAsync(owner.Client, new { endsAfterMinutes = 99, version = stale });
            await AssertErrorAsync(response, HttpStatusCode.Conflict, StrategyDefaultsEndpoints.ChangedByAnother, 2u);
        }

        var row = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal((61, 2u), (row.EndsAfterMinutes, row.Version));

        // No version: the set is replaced whatever the version stored.
        Assert.Equal(3u, (await PutOkAsync(owner.Client, new { endsAfterMinutes = 99 })).GetProperty("version").GetUInt32());
    }

    [Fact]
    public async Task T62_28_TwoFirstWritesAtOnce_APutAndAnAssignmentsSave_BothAnswer200_TheSaveOnlyOnTheRowItRead()
    {
        for (var round = 0; round < 3; round++)
        {
            var owner = await PartyAsync();
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
            var put = PutAsync(owner.Client, new { lowestValue = 10, currency = "USD" });
            var assign = SendAsync(owner.Client, HttpMethod.Put, OnListing(listing),
                JsonSerializer.Serialize(new { strategyId = bare, parameters = new { endsAfterMinutes = 30, noLimit = new[] { "lowestValue", "highestValue" } }, saveAsMyDefaults = true }));
            using var putAnswer = await put;
            using var assignAnswer = await assign;
            Assert.Equal(HttpStatusCode.OK, putAnswer.StatusCode);
            Assert.Equal(HttpStatusCode.OK, assignAnswer.StatusCode);

            // Both committed, one after the other: the version moved twice (the save always has
            // the end time to write, which the PUT never sets). Or the assignment read the
            // profile before the PUT's row was there: its save, conditional on the version read,
            // writes nothing, and its answer says so; the assignment is made either way.
            var row = (await RowAsync(_factory, owner.Sub))!;
            var notSaved = (await JsonOfAsync(assignAnswer, HttpStatusCode.OK)).TryGetProperty("defaultsNotSaved", out var text) ? text.GetString() : null;
            Assert.True(
                (row.Version, notSaved) == (2u, null) || (row.Version, notSaved) == (1u, StrategyParameters.DefaultsChanged),
                $"version {row.Version}, defaultsNotSaved {notSaved}");
        }
    }

    [Fact]
    public async Task T62_28_NoOtherRoutesAnswer_HoldsAnotherParticipantsDefaults()
    {
        var owner = await PartyAsync();
        var other = await PartyAsync();
        await PutOkAsync(owner.Client, new { endsAfterMinutes = 4321, lowestValue = 1234.56, highestValue = 9876.54, currency = "CHF" });

        AssertEmpty(await GetOkAsync(other.Client));

        // Another participant's assignment does not take them, and its refusal names none of them.
        var listing = await ListingTestHarness.CreateIdAsync(other.Client);
        var bare = await CreateIdAsync(other.Client, """{"name":"TEST none"}""");
        using var refused = await SendAsync(other.Client, HttpMethod.Put, OnListing(listing), JsonSerializer.Serialize(new { strategyId = bare }));
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        foreach (var value in new[] { "4321", "1234.56", "9876.54", "CHF" })
            Assert.DoesNotContain(value, text);

        // The owner's own other answers do not carry them either. The listing's answer holds its
        // random ID, which holds "4321" by chance about once in 2,100 runs; the IDs are taken out
        // first (a leak of these values would never be written inside a GUID).
        foreach (var path in new[] { "/strategies", OnListing(await ListingTestHarness.CreateIdAsync(owner.Client)) })
        {
            using var response = await owner.Client.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var shown = TestIds.WithoutGuids(body);
            foreach (var value in new[] { "4321", "1234.56", "9876.54", "CHF" })
                Assert.DoesNotContain(value, shown);
        }
    }

    [Fact]
    public async Task T62_28_APolicyThatDeniesStrategyDefaults_MakesBothRoutes404()
    {
        await using (var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyDefaults)))
        {
            var owner = await ListingTestHarness.RegisterAsync(host, "strategy-owner");
            using (var get = await owner.Client.GetAsync(Route))
                await AssertBare404Async(get);
            using (var put = await PutAsync(owner.Client, new { endsAfterMinutes = 60 }))
                await AssertBare404Async(put);

            // An assignment that asks to save needs Read too (with Read denied the profile would
            // be taken as empty, and the save would overwrite what it holds); one that does not
            // ask is not refused.
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
            var parameters = new { endsAfterMinutes = 30, noLimit = new[] { "lowestValue", "highestValue" } };
            using (var saving = await SendAsync(owner.Client, HttpMethod.Put, OnListing(listing), AttachBody(bare, parameters, saveAsMyDefaults: true)))
                await AssertBare404Async(saving);
            Assert.Empty(await SideRowsAsync(host, owner.Sub, listing));
            using (var plain = await SendAsync(owner.Client, HttpMethod.Put, OnListing(listing), AttachBody(bare, parameters)))
                Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
            Assert.Null(await RowAsync(host, owner.Sub));
        }

        await using (var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Write, FieldClass.StrategyDefaults)))
        {
            var owner = await ListingTestHarness.RegisterAsync(host, "strategy-owner");
            using (var put = await PutAsync(owner.Client, new { endsAfterMinutes = 60 }))
                await AssertBare404Async(put);

            // An assignment that asks to save is refused the same way; one that does not is not.
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
            var parameters = new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } };
            using (var saving = await SendAsync(owner.Client, HttpMethod.Put, OnListing(listing), JsonSerializer.Serialize(new { strategyId = bare, parameters, saveAsMyDefaults = true })))
                await AssertBare404Async(saving);
            using (var plain = await SendAsync(owner.Client, HttpMethod.Put, OnListing(listing), JsonSerializer.Serialize(new { strategyId = bare, parameters })))
                Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
            Assert.Null(await RowAsync(host, owner.Sub));
        }
    }

    [Fact]
    public async Task T62_28_AnAssistantKeyAndItsToken_403_ThePlatformAlone_401_NothingChanged()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformTestSupport.PlatformPartyAsync(host);
        using (var put = await PutAsync(owner.Client, new { endsAfterMinutes = 60 }))
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var assistant = await PlatformTestSupport.CreateBotAsync(host, owner.Sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);

        foreach (var client in new[] { PlatformTestSupport.KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                using (var get = await client.GetAsync(Route))
                    Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (get.StatusCode, await get.Content.ReadAsStringAsync()));
                using (var put = await PutAsync(client, new { endsAfterMinutes = 99 }))
                    Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (put.StatusCode, await put.Content.ReadAsStringAsync()));
            }
        }

        foreach (var (method, body) in new (HttpMethod, object?)[] { (HttpMethod.Get, null), (HttpMethod.Put, new { endsAfterMinutes = 99 }) })
        {
            using var response = await PlatformTestSupport.SignedAsync(host, method, Route, body);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var row = (await RowAsync(host, owner.Sub))!;
        Assert.Equal((60, 1u), (row.EndsAfterMinutes, row.Version));

        // A signed pass acts as its owner.
        var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
        using (var byPass = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Put, Route, new { endsAfterMinutes = 77 }))
            Assert.Equal(HttpStatusCode.OK, byPass.StatusCode);
        Assert.Equal(77, (await RowAsync(host, owner.Sub))!.EndsAfterMinutes);
    }

    // ---- A participant deactivated after sign-in ------------------------------------------------

    // The write matches nothing because the participant is no longer active: 401, also when a
    // version was sent (not 409), and nothing changes.
    [Fact]
    public async Task T62_28_AParticipantDeactivatedAfterSignIn_ThePut_401_EvenWithAVersion_NothingChanged()
    {
        var owner = await PartyAsync();
        await PutOkAsync(owner.Client, new { endsAfterMinutes = 60, version = 0 });
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            await SetActiveAsync(owner.Sub, false);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        foreach (var body in new object[] { new { endsAfterMinutes = 99, version = 1 }, new { endsAfterMinutes = 99 } })
        {
            using var response = await PutAsync(client, body);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            await SetActiveAsync(owner.Sub, true);
        }

        Assert.Equal(2, landed);
        var row = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal((60, 1u), (row.EndsAfterMinutes, row.Version));
    }

    // An assignment whose save matches nothing because the participant is no longer active: 401,
    // and the whole transaction is rolled back: no copy, no profile row. Both a new copy and the
    // same unchanged original attached again.
    [Fact]
    public async Task T62_27_AParticipantDeactivatedAfterSignIn_AnAssignmentThatSaves_401_NothingStored()
    {
        var owner = await PartyAsync();
        var fresh = await ListingTestHarness.CreateIdAsync(owner.Client);
        var copied = await ListingTestHarness.CreateIdAsync(owner.Client);
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        var parameters = new { endsAfterMinutes = 30, noLimit = new[] { "lowestValue", "highestValue" } };
        await AttachOkAsync(owner.Client, OnListing(copied), bare, parameters);
        var kept = Assert.Single(await SideRowsAsync(_factory, owner.Sub, copied)).Id;
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            await SetActiveAsync(owner.Sub, false);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        foreach (var listing in new[] { fresh, copied })
        {
            using var response = await SendAsync(client, HttpMethod.Put, OnListing(listing), AttachBody(bare, parameters, saveAsMyDefaults: true));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            await SetActiveAsync(owner.Sub, true);
        }

        Assert.Equal(2, landed);
        Assert.Empty(await SideRowsAsync(_factory, owner.Sub, fresh));
        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, copied));
        Assert.Equal((kept, (DateTimeOffset?)null), (row.Id, row.DetachedAt));
        Assert.Null(await RowAsync(_factory, owner.Sub));
    }

    // The save is conditional on the profile as the assignment read it: a row made after the read
    // (none read), or changed after it (an older version read), is not written. The assignment is
    // made, the answer says why, the profile stays as the other request left it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T62_27_TheProfileChangedAfterTheAssignmentReadIt_NothingSaved_TheAssignmentMade(bool madeAfterTheRead)
    {
        var owner = await PartyAsync();
        await PutOkAsync(owner.Client, new { lowestValue = 10, currency = "USD" });
        ParticipantStrategyDefaults? read = null;
        if (!madeAfterTheRead)
        {
            read = await RowAsync(_factory, owner.Sub);
            await PutOkAsync(owner.Client, new { lowestValue = 20, currency = "USD" });
        }

        var stored = (await RowAsync(_factory, owner.Sub))!;
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        await using var host = WithDefaultsRead(read);
        using var client = ListingTestHarness.ClientOf(host, owner);

        using var response = await SendAsync(client, HttpMethod.Put, OnListing(listing),
            AttachBody(bare, new { endsAfterMinutes = 30, noLimit = new[] { "lowestValue", "highestValue" } }, saveAsMyDefaults: true));
        var answer = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(StrategyParameters.DefaultsChanged, answer.GetProperty("defaultsNotSaved").GetString());
        Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        var row = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal((stored.EndsAfterMinutes, stored.LowestValue, stored.Currency, stored.NoLimit, stored.Version, stored.UpdatedAt),
            (row.EndsAfterMinutes, row.LowestValue, row.Currency, row.NoLimit, row.Version, row.UpdatedAt));
    }

    [Fact]
    public async Task T62_28_T18CountsThePut_NotTheGet()
    {
        await using var host = new SpeedWebApplicationFactory(SpeedTestSupport.Limits(changes: 120));
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host, secondsLeft: 40);
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var subject = owner.Id.ToString("D");
        async Task<int> CountedAsync()
        {
            var windows = (await SpeedTestSupport.CountersAsync(host, SpeedWindow.ChangesKind)).Where(w => w.Subject == subject).ToList();
            return windows.Count == 0 ? 0 : windows.MaxBy(w => w.WindowStartedAt)!.Count;
        }

        var before = await CountedAsync();
        for (var i = 0; i < 3; i++)
        {
            using var put = await PutAsync(owner.Client, new { endsAfterMinutes = 60 + i });
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        }

        using (var get = await owner.Client.GetAsync(Route))
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(before + 3, await CountedAsync());
    }

    // ---- The field class -----------------------------------------------------------------------

    public static TheoryData<string, bool> Callers() => new()
    {
        { "User", true },
        { "OwnAgent", false },
        { "Stranger", false },
        { "Counterparty", false },
        { "OtherAgent", false },
        { "Unauthenticated", false },
        { "Platform", false },
        { "CoreOwner", false },
    };

    [Theory]
    [MemberData(nameof(Callers))]
    public void T62_28_StrategyDefaults_IsRegistered_TheUserAlone_ReadsWritesAndLists_NeverShared(string caller, bool allowed)
    {
        const string owner = "participant:owner";
        const string other = "participant:other";
        var policy = new FieldPolicy();
        Assert.True(policy.IsRegistered(FieldClass.StrategyDefaults));
        var principal = caller switch
        {
            "User" => FieldPrincipal.User(owner),
            "OwnAgent" => FieldPrincipal.Agent(owner),
            "Stranger" or "Counterparty" => FieldPrincipal.User(other),
            "OtherAgent" => FieldPrincipal.Agent(other),
            "Unauthenticated" => FieldPrincipal.Unauthenticated(),
            "Platform" => FieldPrincipal.Platform("k1"),
            "CoreOwner" => FieldPrincipal.CoreOwner("owner@example.com"),
            _ => throw new ArgumentOutOfRangeException(nameof(caller))
        };
        var resource = caller == "Counterparty"
            ? FieldResourceContext.ForAcceptedNegotiation(owner, other)
            : FieldResourceContext.ForSelfProfile(owner);

        foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List })
            Assert.Equal(allowed, policy.Evaluate(principal, FieldClass.StrategyDefaults, action, resource));
        Assert.False(policy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.ShareOutbound, resource));
    }

    private Task<int> SetActiveAsync(string sub, bool active)
        => ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, active)));

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped: <paramref name="beforeTransaction"/>
    /// runs once the request has signed the caller in and checked the body, just before its
    /// transaction begins.
    /// </summary>
    private WebApplicationFactory<Program> WithUnitOfWork(Func<Task> beforeTransaction)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedEngineUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()),
                beforeTransaction));
        }));

    private sealed class HookedEngineUnitOfWork(IEngineUnitOfWork inner, Func<Task> beforeTransaction) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            await beforeTransaction();
            return await inner.ExecuteAsync(writeAsync, cancellationToken);
        }
    }

    /// <summary>
    /// The same host and store, with the profile read in an assignment answering
    /// <paramref name="read"/> (what a read made before another request's change saw); the
    /// writes go to the store.
    /// </summary>
    private WebApplicationFactory<Program> WithDefaultsRead(ParticipantStrategyDefaults? read)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStrategyDefaultsRepository>();
            services.AddScoped<IStrategyDefaultsRepository>(sp => new EarlierRead(
                new StrategyDefaultsRepository(sp.GetRequiredService<DealowareDbContext>()), read));
        }));

    private sealed class EarlierRead(IStrategyDefaultsRepository inner, ParticipantStrategyDefaults? read) : IStrategyDefaultsRepository
    {
        public Task<ParticipantStrategyDefaults?> GetAsync(string sub, CancellationToken cancellationToken = default)
            => Task.FromResult(read);

        public Task<int> SaveAsync(string sub, ParameterDefaults values, ParameterColumns columns, uint readVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
            => inner.SaveAsync(sub, values, columns, readVersion, now, cancellationToken);

        public Task<int> ReplaceAsync(string sub, ParameterDefaults values, uint? expectedVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
            => inner.ReplaceAsync(sub, values, expectedVersion, now, cancellationToken);

        public Task<bool> IsActiveAsync(string sub, CancellationToken cancellationToken = default)
            => inner.IsActiveAsync(sub, cancellationToken);
    }

    private WebApplicationFactory<Program> WithPolicy(IFieldPolicy policy)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton(policy);
        }));
}
