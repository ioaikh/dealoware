using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T17 (E7.2, task document 2.5): the operator's list of given-up deliveries. Behind the admin
/// session gate, the CoreOwner only. Up to <see cref="MostListed"/>, newest first, each with
/// the delivery and message IDs, the event's ID, type and time, the destination kind, the
/// callback ID and the host (never the full address: its path or query may hold the receiver's
/// token), the number of tries, the last status and when it was given up. A read: no audit row.
/// No console page and no resend.
/// </summary>
public static class AdminEventEndpoints
{
    public const int MostListed = 200;

    public static void MapAdminEventEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/api")
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);

        group.MapGet("/events/undelivered", ListUndeliveredAsync).WithName("AdminListUndeliveredEvents");
    }

    private static async Task<IResult> ListUndeliveredAsync(
        HttpContext context,
        DealowareDbContext db,
        EventDeliverySettings settings,
        CancellationToken cancellationToken)
    {
        if (!AdminReadEndpoints.TryCoreOwner(context, out var deny))
            return deny!;

        var rows = await db.EventDeliveries.AsNoTracking()
            .Where(d => d.GaveUpAt != null)
            .OrderByDescending(d => d.GaveUpAt)
            .ThenByDescending(d => d.EventSequence)
            .ThenBy(d => d.Id)
            .Take(MostListed)
            .Select(d => new
            {
                d.Id,
                d.MessageId,
                d.EventId,
                d.CallbackId,
                d.AttemptCount,
                d.GaveUpAt,
                Event = db.EngineEvents.Where(e => e.Id == d.EventId).Select(e => new { e.Type, e.CreatedAt }).FirstOrDefault(),
                Host = db.CallbackAddresses.Where(c => c.Id == d.CallbackId).Select(c => c.Host).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        var ids = rows.Select(r => r.Id).ToList();
        var attempts = await db.DeliveryAttempts.AsNoTracking()
            .Where(a => ids.Contains(a.DeliveryId))
            .Select(a => new { a.DeliveryId, a.At, a.StatusCode })
            .ToListAsync(cancellationToken);
        var lastStatus = attempts
            .GroupBy(a => a.DeliveryId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.At).First().StatusCode);

        return Results.Ok(new
        {
            items = rows.Select(r => new
            {
                deliveryId = r.Id,
                messageId = r.MessageId,
                eventId = r.EventId,
                eventType = r.Event?.Type,
                eventTime = r.Event?.CreatedAt,
                destination = r.CallbackId is null ? EventDelivery.PlatformDestination : "callback",
                callbackId = r.CallbackId,
                host = r.CallbackId is null ? settings.PlatformHost : r.Host,
                tries = r.AttemptCount,
                lastStatus = lastStatus.GetValueOrDefault(r.Id),
                gaveUpAt = r.GaveUpAt
            })
        });
    }
}
