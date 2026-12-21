using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Application.Profile.Dtos;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>An event message as a receiver got it.</summary>
public sealed record ReceivedMessage(ReceivedRequest Request, JsonElement Body)
{
    public string Type => Body.GetProperty("type").GetString()!;

    public string Recipient => Body.GetProperty("recipient").GetString()!;

    public Guid Id => Body.GetProperty("id").GetGuid();

    public Guid EventId => Body.GetProperty("eventId").GetGuid();

    public string By => Body.GetProperty("by").GetString()!;

    public bool ToPlatform => Request.Host == DeliveryTestSupport.PlatformHost;

    public Guid? Negotiation => Body.TryGetProperty("negotiationId", out var n) ? n.GetGuid() : null;
}

/// <summary>The shared steps of the T17 delivery tests.</summary>
internal static class DeliveryTestSupport
{
    public const string PlatformHost = "platform." + TestReceiver.Name;

    public const string PlatformUrl = "https://" + PlatformHost + "/events";

    /// <summary>
    /// The test database is shared by many classes. So that a test's pass sees only its own
    /// events: every earlier event is marked expanded, every pending delivery dropped, the
    /// destinations' pauses reset and the lease freed.
    /// </summary>
    public static Task QuietAsync(WebApplicationFactory<Program> host) => ReadAsync(host, async db =>
    {
        var now = DateTimeOffset.UtcNow;
        await db.EngineEvents.Where(e => e.ExpandedAt == null).ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpandedAt, now));
        await db.EventDeliveries.Where(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.DroppedAt, now));
        await db.DeliveryDestinations.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Failures, 0)
            .SetProperty(x => x.NextTryAt, (DateTimeOffset?)null));
        await FreeLeaseAsync(db);
        return 0;
    });

    public static Task<int> FreeLeaseAsync(Dealoware.Infrastructure.Persistence.DealowareDbContext db)
        => db.EventDeliveryLease.ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Holder, (string?)null)
            .SetProperty(l => l.LapsesAt, (DateTimeOffset?)null));

    /// <summary>One delivery pass of <paramref name="host"/> (its own lease holder) at <paramref name="now"/>.</summary>
    public static async Task<DeliveryPassResult> PassAsync(WebApplicationFactory<Program> host, DateTimeOffset? now = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<EventDeliveryPass>()
            .RunAsync(now ?? DateTimeOffset.UtcNow, CancellationToken.None);
    }

    /// <summary>The event messages the receiver got, in the order it got them.</summary>
    public static List<ReceivedMessage> MessagesOf(TestReceiver receiver)
        => receiver.Requests
            .Select(r => new ReceivedMessage(r, JsonDocument.Parse(r.Body).RootElement))
            .Where(m => m.Body.GetProperty("kind").GetString() == EventMessages.Kind)
            .ToList();

    /// <summary>A participant with one proved callback address at <c>https://receiver.test/{path}</c>.</summary>
    public static async Task<(ListingParty Party, Guid Callback)> WithAddressAsync(CallbackEnvironment env, string role, string path)
    {
        var party = await RegisterAsync(env.Host, role);
        return (party, await CallbackTestSupport.ProvedAsync(env, party.Client, CallbackTestSupport.UrlFor(path)));
    }

    public static Task<List<EventDelivery>> DeliveriesOfEventAsync(WebApplicationFactory<Program> host, Guid eventId)
        => ReadAsync(host, db => db.EventDeliveries.AsNoTracking().Where(d => d.EventId == eventId).ToListAsync());

    public static Task<List<EventDelivery>> DeliveriesToAsync(WebApplicationFactory<Program> host, string destination)
        => ReadAsync(host, db => db.EventDeliveries.AsNoTracking()
            .Where(d => d.Destination == destination)
            .OrderBy(d => d.EventSequence)
            .ToListAsync());

    public static Task<List<DeliveryAttempt>> AttemptsOfAsync(WebApplicationFactory<Program> host, Guid deliveryId)
        => ReadAsync(host, db => db.DeliveryAttempts.AsNoTracking()
            .Where(a => a.DeliveryId == deliveryId)
            .OrderBy(a => a.At)
            .ToListAsync());

    public static Task<DeliveryDestination?> DestinationAsync(WebApplicationFactory<Program> host, string destination)
        => ReadAsync(host, db => db.DeliveryDestinations.AsNoTracking().SingleOrDefaultAsync(x => x.Destination == destination));

    /// <summary>The participant soft-deleted, as the operator's delete leaves it.</summary>
    public static Task DeleteParticipantAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => db.Participants.Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));

    public static async Task SetContactAsync(HttpClient client, string contactEmail, string loginEmail)
    {
        using var response = await client.PatchAsJsonAsync("/profile", new UpdateProfileRequest
        {
            ContactEmail = contactEmail,
            LoginEmail = loginEmail
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The message's signature checks with the published key, over the exact bytes received, with the headers sent.</summary>
    public static void AssertSigned(WebApplicationFactory<Program> host, ReceivedMessage message)
    {
        var signer = host.Services.GetRequiredService<EventSigner>();
        Assert.Equal(message.Id.ToString("D"), message.Request.Headers[EventHeaders.MessageId]);
        Assert.Equal(signer.KeyId, message.Request.Headers[EventHeaders.KeyId]);
        Assert.True(EventSigner.Verify(
            Encoding.UTF8.GetBytes(message.Request.Body),
            message.Request.Headers[EventHeaders.Signature],
            signer.Keys.Published[0].PublicKey));
    }
}
