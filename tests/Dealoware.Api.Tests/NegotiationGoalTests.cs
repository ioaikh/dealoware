using System.Net;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Endpoints;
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
/// T63b (answer Q3 and its follow-ups, task document 2.7, 3.1 to 3.4): the person's usual
/// negotiation goal, <c>GET</c> and <c>PUT /profile/negotiation-goal</c>. On both databases (the
/// PostgreSQL CI job runs this class by name). T63-03; the goal at the start (T63-06) is T63f's.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationGoalTests
{
    private const string Route = "/profile/negotiation-goal";

    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationGoalTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "goal-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string json) => SendAsync(client, HttpMethod.Put, Route, json);

    private static async Task<JsonElement> PutOkAsync(HttpClient client, string json)
    {
        using var response = await PutAsync(client, json);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> GetOkAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Route);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static void AssertGoal(JsonElement answer, string goal, bool picked)
    {
        Assert.Equal(["goal", "picked"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal((goal, picked), (answer.GetProperty("goal").GetString(), answer.GetProperty("picked").GetBoolean()));
    }

    private static Task<ParticipantDefaultChoices?> RowAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => (
                from c in db.ParticipantDefaultChoices.AsNoTracking()
                join p in db.Participants on c.ParticipantId equals p.Id
                where p.Sub == sub
                select c)
            .SingleOrDefaultAsync());

    [Fact]
    public async Task T63_03_NeverSet_FairValue_NotPicked_NoRow()
    {
        var owner = await PartyAsync();
        AssertGoal(await GetOkAsync(owner.Client), NegotiationGoals.FairValue, false);
        Assert.Null(await RowAsync(_factory, owner.Sub));
    }

    [Fact]
    public async Task T63_03_EachOfTheSeven_StoredAndAnswered_Picked()
    {
        var owner = await PartyAsync();
        Assert.Equal(["max-value", "fair-value", "limited-time", "unlimited-time", "express", "few-offers", "max-benefits"], NegotiationGoals.All);
        foreach (var goal in NegotiationGoals.All)
        {
            AssertGoal(await PutOkAsync(owner.Client, JsonSerializer.Serialize(new { goal })), goal, true);
            AssertGoal(await GetOkAsync(owner.Client), goal, true);
            Assert.Equal(goal, (await RowAsync(_factory, owner.Sub))!.Goal);
        }
    }

    [Theory]
    [InlineData("""{"goal":null}""")]
    [InlineData("""{}""")]
    public async Task T63_03_NullClears_FairValue_NotPicked_TheMarkKept(string body)
    {
        var owner = await PartyAsync();
        var marked = await CreateIdAsync(owner.Client);
        using (var mark = await SendAsync(owner.Client, HttpMethod.Put, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        AssertGoal(await PutOkAsync(owner.Client, """{"goal":"express"}"""), "express", true);

        AssertGoal(await PutOkAsync(owner.Client, body), NegotiationGoals.FairValue, false);
        AssertGoal(await GetOkAsync(owner.Client), NegotiationGoals.FairValue, false);
        var row = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal(((string?)null, (Guid?)marked), (row.Goal, row.DefaultStrategyId));

        // Picking fair-value itself is a pick.
        AssertGoal(await PutOkAsync(owner.Client, """{"goal":"fair-value"}"""), NegotiationGoals.FairValue, true);
    }

    [Fact]
    public async Task T63_03_SettingTheGoal_KeepsTheMark_AndTheMarkKeepsTheGoal()
    {
        var owner = await PartyAsync();
        AssertGoal(await PutOkAsync(owner.Client, """{"goal":"few-offers"}"""), "few-offers", true);
        var marked = await CreateIdAsync(owner.Client);
        using (var mark = await SendAsync(owner.Client, HttpMethod.Put, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        AssertGoal(await GetOkAsync(owner.Client), "few-offers", true);
        using (var unmark = await SendAsync(owner.Client, HttpMethod.Delete, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.NoContent, unmark.StatusCode);
        AssertGoal(await GetOkAsync(owner.Client), "few-offers", true);
        var row = (await RowAsync(_factory, owner.Sub))!;
        Assert.Equal(("few-offers", (Guid?)null), (row.Goal, row.DefaultStrategyId));
    }

    [Theory]
    [InlineData("""{"goal":"cheapest"}""")]
    [InlineData("""{"goal":"Max-Value"}""")]
    [InlineData("""{"goal":" express"}""")]
    [InlineData("""{"goal":""}""")]
    public async Task T63_03_AnUnknownCode_400_InTheValidationShape_NothingStored(string body)
    {
        var owner = await PartyAsync();
        AssertGoal(await PutOkAsync(owner.Client, """{"goal":"max-benefits"}"""), "max-benefits", true);

        using var response = await PutAsync(owner.Client, body);
        Assert.Equal([NegotiationGoalEndpoints.GoalNotInList], await FaultsOfAsync(response));
        Assert.Equal(
            "goal must be one of: max-value, fair-value, limited-time, unlimited-time, express, few-offers, max-benefits.",
            NegotiationGoalEndpoints.GoalNotInList);
        Assert.Equal("max-benefits", (await RowAsync(_factory, owner.Sub))!.Goal);
    }

    [Theory]
    [InlineData("""{"goal":7}""")]
    [InlineData("""{"goal":["express"]}""")]
    [InlineData("""{"goal":true}""")]
    public async Task T63_03_AValueThatIsNotAString_TheFrameworksBare400_NothingStored(string body)
    {
        var owner = await PartyAsync();
        using var response = await PutAsync(owner.Client, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(NegotiationGoalEndpoints.GoalNotInList, await response.Content.ReadAsStringAsync());
        Assert.Null(await RowAsync(_factory, owner.Sub));
    }

    [Fact]
    public async Task T63_03_NoOtherRouteAnswersIt_AndAnotherPersonsGoalIsTheirs()
    {
        var owner = await PartyAsync();
        var other = await PartyAsync();
        AssertGoal(await PutOkAsync(owner.Client, """{"goal":"unlimited-time"}"""), "unlimited-time", true);

        AssertGoal(await GetOkAsync(other.Client), NegotiationGoals.FairValue, false);

        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var strategy = await CreateIdAsync(owner.Client);
        foreach (var path in new[] { "/strategies", $"/strategies/{strategy}", "/profile/strategy-defaults", $"/artifacts/{listing}", OnListing(listing), "/negotiations" })
        {
            using var response = await owner.Client.GetAsync(path);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode}");
            Assert.DoesNotContain("unlimited-time", text);
            Assert.DoesNotContain("\"goal\"", text);
        }
    }

    [Fact]
    public async Task T63_03_APolicyThatDeniesStrategyDefaults_MakesBothRoutes404_NothingStored()
    {
        foreach (var denied in new[] { FieldAction.Read, FieldAction.Write })
        {
            await using var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), denied, FieldClass.StrategyDefaults));
            var owner = await ListingTestHarness.RegisterAsync(host, "goal-owner");
            using (var put = await PutAsync(owner.Client, """{"goal":"express"}"""))
                await AssertBare404Async(put);
            if (denied == FieldAction.Read)
            {
                using var get = await owner.Client.GetAsync(Route);
                await AssertBare404Async(get);
            }

            Assert.Null(await RowAsync(host, owner.Sub));
        }
    }

    [Fact]
    public async Task T63_03_AnAssistantKeyAndItsToken_403_ThePlatformAlone_401_APassActsAsItsOwner()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformTestSupport.PlatformPartyAsync(host);
        AssertGoal(await PutOkAsync(owner.Client, """{"goal":"limited-time"}"""), "limited-time", true);
        var assistant = await PlatformTestSupport.CreateBotAsync(host, owner.Sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);

        foreach (var client in new[] { PlatformTestSupport.KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                using (var get = await client.GetAsync(Route))
                    Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (get.StatusCode, await get.Content.ReadAsStringAsync()));
                using (var put = await PutAsync(client, """{"goal":"express"}"""))
                    Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (put.StatusCode, await put.Content.ReadAsStringAsync()));
            }
        }

        foreach (var (method, body) in new (HttpMethod, object?)[] { (HttpMethod.Get, null), (HttpMethod.Put, new { goal = "express" }) })
        {
            using var response = await PlatformTestSupport.SignedAsync(host, method, Route, body);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal("limited-time", (await RowAsync(host, owner.Sub))!.Goal);

        var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
        using (var byPass = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Put, Route, new { goal = "max-value" }))
            Assert.Equal(HttpStatusCode.OK, byPass.StatusCode);
        Assert.Equal("max-value", (await RowAsync(host, owner.Sub))!.Goal);
    }

    [Fact]
    public async Task T63_03_T18CountsThePut_NotTheGet()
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
        for (var i = 0; i < 2; i++)
        {
            using var put = await PutAsync(owner.Client, """{"goal":"express"}""");
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        }

        using (var get = await owner.Client.GetAsync(Route))
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(before + 2, await CountedAsync());
    }

    // ---- T63-06: the goal at the start (T63f) ---------------------------------------------------

    private static Task<HttpResponseMessage> StartAsync(HttpClient buyer, Guid listing, string? goalMember)
        => ListingTestHarness.PostJsonAsync(buyer, "/negotiations",
            $$"""{"artifactId":"{{listing}}","callerIntent":"buy"{{(goalMember is null ? "" : "," + goalMember)}}}""");

    private static async Task<Guid> StartIdAsync(HttpClient buyer, Guid listing, string? goalMember)
    {
        using var response = await StartAsync(buyer, listing, goalMember);
        return (await JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    private static async Task<string> GoalReadAsync(HttpClient client, Guid negotiation)
        => (await ReadTargetAsync(client, OnNegotiation(negotiation))).GetProperty("goal").GetRawText();

    private Task<List<NegotiationSideGoal>> GoalRowsAsync(Guid negotiation)
        => ReadAsync(_factory, db => db.NegotiationSideGoals.AsNoTracking().Where(g => g.NegotiationId == negotiation).OrderBy(g => g.Side).ToListAsync());

    // Given: stored for the buyer's side and answered in the buyer's read only; the seller's from
    // its profile. Neither profile is changed by the start.
    [Fact]
    public async Task T63_06_GivenAtTheStart_TheBuyersSide_ItsReadOnly_TheSellersFromItsProfile_NoProfileChanged()
    {
        var seller = await PartyAsync("goal-seller");
        var buyer = await PartyAsync("goal-buyer");
        await PutOkAsync(seller.Client, """{"goal":"few-offers"}""");
        await PutOkAsync(buyer.Client, """{"goal":"max-value"}""");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);

        var negotiation = await StartIdAsync(buyer.Client, listing, "\"goal\":\"express\"");

        Assert.Equal("""{"goal":"express","picked":true}""", await GoalReadAsync(buyer.Client, negotiation));
        Assert.Equal("""{"goal":"few-offers","picked":true}""", await GoalReadAsync(seller.Client, negotiation));
        Assert.DoesNotContain("express", (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("few-offers", (await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation))).GetRawText(), StringComparison.Ordinal);
        Assert.Equal(
            [(NegotiationSideGoal.SideA, "express", true), (NegotiationSideGoal.SideB, "few-offers", true)],
            (await GoalRowsAsync(negotiation)).Select(g => (g.Side, g.Goal, g.Picked)).ToArray());
        AssertGoal(await GetOkAsync(buyer.Client), "max-value", true);
        AssertGoal(await GetOkAsync(seller.Client), "few-offers", true);
    }

    // Not given (or null): the buyer's profile goal; never picked: fair-value, not picked.
    [Theory]
    [InlineData(null)]
    [InlineData("\"goal\":null")]
    public async Task T63_06_NotGiven_TheBuyersProfileGoal_NeverPicked_FairValueNotPicked(string? goalMember)
    {
        var seller = await PartyAsync("goal-seller");
        var buyer = await PartyAsync("goal-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);

        var never = await StartIdAsync(buyer.Client, listing, goalMember);
        Assert.Equal("""{"goal":"fair-value","picked":false}""", await GoalReadAsync(buyer.Client, never));
        Assert.Equal("""{"goal":"fair-value","picked":false}""", await GoalReadAsync(seller.Client, never));
        Assert.Equal(
            [(NegotiationSideGoal.SideA, NegotiationGoals.FairValue, false), (NegotiationSideGoal.SideB, NegotiationGoals.FairValue, false)],
            (await GoalRowsAsync(never)).Select(g => (g.Side, g.Goal, g.Picked)).ToArray());

        await PutOkAsync(buyer.Client, """{"goal":"limited-time"}""");
        var picked = await StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client), goalMember);
        Assert.Equal("""{"goal":"limited-time","picked":true}""", await GoalReadAsync(buyer.Client, picked));
    }

    // An unknown code: 400 with the start's other body faults, nothing stored.
    [Fact]
    public async Task T63_06_AnUnknownCode_400WithTheOtherBodyFaults_NothingStored()
    {
        var seller = await PartyAsync("goal-seller");
        var buyer = await PartyAsync("goal-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var before = await ReadAsync(_factory, db => db.Negotiations.CountAsync(n => n.ArtifactId == listing));

        foreach (var code in new[] { "cheapest", "Express", "", " express" })
        {
            using var response = await StartAsync(buyer.Client, listing, $$"""
                "goal":"{{code}}","saveAsMyDefaults":true
                """);
            await NegotiationStartHelper.AssertValidationAsync(response,
                (NegotiationEndpoints.GoalField, [NegotiationGoalEndpoints.GoalNotInList]),
                (NegotiationEndpoints.StrategyIdField, [NegotiationEndpoints.StrategyMembersNeedId]));
        }

        Assert.Equal(before, await ReadAsync(_factory, db => db.Negotiations.CountAsync(n => n.ArtifactId == listing)));
        Assert.Empty(await ReadAsync(_factory, db => db.NegotiationSideGoals.AsNoTracking()
            .Where(g => db.Negotiations.Any(n => n.Id == g.NegotiationId && n.ArtifactId == listing)).ToListAsync()));
    }

    private WebApplicationFactory<Program> WithPolicy(IFieldPolicy policy)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton(policy);
        }));
}
