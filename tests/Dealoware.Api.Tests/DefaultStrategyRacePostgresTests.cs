using System.Net;
using Dealoware.Api.Doorway;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

public sealed class DefaultStrategyRaceHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_default_strategy_races";
}

/// <summary>
/// T63f (T63 task document 2.15; T63-24): the default copies' races on PostgreSQL, whose row locks
/// put the writers of one negotiation in a line. A race whose order decides the outcome has a
/// form with the order forced (the first request's transaction holds the negotiation's row when
/// the second starts, and the second is seen to wait on it); a race of reads made in one
/// statement is sent together several times over, and each outcome is one committed state. The
/// class has a PostgreSQL database of its own; the PostgreSQL CI job runs it by its name.
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyRacePostgresTests : IClassFixture<DefaultStrategyRaceHost>
{
    private const int Rounds = 5;

    private readonly DefaultStrategyRaceHost _host;

    public DefaultStrategyRacePostgresTests(DefaultStrategyRaceHost host)
    {
        _host = host;
    }

    /// <summary>
    /// The engine with each request's transactions hooked: <paramref name="written"/> runs with the
    /// transaction's number in the request (1, 2, ...) after its writes, before its commit.
    /// </summary>
    private WebApplicationFactory<Program> Hooked(Func<int, Task> written)
        => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedUnitOfWork(new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), written));
        }));

    private sealed class HookedUnitOfWork(IEngineUnitOfWork inner, Func<int, Task> written) : IEngineUnitOfWork
    {
        private int _calls;

        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _calls);
            return inner.ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    if (write)
                        await written(call);
                    return write;
                },
                cancellationToken);
        }
    }

    private Task WaitsOnTheRowAsync() => ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_host);

    private static async Task<(HttpStatusCode Status, string Body)> AnswerOf(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<List<AttachedStrategy>> LiveAsync(string sub, Guid negotiation)
        => ReadAsync(_host, db => db.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == sub && a.TargetId == negotiation && a.DetachedAt == null)
            .ToListAsync());

    // ---- A detach against a doorway place ----------------------------------------------------------

    // The detach first: the place waits on the negotiation's row, then reads the default copy the
    // detach made (its prices not set): refused notSet, never noCopy.
    [PostgresOnlyFact]
    public async Task T63_24_ADetachFirst_ThePlaceWaits_ThenMeetsTheDefaultCopy_NotSet_NeverNoCopy()
    {
        var deal = await DealAsync(_host);
        Task<(HttpStatusCode, string)>? place = null;
        await using var hooked = Hooked(async call =>
        {
            if (call == 1 && place is null)
            {
                place = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m)));
                await WaitsOnTheRowAsync();
                Assert.False(place.IsCompleted);
            }
        });

        using (var client = ListingTestHarness.ClientOf(hooked, deal.Buyer.Person))
        using (var detach = await DetachAsync(client, OnNegotiation(deal.Negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        Assert.NotNull(place);
        var (status, body) = await place;
        Assert.True(status == HttpStatusCode.Forbidden, body);
        Assert.Contains($"\"reason\":\"{DoorwayRefusals.NotSetReason}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(DoorwayRefusals.NoCopyReason, body, StringComparison.Ordinal);
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await LiveAsync(deal.Buyer.Sub, deal.Negotiation)).DefaultKind);
        Assert.Empty(await ListingTestHarness.ReadAsync(_host, db => db.Offers.Where(o => o.NegotiationId == deal.Negotiation).ToListAsync()));
    }

    // The place first: the detach waits, the place is judged against the copy it read and made;
    // then the detach gives the default copy.
    [PostgresOnlyFact]
    public async Task T63_24_APlaceFirst_TheDetachWaits_ThePlaceMade_ThenTheDefaultCopy()
    {
        var deal = await DealAsync(_host);
        Task<(HttpStatusCode, string)>? detach = null;
        await using var hooked = Hooked(async call =>
        {
            if (call == 1 && detach is null)
            {
                detach = AnswerOf(DetachAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation)));
                await WaitsOnTheRowAsync();
                Assert.False(detach.IsCompleted);
            }
        });

        using var assistant = hooked.CreateClient();
        assistant.DefaultRequestHeaders.Add("Authorization", $"ApiKey {deal.Buyer.AssistantKey}");
        var placed = OfferIdOf(await MoveOkAsync(assistant, "create_offer", Place(deal.Negotiation, 400m)));

        Assert.NotNull(detach);
        Assert.Equal(HttpStatusCode.NoContent, (await detach).Item1);
        Assert.NotEqual(Guid.Empty, placed);
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await LiveAsync(deal.Buyer.Sub, deal.Negotiation)).DefaultKind);
    }

    // ---- A detach against the fill -------------------------------------------------------------------

    // They queue on the negotiation's row: the detach first, the fill then finds the default copy
    // the detach made and adds none.
    [PostgresOnlyFact]
    public async Task T63_24_ADetachAgainstTheFill_TheFillWaits_ThenAddsNone_OneDefaultCopy()
    {
        var deal = await DealAsync(_host);
        await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.StrategyDefaultsGiven, false)));
        Task<DefaultStrategyFillResult>? fill = null;
        await using var hooked = Hooked(async call =>
        {
            if (call == 1 && fill is null)
            {
                fill = Task.Run(async () =>
                {
                    using var scope = _host.Services.CreateScope();
                    return await DefaultStrategyFill.RunAsync(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), full: false);
                });
                await WaitsOnTheRowAsync();
                Assert.False(fill.IsCompleted);
            }
        });

        using (var client = ListingTestHarness.ClientOf(hooked, deal.Buyer.Person))
        using (var detach = await DetachAsync(client, OnNegotiation(deal.Negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        Assert.NotNull(fill);
        Assert.Equal(0, (await fill).Copies);
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await LiveAsync(deal.Buyer.Sub, deal.Negotiation)).DefaultKind);
        Assert.Single(await LiveAsync(deal.Owner.Sub, deal.Negotiation));
        Assert.True(await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == deal.Negotiation).Select(n => n.StrategyDefaultsGiven).SingleAsync()));
    }

    // ---- A PATCH of a not-set copy against a doorway place --------------------------------------------

    // The PATCH first: the place waits, then is judged against the values the PATCH filled in.
    [PostgresOnlyFact]
    public async Task T63_24_APatchFillingThePricesFirst_ThePlaceWaits_ThenJudgedAgainstTheValues()
    {
        var deal = await DealAsync(_host);
        var buyers = await StartDefaultOfAsync(deal);
        Task<(HttpStatusCode, string)>? place = null;
        await using var hooked = Hooked(async call =>
        {
            if (call == 1 && place is null)
            {
                place = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m)));
                await WaitsOnTheRowAsync();
                Assert.False(place.IsCompleted);
            }
        });

        using (var client = ListingTestHarness.ClientOf(hooked, deal.Buyer.Person))
        using (var patch = await EditCopyAsync(client, OnNegotiation(deal.Negotiation), $$"""{"guardrails":{"lowestValue":100,"highestValue":900,"currency":"USD"},"version":{{buyers.Version}}}"""))
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        Assert.NotNull(place);
        var (status, body) = await place;
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.DoesNotContain(DoorwayRefusals.NotSetReason, body, StringComparison.Ordinal);
        Assert.Single(await ListingTestHarness.ReadAsync(_host, db => db.Offers.Where(o => o.NegotiationId == deal.Negotiation).ToListAsync()));
    }

    // Together, several times: the place before the fill-in is refused notSet; after it, made.
    [PostgresOnlyFact]
    public async Task T63_24_APatchAndAPlaceTogether_EachOutcomeOneOrder()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_host);
            var buyers = await StartDefaultOfAsync(deal);
            var patch = AnswerOf(EditCopyAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation), $$"""{"guardrails":{"lowestValue":100,"highestValue":900,"currency":"USD"},"version":{{buyers.Version}}}"""));
            var place = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m)));
            var (patchStatus, patchBody) = await patch;
            var (placeStatus, placeBody) = await place;

            Assert.True(patchStatus == HttpStatusCode.OK, patchBody);
            var offers = await ListingTestHarness.ReadAsync(_host, db => db.Offers.CountAsync(o => o.NegotiationId == deal.Negotiation));
            if (placeStatus == HttpStatusCode.Forbidden)
            {
                Assert.Contains($"\"reason\":\"{DoorwayRefusals.NotSetReason}\"", placeBody, StringComparison.Ordinal);
                Assert.Equal(0, offers);
            }
            else
            {
                Assert.True(placeStatus == HttpStatusCode.OK, placeBody);
                Assert.Equal(1, offers);
            }
            Assert.DoesNotContain(DoorwayRefusals.NoCopyReason, placeBody, StringComparison.Ordinal);
        }
    }

    private const int Prices = StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit;

    /// <summary>
    /// The buyer's side set to its platform default copy, as the start gives it (prices not set):
    /// its copy detached by the person, so the detach gives the default. The live copy.
    /// </summary>
    private async Task<AttachedStrategy> StartDefaultOfAsync(Deal deal)
    {
        using (var detach = await DetachAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        var live = Assert.Single(await LiveAsync(deal.Buyer.Sub, deal.Negotiation));
        Assert.Equal((StrategyDefaultKind.Platform, Prices), (live.DefaultKind, live.NotSet));
        return live;
    }

    // ---- The mark, the delete and the start ------------------------------------------------------------

    // A start against the delete of the seller's marked original, and a mark against a start: the
    // start reads the mark and its original in one statement, so the seller's copy is one
    // committed state: the own default as marked, or the platform's.
    [PostgresOnlyFact]
    public async Task T63_24_AStartAgainstTheDeleteOfTheMarkedOriginal_AndAMarkAgainstAStart_OneCommittedState()
    {
        for (var round = 0; round < Rounds; round++)
        {
            foreach (var deleting in new[] { true, false })
            {
                var seller = await PartyAsync(_host, "seller");
                var buyer = await PartyAsync(_host, "buyer");
                var original = await CreateIdAsync(seller.Client, """{"name":"TEST own default","strategyBody":"Hold firm."}""");
                if (deleting)
                {
                    using var mark = await SendAsync(seller.Client, HttpMethod.Put, $"/strategies/{original}/default");
                    Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
                }

                var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
                var change = deleting
                    ? AnswerOf(seller.Client.DeleteAsync($"/strategies/{original}"))
                    : AnswerOf(SendAsync(seller.Client, HttpMethod.Put, $"/strategies/{original}/default"));
                var start = AnswerOf(NegotiationStartHelper.StartAsync(buyer.Client, listing));
                var (changeStatus, changeBody) = await change;
                var (startStatus, startBody) = await start;

                Assert.True(changeStatus == (deleting ? HttpStatusCode.NoContent : HttpStatusCode.OK), changeBody);
                Assert.True(startStatus == HttpStatusCode.Created, startBody);
                var negotiation = System.Text.Json.JsonDocument.Parse(startBody).RootElement.GetProperty("id").GetGuid();
                var copy = Assert.Single(await LiveAsync(seller.Sub, negotiation));
                if (copy.DefaultKind == StrategyDefaultKind.Own)
                    Assert.Equal((original, "TEST own default", "Hold firm."), (copy.SourceStrategyId, copy.Name, copy.StrategyBody));
                else
                    Assert.Equal(StrategyDefaultKind.Platform, copy.DefaultKind);
            }
        }
    }

    // A mark against a delete of the same original: both take the original's row first; never a
    // mark on a deleted original.
    [PostgresOnlyFact]
    public async Task T63_24_AMarkAgainstTheDeleteOfTheSameOriginal_NeverAMarkOnADeletedOne()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var person = await PartyAsync(_host, "person");
            var original = await CreateIdAsync(person.Client, """{"name":"TEST marked or deleted"}""");
            var mark = AnswerOf(SendAsync(person.Client, HttpMethod.Put, $"/strategies/{original}/default"));
            var delete = AnswerOf(person.Client.DeleteAsync($"/strategies/{original}"));
            var (markStatus, markBody) = await mark;
            var (deleteStatus, deleteBody) = await delete;

            Assert.True(deleteStatus == HttpStatusCode.NoContent, deleteBody);
            Assert.True(markStatus is HttpStatusCode.OK or HttpStatusCode.NotFound, markBody);
            var marked = await StrategyTestSupport.ReadAsync(_host, db => (
                    from c in db.ParticipantDefaultChoices.AsNoTracking()
                    join p in db.Participants on c.ParticipantId equals p.Id
                    where p.Sub == person.Sub
                    select c.DefaultStrategyId)
                .SingleOrDefaultAsync());
            Assert.Null(marked);
        }
    }
}
