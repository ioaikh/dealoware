using System.Net;
using System.Text.Json;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationContactEmailTests;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// CE-11 (E4.1, E4.3), PostgreSQL: a change of a side's contact email and an accept of the same
/// negotiation wait for each other's hold. An accept that waited gives the new address, though it had
/// read the negotiation before; a change that waited finds the deal made. Together they never deadlock.
/// </summary>
public class NegotiationContactEmailPostgresTests
{
    private const string Reason = "Needs PostgreSQL's row locks.";

    [PostgresOnlyFact(Reason)]
    public async Task CE_11_AnAccept_WaitsForAChange_AndGivesTheNewAddress()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        var email = NewEmail();
        Task<HttpResponseMessage> accept;

        // The change's own statements, held open until the accept waits on them.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            var negotiations = new NegotiationRepository(db);
            await using var change = await db.Database.BeginTransactionAsync();
            Assert.Equal(1, await new ParticipantRepository(db).ClaimForNewListingAsync(owner.Sub));
            Assert.Equal(1, await negotiations.HoldForPartyAsync(side.Negotiation, owner.Sub));
            var now = DateTimeOffset.UtcNow;
            await negotiations.SetContactAsync(side.Negotiation, owner.Sub, new(email, now), now);
            accept = AcceptAsync(buyer.Client, side.Offer);
            await WaitUntilARequestWaitsOnARowLockAsync(host);
            await change.CommitAsync();
        }

        using var answer = await accept.WaitAsync(TimeSpan.FromSeconds(30));
        var body = await JsonOf(answer, HttpStatusCode.OK);
        Assert.Equal(email, body.GetProperty("counterpartyContactEmail").GetString());
        var signed = await VerifiedEmailRuleTests.DealBodyAsync(host, side.Negotiation);
        Assert.Equal(email, signed.GetProperty("partyB").GetProperty("contactEmail").GetString());
    }

    [PostgresOnlyFact(Reason)]
    public async Task CE_11_AChange_WaitsForAnAccept_AndIs409()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        var before = await NegotiationAsync(host, side.Negotiation);
        Task<HttpResponseMessage> change;

        // The accept's hold of the negotiation, kept until the change waits on it.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await using var accept = await db.Database.BeginTransactionAsync();
            Assert.Equal(1, await new NegotiationRepository(db).AgreeAsync(side.Negotiation, before.Version, DateTimeOffset.UtcNow));
            change = SetAsync(host, owner.Sub, side.Negotiation, NewEmail());
            await WaitUntilARequestWaitsOnARowLockAsync(host);
            await accept.CommitAsync();
        }

        using var answer = await change.WaitAsync(TimeSpan.FromSeconds(30));
        var body = await JsonOf(answer, HttpStatusCode.Conflict);
        Assert.Equal("Agreed", body.GetProperty("status").GetString());
        Assert.Equal(before.PartyBContactEmail, (await NegotiationAsync(host, side.Negotiation)).PartyBContactEmail);
    }

    [PostgresOnlyFact(Reason)]
    public async Task CE_11_ChangesOfBothSides_AndTheAccept_AtOnce_50Times_NeverDeadlock_AndEveryDealHasOneAnswer()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client, RepeatableBody());
        var deadlocks = await SuspensionTestSupport.DeadlocksAsync(host);

        for (var round = 0; round < 50; round++)
        {
            var side = await SideAsync(owner, buyer, listing);
            var before = await NegotiationAsync(host, side.Negotiation);
            var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());

            var answers = await Task.WhenAll(
                SetAsync(host, owner.Sub, side.Negotiation, ownerEmail),
                SetAsync(host, buyer.Sub, side.Negotiation, buyerEmail),
                AcceptAsync(buyer.Client, side.Offer)).WaitAsync(TimeSpan.FromSeconds(60));

            var texts = await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync()));
            Assert.True(answers[2].StatusCode == HttpStatusCode.OK, $"round {round}: {texts[2]}");
            foreach (var i in new[] { 0, 1 })
                Assert.True(answers[i].StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"round {round}, change {i}: {(int)answers[i].StatusCode} {texts[i]}");

            // The deal has the new address exactly when the change was taken.
            var after = await NegotiationAsync(host, side.Negotiation);
            Assert.Equal(NegotiationStatus.Agreed, after.Status);
            Assert.Equal(answers[0].StatusCode == HttpStatusCode.OK ? ownerEmail : before.PartyBContactEmail, after.PartyBContactEmail);
            Assert.Equal(answers[1].StatusCode == HttpStatusCode.OK ? buyerEmail : before.PartyAContactEmail, after.PartyAContactEmail);
            Assert.Equal(after.PartyBContactEmail, JsonDocument.Parse(texts[2]).RootElement.GetProperty("counterpartyContactEmail").GetString());
            var signed = await VerifiedEmailRuleTests.DealBodyAsync(host, side.Negotiation);
            Assert.Equal(after.PartyAContactEmail, signed.GetProperty("partyA").GetProperty("contactEmail").GetString());
            Assert.Equal(after.PartyBContactEmail, signed.GetProperty("partyB").GetProperty("contactEmail").GetString());
            foreach (var answer in answers)
                answer.Dispose();
        }

        Assert.Equal(deadlocks, await SuspensionTestSupport.DeadlocksAsync(host));
    }
}
