using System.Net;
using System.Text.Json;
using Dealoware.Domain.Strategies;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21a (task document 2.8, 3.2): requests on one original at the same moment. Both live, so the
/// second waits on the first's row; these need row locks, so they run on PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs this class by its name.
/// T21-25 (originals) and T21-26; the copies' part of T21-25 comes with T21b.
/// </summary>
[Collection("WebAppTests")]
public class StrategyRacePostgresTests
{
    private const int Rounds = 5;

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private static string Guardrails(decimal lowest, decimal highest) =>
        "{\"guardrails\":{\"lowestValue\":" + lowest + ",\"highestValue\":" + highest + ",\"currency\":\"USD\"},\"version\":0}";

    // ---- T21-25 (originals) -------------------------------------------------------------------

    // Both read version 0: one raises the lowest to 90, the other lowers the highest to 50, below
    // the first one's lowest. One is made, the other is told the original changed; the stored set
    // is exactly the winner's, never 90 to 50.
    [PostgresOnlyFact]
    public async Task T21_25_TwoPatchesFromTheSameVersion_Together_One200_One409_TheStoredSetIsTheWinners()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-race");
        for (var round = 0; round < Rounds; round++)
        {
            var id = await CreateIdAsync(owner.Client, """{"name":"TEST race","guardrails":{"lowestValue":10,"highestValue":100,"currency":"USD"}}""");
            var raise = Guardrails(90, 100);
            var lower = Guardrails(10, 50);

            var answers = await Task.WhenAll(PatchAsync(owner.Client, id, raise), PatchAsync(owner.Client, id, lower));
            try
            {
                var codes = answers.Select(a => a.StatusCode).ToArray();
                Assert.Single(codes, HttpStatusCode.OK);
                Assert.Single(codes, HttpStatusCode.Conflict);

                var winner = answers.Single(a => a.StatusCode == HttpStatusCode.OK);
                var won = await JsonOfAsync(winner, HttpStatusCode.OK);
                var lost = await JsonOfAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict);
                Assert.Equal(1u, won.GetProperty("version").GetUInt32());
                Assert.Equal(1u, lost.GetProperty("version").GetUInt32());

                var wonGuardrails = won.GetProperty("guardrails");
                var expected = (wonGuardrails.GetProperty("lowestValue").GetDecimal(), wonGuardrails.GetProperty("highestValue").GetDecimal());
                Assert.Contains(expected, new[] { (90m, 100m), (10m, 50m) });

                var stored = await StoredAsync(_factory, id);
                Assert.NotNull(stored);
                Assert.Equal(1u, stored.Version);
                Assert.Equal(expected, (stored.LowestValue!.Value, stored.HighestValue!.Value));
                Assert.Equal("USD", stored.Currency);
                Assert.True(stored.LowestValue <= stored.HighestValue);

                var read = await GetAsync(owner.Client, id);
                Assert.Equal(wonGuardrails.GetRawText(), read.GetProperty("guardrails").GetRawText());
            }
            finally
            {
                foreach (var answer in answers)
                    answer.Dispose();
            }
        }
    }

    // ---- T21-26 -------------------------------------------------------------------------------

    // At 99 originals, five creates at once: the participant hold puts them in a row, so exactly
    // one is made and the other four see 100.
    [PostgresOnlyFact]
    public async Task T21_26_FiveCreatesAtOnce_At99_ExactlyOneMade_Four409()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-cap-race");
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 1);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(i => PostAsync(owner.Client, JsonSerializer.Serialize(new { name = $"TEST create {i}" }))));
        try
        {
            var codes = answers.Select(a => a.StatusCode).ToArray();
            Assert.Single(codes, HttpStatusCode.Created);
            Assert.Equal(4, codes.Count(c => c == HttpStatusCode.Conflict));
            foreach (var refused in answers.Where(a => a.StatusCode == HttpStatusCode.Conflict))
            {
                var body = await JsonOfAsync(refused, HttpStatusCode.Conflict);
                Assert.Equal(Dealoware.Api.Endpoints.StrategyEndpoints.TooMany, body.GetProperty("error").GetString());
            }

            Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
        }
        finally
        {
            foreach (var answer in answers)
                answer.Dispose();
        }
    }
}
