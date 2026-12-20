using Dealoware.Api.Admin;
using Dealoware.Api.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// The engine's one answer to a save that found its row changed since the
/// request read it: 409, in the shape the engine's routes already use for a
/// conflict (<c>{ "error": "..." }</c>).
/// <para>
/// The four admin entities carry a <c>Version</c> that every save checks.
/// The parties' own actions on negotiations and offers (accept, decline,
/// counter, close) and a profile update never move it. An admin write moves
/// it; since T10, so do the owner's writes to a listing, the cancels of a
/// material edit and of a removal, which move the version of each offer they
/// cancel, and a removal's end of the open negotiations, which moves the
/// version of each negotiation it ends (T10 spec §11.2, R1 and R4). An
/// engine request that had read the row before such a write then fails the
/// check as it saves
/// (<see cref="DbUpdateConcurrencyException"/>), and without this it would be
/// answered 500. Nothing of the losing request is stored: the save that
/// failed is rolled back as a whole.
/// </para>
/// <para>
/// Placing an offer, countering and the owner's removal throw the same
/// exception when their claim on the listing row matches nothing (T10 spec
/// §11.3; <see cref="ListingClaims"/>), inside the engine's transaction,
/// which then rolls back; they are answered the same way. A retried offer
/// records the listing's new content version; a retried removal of a listing
/// removed meanwhile is 404.
/// </para>
/// <para>
/// A save that PostgreSQL stopped because its transaction collided with
/// another one (a deadlock, 40P01, or a serialization failure, 40001; see
/// <see cref="DatabaseErrors.IsTransactionCollision"/>) is answered the same
/// way: that transaction was rolled back whole, and the same request can be
/// made again. An admin delete or edit that holds rows a party action also
/// wants can end that way. Any other database fault stays a 500.
/// </para>
/// <para>
/// Only the engine's routes: under /admin the edit and delete APIs answer their own 409.
/// </para>
/// </summary>
public sealed class EngineWriteConflictMiddleware
{
    public const string Message = "The record was changed by another request. Read it again and retry.";

    private readonly RequestDelegate _next;
    private readonly ILogger<EngineWriteConflictMiddleware> _logger;

    public EngineWriteConflictMiddleware(RequestDelegate next, ILogger<EngineWriteConflictMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex) when ((ex is DbUpdateConcurrencyException || DatabaseErrors.IsTransactionCollision(ex))
                                   && IsEngineRoute(context)
                                   && !context.Response.HasStarted)
        {
            _logger.LogInformation(
                ex is DbUpdateConcurrencyException
                    ? "An engine request found its row changed as it saved; answered 409."
                    : "An engine request's transaction collided with another and was rolled back; answered 409.");
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(new { error = Message }, context.RequestAborted);
        }
    }

    private static bool IsEngineRoute(HttpContext context)
        => !context.Request.Path.StartsWithSegments(AdminHostMiddleware.AdminPathPrefix);
}
