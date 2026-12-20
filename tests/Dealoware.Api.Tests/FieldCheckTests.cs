using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>T61: contact details and the term list on a listing write. No outside service is called.</summary>
[Collection("WebAppTests")]
public class FieldCheckTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public FieldCheckTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public void AContactDetail_IsDenied_AndAnEmptyListAllowsOrdinaryText()
    {
        var denied = FieldCheck.Judge("Write to owner@example.test", [], FieldCheck.Allow, false, false);
        Assert.Equal(FieldCheck.Deny, denied.Outcome);
        var allowed = FieldCheck.Judge("Ships from Ohio.", [], FieldCheck.Allow, false, false);
        Assert.True(allowed.IsAllowed);
    }

    [Fact]
    public async Task AListingNameWithAContactDetail_IsRefused()
    {
        var owner = await ClientAsync();
        var created = await owner.PostAsJsonAsync("/artifacts", Listing("Write to owner@example.test"));
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
    }

    [Fact]
    public async Task ARefusedTerm_BlocksTheListing_AndAMissOnAnAllowList_HoldsIt()
    {
        await SetAsync();
        try
        {
            var owner = await ClientAsync();
            var blocked = await owner.PostAsJsonAsync("/artifacts", Listing("A qxfieldban item"));
            Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);

            var held = await owner.PostAsJsonAsync("/artifacts", Listing("A plain bicycle"));
            Assert.Equal(HttpStatusCode.Created, held.StatusCode);
            Assert.Equal("Held", (await Json(held)).GetProperty("status").GetString());

            var passed = await owner.PostAsJsonAsync("/artifacts", Listing("A qxfieldok bicycle"));
            Assert.Equal(HttpStatusCode.Created, passed.StatusCode);
            Assert.Equal("Active", (await Json(passed)).GetProperty("status").GetString());
        }
        finally
        {
            await ClearAsync();
        }
    }

    [Fact]
    public void AnOutsideAdapter_ThatIsOn_DoesNotCallOut_AndTheEndRuleDecides()
    {
        var term = FieldTerm.Create(FieldCheck.Subject, "qxfieldok", FieldCheck.Allow, DateTimeOffset.UtcNow);
        var refused = FieldCheck.Judge("bicycle", [term], FieldCheck.Refuse, jevEnabled: true, llmEnabled: false);
        Assert.Equal(FieldCheck.Deny, refused.Outcome);
        var allowed = FieldCheck.Judge("bicycle", [], FieldCheck.Allow, jevEnabled: true, llmEnabled: true);
        Assert.True(allowed.IsAllowed);
    }

    private async Task SetAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.FieldTerms.Add(FieldTerm.Create(FieldCheck.Subject, "qxfieldban", FieldCheck.Deny, now));
        db.FieldTerms.Add(FieldTerm.Create(FieldCheck.Subject, "qxfieldok", FieldCheck.Allow, now));
        db.FieldCheckChains.Add(FieldCheckChain.Create(FieldCheck.Subject, FieldCheck.Hold, false, false, now));
        await db.SaveChangesAsync();
    }

    private async Task ClearAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await db.FieldTerms.Where(term => term.Word == "qxfieldban" || term.Word == "qxfieldok").ExecuteDeleteAsync();
        await db.FieldCheckChains.Where(chain => chain.FieldKind == FieldCheck.Subject).ExecuteDeleteAsync();
    }

    private static CreateArtifactRequest Listing(string name) => new()
    {
        Entities = [new CreateSubjectEntityDto { Name = name, Description = "Listed" }],
        Intent = "sell"
    };

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = $"f-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return client;
    }
}
