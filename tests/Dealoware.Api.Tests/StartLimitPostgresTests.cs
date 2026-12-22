using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-17 (NEG-9, task document §2.5): the start limit under parallel starts, and the start's
/// order of row holds (receipt, participant, listing) against a listing create (participant, then
/// listing) and the operator's delete of the participant (participant first), in both orders.
/// PostgreSQL only: SQLite runs write transactions one at a time. In CI's PostgreSQL list by name.
/// </summary>
public sealed class StartLimitPostgresTests
{
    [PostgresOnlyFact("Parallel starts are settled by PostgreSQL's row lock on the participant; DB_HOST is not set.")]
    public async Task T18_17_TenParallelStartsByOneCaller_OneBelowTheLimit_ExactlyOneStored()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(starts: 3));
        var owner = await RegisterAsync(host, peer: "198.51.100.91");
        var caller = await RegisterAsync(host, peer: "198.51.100.92");
        var listings = new List<Guid>();
        for (var i = 0; i < 12; i++)
            listings.Add(await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Parallel start " + i)));
        await NegotiationStartHelper.StartIdAsync(caller.Client, listings[10]);
        await NegotiationStartHelper.StartIdAsync(caller.Client, listings[11]);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            using var response = await NegotiationStartHelper.StartAsync(caller.Client, listings[i]);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                await AssertRateLimitedAsync(response, most: 24 * 3600, error: Dealoware.Api.Speed.SpeedLimited.StartLimitError);
            return response.StatusCode;
        }));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(9, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        Assert.Equal(3, await host.ReadAsync(db => db.Negotiations.IgnoreQueryFilters().CountAsync(n => n.PartyAParticipantId == caller.Sub)));
    }

    [PostgresOnlyFact("Row-lock order is PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_17_AStartAndTheSameParticipantsListingCreate_InBothOrders_NoDeadlock_EachItsOwnAnswer()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(starts: 50));
        var owner = await RegisterAsync(host, peer: "198.51.100.93");
        var caller = await RegisterAsync(host, peer: "198.51.100.94");

        foreach (var startFirst in new[] { true, false })
        {
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Order " + startFirst));
            Task<HttpResponseMessage> Start() => NegotiationStartHelper.StartAsync(caller.Client, listing);
            Task<HttpResponseMessage> Create() => ListingTestHarness.PostJsonAsync(caller.Client, "/artifacts", ListingTestHarness.Body("Caller's own " + startFirst));

            var (first, second) = await InOrderAsync(host, caller, startFirst ? Start : Create, startFirst ? Create : Start);
            var (start, create) = startFirst ? (first, second) : (second, first);
            Assert.Equal(HttpStatusCode.Created, start.StatusCode);
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }
    }

    [PostgresOnlyFact("Row-lock order is PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_17_AStartAndTheOperatorsDeleteOfTheCaller_InBothOrders_NoDeadlock_EachItsOwnAnswer()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(starts: 50));
        var owner = await RegisterAsync(host, peer: "198.51.100.95");
        var session = await AdminSessionAsync(host);

        foreach (var startFirst in new[] { true, false })
        {
            var caller = await RegisterAsync(host, peer: "198.51.100.96");
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Delete order " + startFirst));
            string token;
            using (var intent = await AdminSendAsync(host, HttpMethod.Post, $"/admin/api/participants/{caller.Id}/delete-intent", session))
            {
                var text = await intent.Content.ReadAsStringAsync();
                Assert.True(intent.StatusCode == HttpStatusCode.OK, $"{(int)intent.StatusCode}: {text}");
                token = JsonDocument.Parse(text).RootElement.GetProperty("confirmToken").GetString()!;
            }

            Task<HttpResponseMessage> Start() => NegotiationStartHelper.StartAsync(caller.Client, listing);
            Task<HttpResponseMessage> Delete() => AdminSendAsync(host, HttpMethod.Delete, $"/admin/api/participants/{caller.Id}", session,
                headers: new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });

            var (first, second) = await InOrderAsync(host, caller, startFirst ? Start : Delete, startFirst ? Delete : Start);
            var (start, delete) = startFirst ? (first, second) : (second, first);
            if (startFirst)
            {
                // The start stored its negotiation; the delete then finds a record joined since its intent.
                Assert.Equal(HttpStatusCode.Created, start.StatusCode);
                Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
            }
            else
            {
                // The participant is gone when the start's hold reaches its row: 401, nothing stored.
                Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, start.StatusCode);
                Assert.Equal(0, await host.ReadAsync(db => db.Negotiations.IgnoreQueryFilters().CountAsync(n => n.PartyAParticipantId == caller.Sub)));
            }
        }
    }

    /// <summary>
    /// Holds the caller's participant row, sends <paramref name="first"/> and waits until it waits
    /// on the row, then <paramref name="second"/> and waits until both wait, then lets go: the two
    /// reach the row in that order. Both must end within 30 seconds (no deadlock, no endless wait).
    /// </summary>
    private static async Task<(HttpResponseMessage First, HttpResponseMessage Second)> InOrderAsync(
        SpeedWebApplicationFactory host, SpeedParty caller, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var connectionString), "DB_HOST is required.");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var hold = await connection.BeginTransactionAsync();
        await using (var select = new NpgsqlCommand("SELECT 1 FROM \"Participants\" WHERE \"Id\" = @id FOR UPDATE", connection, hold))
        {
            select.Parameters.AddWithValue("id", caller.Id);
            Assert.Equal(1, await select.ExecuteScalarAsync());
        }

        var one = first();
        await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host, 1);
        var two = second();
        await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host, 2);
        await hold.RollbackAsync();

        var both = await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(30));
        foreach (var response in both)
            Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        return (both[0], both[1]);
    }
}
