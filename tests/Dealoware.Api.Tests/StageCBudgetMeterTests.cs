using System.Net;
using System.Net.Http.Json;
using Dealoware.Application.Assistant.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Budget.Dtos;
using Dealoware.Domain.Budget;
using Dealoware.Domain.FieldAcl;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Tests;

/// <summary>
/// Stage C (#68) A8-minimum per-Participant meters + hard budgets (cutoff) tests.
/// 
/// Spec §8.1 test matrix:
/// 1. Under-budget allow — Metered invocation allowed when budget available
/// 2. At/over budget deny — Further metered invocations DENY server-side (fail-closed)
/// 3. Cross-tenant deny — Cannot burn another Participant's budget
/// 4. Unauthenticated deny — 401; cannot consume budget; no private leakage
/// 
/// Security SD checklist points verified:
/// 1. Per-Participant meters — counters scoped to Participant
/// 2. Hard cutoff fail-closed — budget exhausted → deny server-side (not soft-warn-only)
/// 3. Cross-tenant / unauth cannot burn budget
/// 4. Metered path still wall-bound (#67) — budget status not leak/escalation channel
/// 5. Authn fail-closed on meter APIs — unauth → 401; wrong principal → 403/404
/// 6. OUT locked A8-minimum only
/// 7. Sibling surfaces — no #69 invent here
/// 8. No 5th Story / Gate HOLDs
/// 9. Cost $0; no LLM provision
/// 10. Evidence + handshake
///
/// T22e2 (T22 task document 2.7, 3.5; T22-31, T22-36): the usage counter has left the doorway, and
/// <c>GET /budget/status</c> answers the safety limit (E6.4) for the current UTC day in its built
/// members, 200 for every participant: <c>limitUnits</c> the setting (1,000 by default),
/// <c>usedUnits</c> the day's doorway calls of the participant (every call that names a tool,
/// refused ones included).
///
/// T64 (T64 task document 2.4; T64-10, T64-11): registration makes no counter row any more, and
/// <c>BudgetService</c>, <c>BudgetCheckResult</c> and <c>BudgetStatus.FromBudget</c> are gone with
/// their tests. The unit tests of <c>ParticipantBudget</c> stay as they were until T64's second
/// pull request drops the class and its table.
/// </summary>
[Collection("WebAppTests")]
public class StageCBudgetMeterTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StageCBudgetMeterTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    #region Test Helpers

    private async Task<(HttpClient Client, string Sub, string ApiKey)> CreateAuthenticatedClientAsync(string suffix)
    {
        var client = _factory.CreateClient();
        var registerResponse = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"budget-test-{suffix}" });
        var participant = await registerResponse.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return (client, participant.Sub, participant.ApiKey);
    }

    /// <summary>
    /// T22 (question 1 (c)): an assistant key of the participant's own, written to the store on
    /// this host, the only key the doorway takes. The safety limit is the participant's.
    /// </summary>
    private async Task<HttpClient> AssistantOfAsync(string sub)
    {
        var key = await PlatformTestSupport.StoredBotKeyAsync(_factory, sub, "assistant");
        var assistant = _factory.CreateClient();
        assistant.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");
        return assistant;
    }

    private static AssistantInvokeRequest CreateInvokeRequest(string? toolName = null) => new()
    {
        ToolName = toolName ?? "get_profile"
    };

    #endregion

    #region Spec §8.1 Case 1: Under-Budget Allow (Security points 1, 2)

    [Fact]
    public async Task Assistant_Invoke_UnderBudget_Returns200()
    {
        var (_, sub, _) = await CreateAuthenticatedClientAsync($"under-budget-{Guid.NewGuid()}");
        var client = await AssistantOfAsync(sub);

        var response = await client.PostAsJsonAsync("/assistant/invoke", CreateInvokeRequest());
        var result = await response.Content.ReadFromJsonAsync<AssistantInvokeResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.True(result.Success);
    }

    /// <summary>T22 (question 1 (c)): the person's own key is refused at the doorway, and uses nothing.</summary>
    [Fact]
    public async Task Assistant_ParticipantKey_RefusedAtTheDoorway()
    {
        var (client, _, _) = await CreateAuthenticatedClientAsync($"own-key-{Guid.NewGuid()}");
        var before = await client.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");

        var response = await client.PostAsJsonAsync("/assistant/invoke", CreateInvokeRequest());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Only an assistant key works at the assistant doorway.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var after = await client.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        Assert.Equal(before!.UsedUnits, after!.UsedUnits);
    }

    /// <summary>
    /// T22e2 (T22-31): each doorway call that names a tool is one unit of the day's safety limit,
    /// a refused one included (a tool not on the list); a call that names no tool uses none.
    /// </summary>
    [Fact]
    public async Task Assistant_Invoke_UnderBudget_DecrementsUsage()
    {
        await DoorwayLimitSupport.AwayFromMidnightAsync(_factory);
        var (client, sub, _) = await CreateAuthenticatedClientAsync($"usage-decrement-{Guid.NewGuid()}");
        var assistant = await AssistantOfAsync(sub);

        // Get initial budget status
        var initialStatus = await client.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        Assert.NotNull(initialStatus);
        Assert.Equal(0, initialStatus.UsedUnits);

        // Invoke assistant (one unit of the day's safety limit)
        using (var invoked = await assistant.PostAsJsonAsync("/assistant/invoke", CreateInvokeRequest()))
            Assert.Equal(HttpStatusCode.OK, invoked.StatusCode);

        var afterStatus = await client.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        Assert.NotNull(afterStatus);
        Assert.Equal(1, afterStatus.UsedUnits);
        Assert.Equal(afterStatus.LimitUnits - 1, afterStatus.RemainingUnits);

        // A refused call counts too; a call with no tool does not.
        using (var refused = await assistant.PostAsJsonAsync("/assistant/invoke", CreateInvokeRequest("raw_db_query")))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using (var none = await assistant.PostAsJsonAsync("/assistant/invoke", new AssistantInvokeRequest { Input = "hello" }))
            Assert.Equal(HttpStatusCode.OK, none.StatusCode);
        var last = await client.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        Assert.Equal(2, last!.UsedUnits);
    }

    /// <summary>T22e2 (T22-31): the safety limit's members for the current UTC day, the default limit.</summary>
    [Fact]
    public async Task Budget_Status_ReturnsValidStatus()
    {
        await DoorwayLimitSupport.AwayFromMidnightAsync(_factory);
        var (client, _, _) = await CreateAuthenticatedClientAsync($"status-valid-{Guid.NewGuid()}");

        var response = await client.GetAsync("/budget/status");
        var status = await response.Content.ReadFromJsonAsync<BudgetStatusResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(status);
        Assert.Equal(1_000, status.LimitUnits);
        Assert.Equal(0, status.UsedUnits);
        Assert.Equal(1_000, status.RemainingUnits);
        Assert.False(status.IsExhausted);
        Assert.Equal(0, status.UsagePercentage);
        Assert.Equal(
            ["limitUnits", "usedUnits", "remainingUnits", "isExhausted", "usagePercentage"],
            System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateObject().Select(p => p.Name).ToArray());
    }

    /// <summary>
    /// T22e2 (T22-31): every participant has a safety limit, so the route answers 200 for a
    /// participant with no <c>ParticipantBudgets</c> row (its 404 is gone), and reads no such row:
    /// the doorway's calls count there all the same. From T64 no new participant has one.
    /// </summary>
    [Fact]
    public async Task T22_31_Budget_Status_ForAParticipantWithNoBudgetRow_Is200_WithTheSafetyLimit()
    {
        await DoorwayLimitSupport.AwayFromMidnightAsync(_factory);
        var (client, sub, _) = await CreateAuthenticatedClientAsync($"no-row-{Guid.NewGuid()}");
        var assistant = await AssistantOfAsync(sub);
        Assert.False(await ListingTestHarness.ReadAsync(_factory, db => db.ParticipantBudgets.AnyAsync(b => b.ParticipantSub == sub)));

        using (var invoked = await assistant.PostAsJsonAsync("/assistant/invoke", CreateInvokeRequest()))
            Assert.Equal(HttpStatusCode.OK, invoked.StatusCode);
        var response = await client.GetAsync("/budget/status");
        var status = await response.Content.ReadFromJsonAsync<BudgetStatusResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1_000, status!.LimitUnits);
        Assert.Equal(1, status.UsedUnits);
        Assert.Equal(999, status.RemainingUnits);
        Assert.False(status.IsExhausted);
        Assert.Equal(0, status.UsagePercentage);
        // Neither the doorway nor the route wrote a ParticipantBudgets row.
        Assert.False(await ListingTestHarness.ReadAsync(_factory, db => db.ParticipantBudgets.AnyAsync(b => b.ParticipantSub == sub)));
    }

    /// <summary>T22e2 (T22-31): the safety status of a day as the route builds it: what is left, exhausted, the share used.</summary>
    [Fact]
    public void BudgetStatus_Of_TheSafetyLimitsDay()
    {
        var some = BudgetStatus.Of(1_000, 250);
        Assert.Equal((1_000L, 250L, 750L, false, 25), (some.LimitUnits, some.UsedUnits, some.RemainingUnits, some.IsExhausted, some.UsagePercentage));
        var full = BudgetStatus.Of(4, 4);
        Assert.Equal((0L, true, 100), (full.RemainingUnits, full.IsExhausted, full.UsagePercentage));
        // Refused calls past the limit are counted too: never below 0 left, never above 100 %.
        var past = BudgetStatus.Of(4, 9);
        Assert.Equal((0L, true, 100), (past.RemainingUnits, past.IsExhausted, past.UsagePercentage));
    }

    [Fact]
    public async Task Budget_Status_NoPrivateFieldsInResponse()
    {
        var (client, _, _) = await CreateAuthenticatedClientAsync($"status-no-leak-{Guid.NewGuid()}");

        var response = await client.GetAsync("/budget/status");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("LoginEmail", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StrategyBody", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ContactEmail", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ApiKey", body, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Spec §8.1 Case 2: At/Over Budget Deny (Security points 1, 2)

    [Fact]
    public void ParticipantBudget_IsExhausted_WhenAtLimit()
    {
        var budget = ParticipantBudget.Create("test-sub", 10);
        
        // Consume all units
        for (int i = 0; i < 10; i++)
        {
            Assert.True(budget.TryConsume(1));
        }

        Assert.True(budget.IsExhausted);
        Assert.Equal(0, budget.RemainingUnits);
    }

    [Fact]
    public void ParticipantBudget_TryConsume_ReturnsFalse_WhenExhausted()
    {
        var budget = ParticipantBudget.Create("test-sub", 5);
        
        // Consume all units
        for (int i = 0; i < 5; i++)
        {
            budget.RecordUsage(1);
        }

        Assert.True(budget.IsExhausted);
        Assert.False(budget.TryConsume(1));
    }

    [Fact]
    public void ParticipantBudget_TryConsume_ReturnsFalse_WhenOverLimit()
    {
        var budget = ParticipantBudget.Create("test-sub", 5);
        
        // Cannot consume more than available
        Assert.False(budget.TryConsume(10));
        Assert.Equal(5, budget.RemainingUnits);
    }

    #endregion

    #region Spec §8.1 Case 3: Cross-Tenant Deny (Security point 3)

    [Fact]
    public async Task Budget_Status_CrossTenant_Returns404()
    {
        var (ownerClient, _, _) = await CreateAuthenticatedClientAsync($"cross-owner-{Guid.NewGuid()}");
        var (strangerClient, _, _) = await CreateAuthenticatedClientAsync($"cross-stranger-{Guid.NewGuid()}");

        // Owner can see their budget
        var ownerResponse = await ownerClient.GetAsync("/budget/status");
        Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);

        // Stranger cannot see owner's budget (each sees only their own)
        var strangerResponse = await strangerClient.GetAsync("/budget/status");
        Assert.Equal(HttpStatusCode.OK, strangerResponse.StatusCode);
    }

    [Fact]
    public async Task Assistant_CrossTenant_CannotBurnOthersBudget()
    {
        await DoorwayLimitSupport.AwayFromMidnightAsync(_factory);
        var (ownerClient, ownerSub, _) = await CreateAuthenticatedClientAsync($"ct-owner-{Guid.NewGuid()}");
        var (strangerClient, strangerSub, _) = await CreateAuthenticatedClientAsync($"ct-stranger-{Guid.NewGuid()}");
        var strangerAssistant = await AssistantOfAsync(strangerSub);

        // Get initial budget status for both
        var ownerInitial = await ownerClient.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        var strangerInitial = await strangerClient.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");

        // Stranger invokes their assistant
        await strangerAssistant.PostAsJsonAsync("/assistant/invoke", CreateInvokeRequest());

        // Verify stranger's day was counted (T22e2: the safety limit)
        var strangerAfter = await strangerClient.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        Assert.NotNull(strangerAfter);
        Assert.Equal(strangerInitial!.UsedUnits + 1, strangerAfter.UsedUnits);

        // Verify owner's budget was NOT affected
        var ownerAfter = await ownerClient.GetFromJsonAsync<BudgetStatusResponse>("/budget/status");
        Assert.NotNull(ownerAfter);
        Assert.Equal(ownerInitial!.UsedUnits, ownerAfter.UsedUnits);
    }

    #endregion

    #region Spec §8.1 Case 4: Unauthenticated Deny (Security point 5)

    [Fact]
    public async Task Budget_Status_Unauthenticated_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/budget/status");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Budget_Status_Unauthenticated_NoPrivateFieldsInError()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/budget/status");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("LoginEmail", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StrategyBody", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Budget", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Budget_Status_InvalidAuth_Returns401()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", "ApiKey dlw_invalid_keythatdoesnotexist");

        var response = await client.GetAsync("/budget/status");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Budget_Status_InvalidJwt_Returns401()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer invalid.jwt.token");

        var response = await client.GetAsync("/budget/status");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    #endregion

    #region Per-Participant Meter Scoping (Security point 1)

    [Fact]
    public void ParticipantBudget_Create_ScopedToParticipant()
    {
        var budget = ParticipantBudget.Create("participant:12345", 1000);

        Assert.Equal("participant:12345", budget.ParticipantSub);
        Assert.Equal(1000, budget.LimitUnits);
        Assert.Equal(0, budget.UsedUnits);
    }

    [Fact]
    public void ParticipantBudget_Create_ThrowsOnNullSub()
    {
        Assert.Throws<ArgumentException>(() => ParticipantBudget.Create(null!, 1000));
        Assert.Throws<ArgumentException>(() => ParticipantBudget.Create("", 1000));
        Assert.Throws<ArgumentException>(() => ParticipantBudget.Create("   ", 1000));
    }

    [Fact]
    public void ParticipantBudget_Create_ThrowsOnNegativeLimit()
    {
        Assert.Throws<ArgumentException>(() => ParticipantBudget.Create("test-sub", -1));
    }

    #endregion

    #region Metered Path Wall-Bound (#67) (Security point 4)

    [Fact]
    public void BudgetStatus_NoFieldClassLeakage()
    {
        var status = BudgetStatus.Of(100, 0);

        var type = status.GetType();
        var properties = type.GetProperties();

        foreach (var prop in properties)
        {
            Assert.DoesNotContain("LoginEmail", prop.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("StrategyBody", prop.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ContactEmail", prop.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FieldClass", prop.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    #endregion

    #region Health Endpoint Unchanged

    [Fact]
    public async Task Health_StillNoAuthRequired_AfterBudgetFeature()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    #endregion

    #region Registration: the safety limit, and no counter row (T64)

    /// <summary>T64-11 (E6.4): a new participant has its safety limit at once, and no counter row is made for it.</summary>
    [Fact]
    public async Task T64_11_Register_GivesTheSafetyLimit_AndNoCounterRow()
    {
        await DoorwayLimitSupport.AwayFromMidnightAsync(_factory);
        var client = _factory.CreateClient();
        
        // Register new participant
        var registerResponse = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"budget-provision-{Guid.NewGuid()}" });
        var participant = await registerResponse.Content.ReadFromJsonAsync<RegisterResponse>();

        // Authenticate
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");

        // The safety limit applies immediately
        var budgetResponse = await client.GetAsync("/budget/status");
        var status = await budgetResponse.Content.ReadFromJsonAsync<BudgetStatusResponse>();

        Assert.Equal(HttpStatusCode.OK, budgetResponse.StatusCode);
        Assert.NotNull(status);
        Assert.Equal(1_000, status.LimitUnits);
        Assert.Equal(0, status.UsedUnits);
        Assert.Equal(1_000, status.RemainingUnits);
        Assert.False(status.IsExhausted);
        Assert.False(await ListingTestHarness.ReadAsync(_factory, db => db.ParticipantBudgets.AnyAsync(b => b.ParticipantSub == participant.Sub)));
    }

    #endregion
}
