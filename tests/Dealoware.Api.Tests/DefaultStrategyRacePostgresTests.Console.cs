using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63f (T63 task document 2.5, 2.15; T63-24): the console's races on the platform defaults, on
/// PostgreSQL. Every console write holds its type's built-in row first (a create: <c>other</c>'s,
/// then its own type's), so writes of one type, and any two creates, queue on one fixed row. Each
/// race in both orders, forced (the first request's transaction holds its rows when the second
/// starts, and the second is seen to wait on them), and together several times over. Two in-use
/// choices of one type at once are T63c's (<c>AdminPlatformDefaultsTests</c>,
/// <c>T63_17_TwoInUseChoicesOfOneType_AtOnce</c>). The rows are this host's, shared with the
/// engine's races of this class, so each test starts from the five seeded built-ins and leaves
/// them so.
/// </summary>
public partial class DefaultStrategyRacePostgresTests
{
    private const string ConsoleBase = AdminPlatformDefaultsEndpoints.BasePath;

    // ---- An in-use choice against a delete of its row ------------------------------------------

    // The delete first: the choice waits on the type's built-in row, then finds its row deleted:
    // 404. The built-in stays in use.
    [PostgresOnlyFact]
    public async Task T63_24_Console_ADeleteFirst_TheInUseChoiceOfItsRowWaits_Then404_TheTypeKeepsItsRowInUse()
    {
        await ResetPlatformDefaultsAsync();
        try
        {
            var session = await ListingTestHarness.AdminSessionAsync(_host);
            var row = await CreateDefaultAsync(session, NegotiationTypes.Exchange, "TEST exchange choice");
            var tag = await DefaultETagAsync(session, row);
            var token = await IntentAsync(session, row);
            Task<(HttpStatusCode, string)>? choice = null;
            await using var hooked = NegotiationDealHelper.WithAdminAfterClaim(_host, async () =>
            {
                choice = AnswerOf(ChooseAsync(_host, session, row, tag));
                await WaitsOnTheRowAsync();
                Assert.False(choice.IsCompleted);
            });

            var (deleteStatus, deleteBody) = await AnswerOf(DeleteDefaultAsync(hooked, session, row, token));
            Assert.True(deleteStatus == HttpStatusCode.NoContent, deleteBody);
            Assert.NotNull(choice);
            var (choiceStatus, choiceBody) = await choice;
            Assert.True(choiceStatus == HttpStatusCode.NotFound, choiceBody);

            var stored = await DefaultRowAsync(row);
            Assert.Equal((false, true), (stored.InUse, stored.DeletedAt is not null));
            Assert.Equal(PlatformDefaultBuiltIns.ExchangeId, await InUseOfAsync(NegotiationTypes.Exchange));
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // The choice first: the delete waits on the type's built-in row, then finds the row in use:
    // 409 with its sentence. The row stays, in use; the built-in no longer is.
    [PostgresOnlyFact]
    public async Task T63_24_Console_AnInUseChoiceFirst_TheDeleteOfItsRowWaits_Then409InUse_TheRowStays()
    {
        await ResetPlatformDefaultsAsync();
        try
        {
            var session = await ListingTestHarness.AdminSessionAsync(_host);
            var row = await CreateDefaultAsync(session, NegotiationTypes.Exchange, "TEST exchange choice");
            var tag = await DefaultETagAsync(session, row);
            var token = await IntentAsync(session, row);
            Task<(HttpStatusCode, string)>? delete = null;
            await using var hooked = NegotiationDealHelper.WithAdminAfterClaim(_host, async () =>
            {
                delete = AnswerOf(DeleteDefaultAsync(_host, session, row, token));
                await WaitsOnTheRowAsync();
                Assert.False(delete.IsCompleted);
            });

            var (choiceStatus, choiceBody) = await AnswerOf(ChooseAsync(hooked, session, row, tag));
            Assert.True(choiceStatus == HttpStatusCode.OK, choiceBody);
            Assert.NotNull(delete);
            var (deleteStatus, deleteBody) = await delete;
            AssertInUseRefusal(deleteStatus, deleteBody);

            var stored = await DefaultRowAsync(row);
            Assert.Equal((true, (DateTimeOffset?)null), (stored.InUse, stored.DeletedAt));
            Assert.Equal(row, await InUseOfAsync(NegotiationTypes.Exchange));
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // Together, several times: one order or the other as a whole, and the type always keeps
    // exactly one row in use.
    [PostgresOnlyFact]
    public async Task T63_24_Console_AnInUseChoiceAndADeleteOfItsRow_Together_OneOrderOrTheOther()
    {
        await ResetPlatformDefaultsAsync();
        try
        {
            var session = await ListingTestHarness.AdminSessionAsync(_host);
            for (var round = 0; round < Rounds; round++)
            {
                var row = await CreateDefaultAsync(session, NegotiationTypes.Rental, $"TEST rental choice {round}");
                var tag = await DefaultETagAsync(session, row);
                var token = await IntentAsync(session, row);
                var before = await InUseOfAsync(NegotiationTypes.Rental);

                var choice = AnswerOf(Task.Run(() => ChooseAsync(_host, session, row, tag)));
                var delete = AnswerOf(Task.Run(() => DeleteDefaultAsync(_host, session, row, token)));
                var (choiceStatus, choiceBody) = await choice;
                var (deleteStatus, deleteBody) = await delete;

                var stored = await DefaultRowAsync(row);
                if (choiceStatus == HttpStatusCode.OK)
                {
                    // The choice first: the delete is refused, the row in use.
                    AssertInUseRefusal(deleteStatus, deleteBody);
                    Assert.Equal((true, (DateTimeOffset?)null), (stored.InUse, stored.DeletedAt));
                    Assert.Equal(row, await InUseOfAsync(NegotiationTypes.Rental));
                }
                else
                {
                    // The delete first: the choice finds the row gone.
                    Assert.True(choiceStatus == HttpStatusCode.NotFound, choiceBody);
                    Assert.True(deleteStatus == HttpStatusCode.NoContent, deleteBody);
                    Assert.Equal((false, true), (stored.InUse, stored.DeletedAt is not null));
                    Assert.Equal(before, await InUseOfAsync(NegotiationTypes.Rental));
                }
            }
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // ---- Two deletes in one type -----------------------------------------------------------------

    // The first delete holds the type's built-in row; the second waits on it, then deletes its own
    // row. Both 204, and the row in use is never deleted: the type keeps it. (The two deletes are
    // alike, so either order forced is this one.)
    [PostgresOnlyFact]
    public async Task T63_24_Console_TwoDeletesInOneType_TheSecondWaits_Both204_TheRowInUseRemains()
    {
        await ResetPlatformDefaultsAsync();
        try
        {
            var session = await ListingTestHarness.AdminSessionAsync(_host);
            var first = await CreateDefaultAsync(session, NegotiationTypes.Service, "TEST service one");
            var second = await CreateDefaultAsync(session, NegotiationTypes.Service, "TEST service two");
            var firstToken = await IntentAsync(session, first);
            var secondToken = await IntentAsync(session, second);
            Task<(HttpStatusCode, string)>? waiting = null;
            await using var hooked = NegotiationDealHelper.WithAdminAfterClaim(_host, async () =>
            {
                waiting = AnswerOf(DeleteDefaultAsync(_host, session, second, secondToken));
                await WaitsOnTheRowAsync();
                Assert.False(waiting.IsCompleted);
            });

            var (firstStatus, firstBody) = await AnswerOf(DeleteDefaultAsync(hooked, session, first, firstToken));
            Assert.True(firstStatus == HttpStatusCode.NoContent, firstBody);
            Assert.NotNull(waiting);
            var (secondStatus, secondBody) = await waiting;
            Assert.True(secondStatus == HttpStatusCode.NoContent, secondBody);

            await AssertOnlyTheBuiltInLiveAsync(NegotiationTypes.Service, PlatformDefaultBuiltIns.ServiceId);
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // Together, several times: both 204, and after each round the row in use remains, the only
    // live row of its type.
    [PostgresOnlyFact]
    public async Task T63_24_Console_TwoDeletesInOneType_Together_Both204_TheRowInUseRemains()
    {
        await ResetPlatformDefaultsAsync();
        try
        {
            var session = await ListingTestHarness.AdminSessionAsync(_host);
            for (var round = 0; round < Rounds; round++)
            {
                var first = await CreateDefaultAsync(session, NegotiationTypes.Service, $"TEST service one {round}");
                var second = await CreateDefaultAsync(session, NegotiationTypes.Service, $"TEST service two {round}");
                var firstToken = await IntentAsync(session, first);
                var secondToken = await IntentAsync(session, second);

                var answers = await Task.WhenAll(
                    AnswerOf(Task.Run(() => DeleteDefaultAsync(_host, session, first, firstToken))),
                    AnswerOf(Task.Run(() => DeleteDefaultAsync(_host, session, second, secondToken))));

                foreach (var (status, body) in answers)
                    Assert.True(status == HttpStatusCode.NoContent, body);
                await AssertOnlyTheBuiltInLiveAsync(NegotiationTypes.Service, PlatformDefaultBuiltIns.ServiceId);
            }
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // ---- Two creates of different types at 99 rows ---------------------------------------------

    // The first create holds other's built-in row, then its own type's, and counts 99; the second,
    // of another type, waits on other's row, then counts 100: 409 with the cap's sentence. Both
    // orders of the two types. 100 live rows, never 101 (CB-23, SEC-11).
    [PostgresOnlyFact]
    public async Task T63_24_Console_TwoCreatesOfDifferentTypesAt99Rows_TheSecondWaits_One201_One409_BothOrders()
    {
        try
        {
            foreach (var (firstType, secondType) in new[] { (NegotiationTypes.Sale, NegotiationTypes.Rental), (NegotiationTypes.Rental, NegotiationTypes.Sale) })
            {
                await ResetPlatformDefaultsAsync();
                await FillDefaultsToAsync(PlatformDefaultStrategy.MaxLive - 1);
                var session = await ListingTestHarness.AdminSessionAsync(_host);
                Task<(HttpStatusCode, string)>? waiting = null;
                await using var hooked = NegotiationDealHelper.WithAdminAfterClaim(_host, async () =>
                {
                    waiting = AnswerOf(PostDefaultAsync(_host, session, secondType, "TEST second create"));
                    await WaitsOnTheRowAsync();
                    Assert.False(waiting.IsCompleted);
                });

                var (firstStatus, firstBody) = await AnswerOf(PostDefaultAsync(hooked, session, firstType, "TEST first create"));
                Assert.True(firstStatus == HttpStatusCode.Created, firstBody);
                Assert.NotNull(waiting);
                var (secondStatus, secondBody) = await waiting;
                AssertTooMany(secondStatus, secondBody);

                Assert.Equal(PlatformDefaultStrategy.MaxLive, await LiveDefaultsAsync());
                var made = await ReadAsync(_host, db => db.PlatformDefaultStrategies.AsNoTracking()
                    .Where(p => p.Name == "TEST first create" || p.Name == "TEST second create")
                    .Select(p => p.NegotiationType)
                    .ToListAsync());
                Assert.Equal([firstType], made);
            }
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // Together, several times: exactly one 201 and one 409, and 100 live rows.
    [PostgresOnlyFact]
    public async Task T63_24_Console_TwoCreatesOfDifferentTypesAt99Rows_Together_One201_One409()
    {
        try
        {
            for (var round = 0; round < Rounds; round++)
            {
                await ResetPlatformDefaultsAsync();
                await FillDefaultsToAsync(PlatformDefaultStrategy.MaxLive - 1);
                var session = await ListingTestHarness.AdminSessionAsync(_host);

                var answers = await Task.WhenAll(
                    AnswerOf(Task.Run(() => PostDefaultAsync(_host, session, NegotiationTypes.Exchange, "TEST exchange create"))),
                    AnswerOf(Task.Run(() => PostDefaultAsync(_host, session, NegotiationTypes.Other, "TEST other create"))));

                Assert.Single(answers, a => a.Status == HttpStatusCode.Created);
                var refused = Assert.Single(answers, a => a.Status != HttpStatusCode.Created);
                AssertTooMany(refused.Status, refused.Body);
                Assert.Equal(PlatformDefaultStrategy.MaxLive, await LiveDefaultsAsync());
            }
        }
        finally
        {
            await ResetPlatformDefaultsAsync();
        }
    }

    // ---- The console's harness ---------------------------------------------------------------------

    /// <summary>The five built-ins as the seed writes them, and no other row.</summary>
    private async Task ResetPlatformDefaultsAsync()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await db.PlatformDefaultStrategies.ExecuteDeleteAsync();
        var seeded = await PlatformDefaultSeed.RunAsync(db, scope.ServiceProvider.GetRequiredService<FakeAdminClock>().UtcNow);
        Assert.Equal(PlatformDefaultBuiltIns.All.Count, seeded.Inserted);
    }

    /// <summary>Rows not in use added, of every type in turn, until <paramref name="live"/> rows are not deleted.</summary>
    private async Task FillDefaultsToAsync(int live)
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<FakeAdminClock>().UtcNow;
        var count = await db.PlatformDefaultStrategies.CountAsync(p => p.DeletedAt == null);
        for (var i = count; i < live; i++)
        {
            db.PlatformDefaultStrategies.Add(PlatformDefaultStrategy.Create(
                Guid.NewGuid(), NegotiationTypes.All[i % NegotiationTypes.All.Count], $"Filler {i}", "Filler guidance.",
                maxRounds: null, acceptedTermsJson: null, stricterAfterDeal: false, endsAfterMinutes: 60, now));
        }

        await db.SaveChangesAsync();
        Assert.Equal(live, await db.PlatformDefaultStrategies.CountAsync(p => p.DeletedAt == null));
    }

    private Task<int> LiveDefaultsAsync()
        => ReadAsync(_host, db => db.PlatformDefaultStrategies.CountAsync(p => p.DeletedAt == null));

    private Task<PlatformDefaultStrategy> DefaultRowAsync(Guid id)
        => ReadAsync(_host, db => db.PlatformDefaultStrategies.AsNoTracking().SingleAsync(p => p.Id == id));

    /// <summary>The type's one live row in use (there is never none, never two).</summary>
    private async Task<Guid> InUseOfAsync(string type)
    {
        var inUse = await ReadAsync(_host, db => db.PlatformDefaultStrategies.AsNoTracking()
            .Where(p => p.NegotiationType == type && p.InUse && p.DeletedAt == null)
            .Select(p => p.Id)
            .ToListAsync());
        return Assert.Single(inUse);
    }

    /// <summary>The type's only live row is its built-in, in use.</summary>
    private async Task AssertOnlyTheBuiltInLiveAsync(string type, Guid builtIn)
    {
        var live = await ReadAsync(_host, db => db.PlatformDefaultStrategies.AsNoTracking()
            .Where(p => p.NegotiationType == type && p.DeletedAt == null)
            .ToListAsync());
        var row = Assert.Single(live);
        Assert.Equal((builtIn, true), (row.Id, row.InUse));
    }

    private static Task<HttpResponseMessage> PostDefaultAsync(WebApplicationFactory<Program> host, Guid session, string type, string name)
        => ListingTestHarness.AdminSendAsync(host, HttpMethod.Post, ConsoleBase, session, JsonSerializer.Serialize(new
        {
            type,
            name,
            strategyBody = "Agree one point at a time.",
            guardrails = new { endsAfterMinutes = 1_440 }
        }));

    private async Task<Guid> CreateDefaultAsync(Guid session, string type, string name)
    {
        var (status, body) = await AnswerOf(PostDefaultAsync(_host, session, type, name));
        Assert.True(status == HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    private Task<string> DefaultETagAsync(Guid session, Guid id)
        => NegotiationDealHelper.AdminETagOfAsync(_host, session, $"{ConsoleBase}/{id:D}");

    private static Task<HttpResponseMessage> ChooseAsync(WebApplicationFactory<Program> host, Guid session, Guid id, string tag)
        => ListingTestHarness.AdminSendAsync(host, HttpMethod.Patch, $"{ConsoleBase}/{id:D}", session, """{"inUse":true}""", tag);

    private async Task<string> IntentAsync(Guid session, Guid id)
    {
        var (status, body) = await AnswerOf(ListingTestHarness.AdminSendAsync(_host, HttpMethod.Post, $"{ConsoleBase}/{id:D}/delete-intent", session));
        Assert.True(status == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("confirmToken").GetString()!;
    }

    private static Task<HttpResponseMessage> DeleteDefaultAsync(WebApplicationFactory<Program> host, Guid session, Guid id, string token)
        => ListingTestHarness.AdminSendAsync(host, HttpMethod.Delete, $"{ConsoleBase}/{id:D}", session,
            headers: new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });

    private static void AssertInUseRefusal(HttpStatusCode status, string body)
    {
        Assert.True(status == HttpStatusCode.Conflict, body);
        Assert.Equal(PlatformDefaultRules.InUseCannotBeDeleted, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }

    private static void AssertTooMany(HttpStatusCode status, string body)
    {
        Assert.True(status == HttpStatusCode.Conflict, body);
        Assert.Equal(PlatformDefaultRules.TooMany, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }
}
