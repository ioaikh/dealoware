using System.Net;
using Dealoware.Api.Auth;
using Dealoware.Domain.Events;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T17 (E4.2, S2): add, prove, list and remove a participant's callback addresses.
/// </summary>
public static class CallbackEndpoints
{
    public static void MapCallbackEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/callbacks");
        group.MapGet("/", List);
        group.MapPost("/", Add);
        group.MapPost("/{id:guid}/prove", Prove);
        group.MapDelete("/{id:guid}", Remove);
    }

    private static async Task<IResult> List(
        HttpContext context,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await CallerAsync(context, participants, keys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var rows = await db.CallbackAddresses.AsNoTracking()
            .Where(a => a.OwnerSub == sub && a.RemovedAt == null)
            .OrderBy(a => a.CreatedAt)
            .Select(a => new { a.Id, a.Url, a.Status, a.CreatedAt, a.ProvedAt })
            .ToListAsync(cancellationToken);
        return Results.Ok(rows);
    }

    private static async Task<IResult> Add(
        HttpContext context,
        CallbackBody? body,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await CallerAsync(context, participants, keys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();
        if (!AddressRule.TryParse(body?.Url, out var uri, out var error) || uri is null)
            return Results.BadRequest(new { error });

        var addresses = await ResolveAsync(uri);
        if (!AddressRule.Allows(addresses))
            return Results.BadRequest(new { error = AddressRule.Refused });

        var (address, challenge) = CallbackAddress.Create(sub, uri, DateTimeOffset.UtcNow);
        db.CallbackAddresses.Add(address);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Created($"/callbacks/{address.Id}", new { address.Id, address.Url, address.Status, challenge });
    }

    private static async Task<IResult> Prove(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        ICallbackProbe probe,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await CallerAsync(context, participants, keys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var address = await db.CallbackAddresses.FirstOrDefaultAsync(
            a => a.Id == id && a.OwnerSub == sub && a.RemovedAt == null, cancellationToken);
        if (address is null)
            return Results.NotFound();
        if (!AddressRule.TryParse(address.Url, out var uri, out var error) || uri is null)
            return Results.BadRequest(new { error });

        var ips = await ResolveAsync(uri);
        if (!AddressRule.Allows(ips))
            return Results.BadRequest(new { error = AddressRule.Refused });

        var answer = await probe.GetAsync(uri, ips[0], cancellationToken);
        if (answer is null || !address.Prove(answer, DateTimeOffset.UtcNow))
            return Results.BadRequest(new { error = "The address did not answer the challenge." });

        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { address.Id, address.Url, address.Status });
    }

    private static async Task<IResult> Remove(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await CallerAsync(context, participants, keys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var address = await db.CallbackAddresses.FirstOrDefaultAsync(
            a => a.Id == id && a.OwnerSub == sub && a.RemovedAt == null, cancellationToken);
        if (address is null)
            return Results.NotFound();

        address.Remove(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { address.Id, address.Status });
    }

    private static async Task<string?> CallerAsync(
        HttpContext context, IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    private static async Task<IPAddress[]> ResolveAsync(Uri uri)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(uri.IdnHost);
        }
        catch (Exception)
        {
            return [];
        }
    }

    private sealed record CallbackBody(string? Url);
}
