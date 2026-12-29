using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T20 (E6.1, question 7 (a), task document 2.9, 3.3): the operator's read of the Platform's uses.
/// Behind the admin session gate, the CoreOwner only, as T17's list of undelivered events. The
/// newest <see cref="MostListed"/>, optionally of one participant (its sub). A read: no audit row.
/// No console page. The rows hold no email, key, pass, signature or session reference. T49: a
/// rating's set names its participant, its bot or its listing (<c>listingId</c>), never its score,
/// level or reasons. T28: a contact email's set names the negotiation (<c>negotiationId</c>), never
/// the address.
/// </summary>
public static class AdminPlatformUseEndpoints
{
    public const int MostListed = 200;

    public static void MapAdminPlatformUseEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/api")
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);

        group.MapGet("/platform-uses", ListAsync).WithName("AdminListPlatformUses");
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        DealowareDbContext db,
        string? participant,
        CancellationToken cancellationToken)
    {
        if (!AdminReadEndpoints.TryCoreOwner(context, out var deny))
            return deny!;

        // U+0000 cannot be a PostgreSQL query parameter in text (Dealoware.Domain.StoredText).
        if (Dealoware.Domain.StoredText.HasNul(participant))
            return AdminDeny.BadRequestResult();

        var uses = db.PlatformUses.AsNoTracking();
        if (!string.IsNullOrEmpty(participant))
        {
            var id = await db.Participants.AsNoTracking()
                .Where(p => p.Sub == participant)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (id is null)
                return Results.Ok(new { items = Array.Empty<object>() });
            uses = uses.Where(u => u.ParticipantId == id);
        }

        var rows = await uses
            .OrderByDescending(u => u.At)
            .ThenBy(u => u.Id)
            .Take(MostListed)
            .Select(u => new
            {
                u.Id,
                u.At,
                u.Power,
                u.Outcome,
                u.ParticipantId,
                Sub = db.Participants.Where(p => p.Id == u.ParticipantId).Select(p => p.Sub).FirstOrDefault(),
                u.BotId,
                u.ArtifactId,
                u.NegotiationId,
                u.PassJti,
                u.PlatformKeyId,
                u.RequestId
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new
        {
            items = rows.Select(r => new
            {
                id = r.Id,
                at = r.At,
                power = r.Power,
                outcome = r.Outcome,
                participant = r.Sub,
                botId = r.BotId,
                listingId = r.ArtifactId,
                negotiationId = r.NegotiationId,
                passJti = r.PassJti,
                platformKeyId = r.PlatformKeyId,
                requestId = r.RequestId
            })
        });
    }
}
