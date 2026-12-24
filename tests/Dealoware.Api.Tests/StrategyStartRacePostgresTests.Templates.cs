using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Strategies;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62c (task document 2.8, "Save as template against a create or another save, at 99
/// originals"): saves as template and creates race for the 100th original. They queue on the
/// participant's row, so exactly one is made and the others see 100: 409. PostgreSQL only. T62-19.
/// </summary>
public partial class StrategyStartRacePostgresTests
{
    /// <summary>The parameters of the listing copy saved: <see cref="Before"/> holds no price, so both bounds have no limit.</summary>
    private static readonly object TemplateParameters = new { endsAfterMinutes = 60, noLimit = new[] { "lowestValue", "highestValue" } };

    // The order forced: at 99 originals, a save holds the participant's row, counted and added
    // inside its transaction, when a create and another save start; both are seen waiting on the
    // row, and when the first commits each counts 100: 409.
    [PostgresOnlyFact]
    public async Task T62_19_PostgresOrdered_TheFirstSaveHoldsTheRow_ACreateAndASaveWait_Then409()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-template-race");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, Before), TemplateParameters);
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 2);
        var path = OnListing(listing) + "/template";
        Task<HttpResponseMessage>? create = null;
        Task<HttpResponseMessage>? save = null;
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, NegotiationDealHelper.PostEndingWith("/strategy/template"), afterWrite: async () =>
        {
            create = PostAsync(owner.Client, """{"name":"TEST create"}""");
            save = SendAsync(owner.Client, HttpMethod.Post, path, """{"name":"TEST second save"}""");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory, atLeast: 2);
            Assert.False(create.IsCompleted);
            Assert.False(save.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var first = await SendAsync(client, HttpMethod.Post, path, """{"name":"TEST first save"}"""))
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        Assert.NotNull(create);
        Assert.NotNull(save);
        foreach (var waited in new[] { await create, await save })
        {
            using (waited)
                await AssertErrorAsync(waited, HttpStatusCode.Conflict, StrategyEndpoints.TooMany);
        }

        Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
    }

    [PostgresOnlyFact]
    public async Task T62_19_FiveSavesAndCreatesAtOnce_At99_ExactlyOneMade_Four409()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-template-race");
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "strategy-template-race-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, Before), TemplateParameters);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 2);
        Assert.Equal(StrategyRules.MaxPerParticipant - 1, await KeptCountAsync(_factory, owner.Sub));

        var requests = new Func<Task<HttpResponseMessage>>[]
        {
            () => SendAsync(owner.Client, HttpMethod.Post, OnListing(listing) + "/template", """{"name":"TEST save 0"}"""),
            () => SendAsync(owner.Client, HttpMethod.Post, OnNegotiation(negotiation) + "/template", """{"name":"TEST save 1"}"""),
            () => SendAsync(owner.Client, HttpMethod.Post, OnListing(listing) + "/template", null),
            () => PostAsync(owner.Client, JsonSerializer.Serialize(new { name = "TEST create 0" })),
            () => PostAsync(owner.Client, JsonSerializer.Serialize(new { name = "TEST create 1" })),
        };
        var answers = await Task.WhenAll(requests.Select(r => Task.Run(r)));
        try
        {
            var codes = answers.Select(a => a.StatusCode).ToArray();
            Assert.Single(codes, HttpStatusCode.Created);
            Assert.Equal(4, codes.Count(c => c == HttpStatusCode.Conflict));
            foreach (var refused in answers.Where(a => a.StatusCode == HttpStatusCode.Conflict))
                await AssertErrorAsync(refused, HttpStatusCode.Conflict, StrategyEndpoints.TooMany);
            Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
        }
        finally
        {
            foreach (var answer in answers)
                answer.Dispose();
        }
    }
}
