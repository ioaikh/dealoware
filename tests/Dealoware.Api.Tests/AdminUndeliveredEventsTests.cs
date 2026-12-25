using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-15 (task document 2.5): <c>GET /admin/api/events/undelivered</c>. Given-up deliveries
/// only, newest first, at most 200; the host and never the full address; the CoreOwner only; a
/// read that writes no audit row.
/// </summary>
[Collection("WebAppTests")]
public class AdminUndeliveredEventsTests
{
    private const string Path = "/admin/api/events/undelivered";

    private readonly IsolatedWebApplicationFactory _factory;

    public AdminUndeliveredEventsTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_15_GivenUpDeliveries_AreListed_WithTheHostOnly_NewestFirst_AndNoAuditRow()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var secretPath = "cb-secret-" + TestIds.Letters(12);
        var (owner, address) = await WithAddressAsync(env, "owner", secretPath + "?token=" + TestIds.Letters(8));
        var (buyer, buyerAddress) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = r => r.Path.StartsWith("/" + secretPath, StringComparison.Ordinal) || r.Host == PlatformHost
            ? new ReceiverAnswer.Status(500)
            : ReceiverAnswer.Ok;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        await PassAsync(env.Host, now + EventDelivery.TryFor + TimeSpan.FromMinutes(1));

        var events = (await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation)).ToDictionary(e => e.Id);
        var mine = await ReadAsync(_factory, db => db.EventDeliveries.AsNoTracking()
            .Where(d => events.Keys.Contains(d.EventId)).ToListAsync());
        var givenUp = mine.Where(d => d.GaveUpAt != null).ToDictionary(d => d.Id);
        // Both events to the Platform for both parties, and to the owner's address; the buyer's address got them.
        Assert.Equal(6, givenUp.Count);
        Assert.All(mine.Where(d => d.Destination == EventDelivery.CallbackDestination(buyerAddress)), d => Assert.NotNull(d.DeliveredAt));

        // Asked of a copy of the engine with the Platform's address set, which names its host.
        var session = await AdminSessionAsync(env.Host);
        var audit = await AuditCountAsync();
        using var response = await AdminSendAsync(env.Host, HttpMethod.Get, Path, session);
        var text = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        Assert.Equal(audit, await AuditCountAsync());
        Assert.DoesNotContain(secretPath, text, StringComparison.Ordinal);
        Assert.DoesNotContain("token=", text, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", text, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Sub, text, StringComparison.Ordinal);

        var items = JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.InRange(items.Count, givenUp.Count, AdminEventEndpoints.MostListed);
        var times = items.Select(i => i.GetProperty("gaveUpAt").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderDescending(), times);

        var listed = items.Where(i => givenUp.ContainsKey(i.GetProperty("deliveryId").GetGuid())).ToList();
        Assert.Equal(givenUp.Count, listed.Count);
        foreach (var item in listed)
        {
            var delivery = givenUp[item.GetProperty("deliveryId").GetGuid()];
            var engineEvent = events[delivery.EventId];
            Assert.Equal(
                ["deliveryId", "messageId", "eventId", "eventType", "eventTime", "destination", "callbackId", "host", "tries", "lastStatus", "gaveUpAt"],
                item.EnumerateObject().Select(p => p.Name));
            Assert.Equal(delivery.MessageId, item.GetProperty("messageId").GetGuid());
            Assert.Equal(delivery.EventId, item.GetProperty("eventId").GetGuid());
            Assert.Equal(engineEvent.Type, item.GetProperty("eventType").GetString());
            Assert.Equal(delivery.AttemptCount, item.GetProperty("tries").GetInt32());
            if (delivery.CallbackId is { } callback)
            {
                Assert.Equal("callback", item.GetProperty("destination").GetString());
                Assert.Equal(address, callback);
                Assert.Equal(callback, item.GetProperty("callbackId").GetGuid());
                Assert.Equal(TestReceiver.Name, item.GetProperty("host").GetString());
            }
            else
            {
                Assert.Equal("platform", item.GetProperty("destination").GetString());
                Assert.Equal(JsonValueKind.Null, item.GetProperty("callbackId").ValueKind);
                Assert.Equal(PlatformHost, item.GetProperty("host").GetString());
            }

            if (delivery.AttemptCount == 0)
                Assert.Equal(JsonValueKind.Null, item.GetProperty("lastStatus").ValueKind);
            else
                Assert.Equal(500, item.GetProperty("lastStatus").GetInt32());
        }

        // Delivered ones are not listed.
        var delivered = mine.Where(d => d.DeliveredAt != null).Select(d => d.Id).ToHashSet();
        Assert.DoesNotContain(items, i => delivered.Contains(i.GetProperty("deliveryId").GetGuid()));
    }

    [Fact]
    public async Task T17_15_AtMost200_AreListed()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body());
        await RemoveOkAsync(owner.Client, listing);
        var engineEvent = (await EventTestSupport.EventsOfListingAsync(_factory, listing)).First();
        await ReadAsync(_factory, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < AdminEventEndpoints.MostListed + 5; i++)
                db.EventDeliveries.Add(EventDelivery.Create(Guid.NewGuid(), engineEvent, $"participant:many-{i}", null, "{}", "s", "test-run", now));
            await db.SaveChangesAsync();
            return await db.EventDeliveries.Where(d => d.EventId == engineEvent.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.GaveUpAt, now.AddDays(3)));
        });

        var session = await AdminSessionAsync(_factory);
        using var response = await AdminSendAsync(_factory, HttpMethod.Get, Path, session);
        var items = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("items");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AdminEventEndpoints.MostListed, items.GetArrayLength());
        Assert.All(items.EnumerateArray(), i => Assert.Equal(engineEvent.Id, i.GetProperty("eventId").GetGuid()));
    }

    [Fact]
    public async Task T17_15_OnlyTheCoreOwner_MayList()
    {
        var session = await SessionOfAsync("someone-else@test.example");

        using var response = await AdminSendAsync(_factory, HttpMethod.Get, Path, session);
        var text = await response.Content.ReadAsStringAsync();

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("items", text, StringComparison.Ordinal);
    }

    private async Task<Guid> SessionOfAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var session = AdminSession.Create(email, ipHmac: "testhmac-not-an-ip");
        session.MarkTotpVerified();
        db.AdminSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    private Task<int> AuditCountAsync() => ReadAsync(_factory, db => db.AdminAuditLog.CountAsync());
}
