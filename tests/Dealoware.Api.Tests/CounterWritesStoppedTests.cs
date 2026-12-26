using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Domain.Budget;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Dealoware.Api.Tests.DoorwayLimitSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T64's host for the counter: the text of every statement the engine's context sends is seen
/// (<see cref="Commands"/>), on a PostgreSQL database of its own. With the Platform's identity,
/// open sign-up is off, as in production; without one, <c>POST /auth/register</c> is open (an
/// engine never has both).
/// </summary>
public sealed class CounterWritesHost(bool platform) : PlatformTestHost(platform ? null : [])
{
    public CommandLog Commands { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_counter_writes";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Commands];
}

/// <summary>
/// T64-10, T64-11 (E6.4; T64 task document 2.4): the September usage counter is written no more.
/// Registration and the Platform's participant create, a repeat of it included, answer as before
/// and make no <c>ParticipantBudgets</c> row; and no statement names that table while a
/// participant is made either way, reads <c>GET /budget/status</c> (200, the safety limit) and its
/// assistant calls the doorway. Two creates at once are <c>PlatformCreatePostgresTests</c>'s
/// (T20-08a). Runs on SQLite, and in CI's PostgreSQL job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class CounterWritesStoppedTests
{
    private const string Table = "ParticipantBudgets";

    private static Task<int> CounterRowsAsync(CounterWritesHost host) => host.ReadAsync(db => db.ParticipantBudgets.CountAsync());

    // ---- T64-10: the two routes answer as before and make no row --------------------------------

    [Fact]
    public async Task T64_10_Register_AnswersAsBefore_AndMakesNoCounterRow()
    {
        await using var host = new CounterWritesHost(platform: false);
        var rows = await CounterRowsAsync(host);
        using var client = host.ClientFrom();

        using var response = await client.PostAsJsonAsync("/auth/register", new { displayName = "Counter free" });
        var body = await JsonOf(response, HttpStatusCode.Created);

        Assert.Equal(["sub", "displayName", "apiKey", "apiKeyPrefix", "createdAt"], body.EnumerateObject().Select(p => p.Name).ToArray());
        var sub = body.GetProperty("sub").GetString()!;
        Assert.StartsWith("participant:", sub);
        Assert.Equal("Counter free", body.GetProperty("displayName").GetString());
        Assert.Equal($"/auth/participants/{sub}", response.Headers.Location!.OriginalString);

        // The participant and its one key are stored, the key works, and there is no counter row.
        var id = await host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id)));
        using (var signedIn = KeyClient(host, body.GetProperty("apiKey").GetString()!))
        using (var profile = await signedIn.GetAsync("/profile"))
            Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.False(await host.ReadAsync(db => db.ParticipantBudgets.AnyAsync(b => b.ParticipantSub == sub)));
        Assert.Equal(rows, await CounterRowsAsync(host));
    }

    [Fact]
    public async Task T64_10_ThePlatformsCreate_AndItsRepeat_AnswerAsBefore_AndMakeNoCounterRow()
    {
        await using var host = new CounterWritesHost(platform: true);
        var rows = await CounterRowsAsync(host);
        var platformRef = NewRef();
        var email = NewEmail();

        string sub;
        using (var made = await SignedAsync(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = email, displayName = "Counter free" }))
        {
            var body = await JsonOf(made, HttpStatusCode.Created);
            Assert.Equal(
                ["participant", "displayName", "contactEmail", "contactEmailVerified", "contactEmailVerifiedAt", "createdAt"],
                body.EnumerateObject().Select(p => p.Name).ToArray());
            sub = body.GetProperty("participant").GetString()!;
            Assert.Equal("Counter free", body.GetProperty("displayName").GetString());
            Assert.Equal(email, body.GetProperty("contactEmail").GetString());
        }

        Assert.Equal(rows, await CounterRowsAsync(host));

        using (var again = await SignedAsync(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = email, displayName = "Counter free" }))
        {
            var body = await JsonOf(again, HttpStatusCode.OK);
            Assert.Equal(["participant", "createdAt", "repeat"], body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(sub, body.GetProperty("participant").GetString());
            Assert.True(body.GetProperty("repeat").GetBoolean());
        }

        Assert.Equal(1, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == platformRef)));
        Assert.False(await host.ReadAsync(db => db.ParticipantBudgets.AnyAsync(b => b.ParticipantSub == sub)));
        Assert.Equal(rows, await CounterRowsAsync(host));
    }

    // ---- T64-11: no statement names the table ----------------------------------------------------

    [Fact]
    public async Task T64_11_ARegisteredParticipant_ItsStatusAndADoorwayCall_NameNoCounterTable()
    {
        await using var host = new CounterWritesHost(platform: false);
        await AwayFromMidnightAsync(host);
        using var client = host.ClientFrom();

        var seen = await StatementsAsync(host, async () =>
        {
            using var response = await client.PostAsJsonAsync("/auth/register", new { displayName = "Counter free" });
            var body = await JsonOf(response, HttpStatusCode.Created);
            using var person = KeyClient(host, body.GetProperty("apiKey").GetString()!);
            await AssertStatusAsync(person, used: 0);
            // An engine with no Platform cannot make a bot: the assistant's key is written to the store.
            using var assistant = KeyClient(host, await StoredBotKeyAsync(host, body.GetProperty("sub").GetString()!, "assistant"));
            await ReadOkAsync(assistant, "get_profile");
            await AssertStatusAsync(person, used: 1);
        });

        await AssertTheTableIsNotNamedAsync(host, seen);
    }

    [Fact]
    public async Task T64_11_AParticipantThePlatformMakes_ItsStatusAndADoorwayCall_NameNoCounterTable()
    {
        await using var host = new CounterWritesHost(platform: true);
        await AwayFromMidnightAsync(host);

        var seen = await StatementsAsync(host, async () =>
        {
            var party = await PartyAsync(host, "Counter free");
            await AssertStatusAsync(party.Client, used: 0);
            await ReadOkAsync(party.Assistant, "get_profile");
            await AssertStatusAsync(party.Client, used: 1);
        });

        await AssertTheTableIsNotNamedAsync(host, seen);
    }

    private static async Task<IReadOnlyList<string>> StatementsAsync(CounterWritesHost host, Func<Task> run)
    {
        host.Commands.Start();
        try
        {
            await run();
        }
        finally
        {
            host.Commands.Stop();
        }

        return host.Commands.Stop();
    }

    /// <summary>
    /// The participant's insert was seen, and no statement names the counter's table. The log would
    /// have seen a counter row: one the test writes itself, through the same context, is seen.
    /// </summary>
    private static async Task AssertTheTableIsNotNamedAsync(CounterWritesHost host, IReadOnlyList<string> seen)
    {
        Assert.Contains(seen, s => s.Contains("INSERT INTO \"Participants\"", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, s => s.Contains(Table, StringComparison.OrdinalIgnoreCase));

        var control = await StatementsAsync(host, () => host.ReadAsync(db =>
        {
            db.ParticipantBudgets.Add(ParticipantBudget.Create($"participant:{Guid.NewGuid():N}", 1_000));
            return db.SaveChangesAsync();
        }));
        Assert.Contains(control, s => s.Contains($"INSERT INTO \"{Table}\"", StringComparison.Ordinal));
    }

    /// <summary><c>GET /budget/status</c>: 200 with the default safety limit and the day's doorway calls.</summary>
    private static async Task AssertStatusAsync(HttpClient client, int used)
    {
        using var response = await client.GetAsync("/budget/status");
        var status = await JsonOf(response, HttpStatusCode.OK);
        Assert.Equal(1_000, status.GetProperty("limitUnits").GetInt64());
        Assert.Equal(used, status.GetProperty("usedUnits").GetInt64());
        Assert.Equal(1_000 - used, status.GetProperty("remainingUnits").GetInt64());
        Assert.Equal(JsonValueKind.False, status.GetProperty("isExhausted").ValueKind);
        Assert.Equal(0, status.GetProperty("usagePercentage").GetInt32());
    }
}
