using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T17 (E4.2, task document 2.7): a participant's callback addresses. Add, send a challenge,
/// prove with the code the receiver got, list, remove. Every route is behind the participant's
/// sign-in (401, no body); an address that is not the caller's, removed or unknown is 404, no
/// body, on every route. An address is seen only by its owner, through these routes.
/// <para>
/// The proof (question 4, answer (b)): the challenge sends the address a fresh code in one
/// signed message; the engine keeps only the code's hash, for one hour; the caller reads the
/// code at its receiver and sends it back. The plain code is never stored and never logged.
/// </para>
/// </summary>
public static class CallbackEndpoints
{
    public const string AlreadyAdded = "This callback address is already added.";
    public const string AlreadyProved = "This callback address is already proved.";
    public const string WrongCode = "The code is wrong or has expired. Send a new challenge.";
    public const string NotAccepted = "The address did not accept the challenge.";
    public const string TryAgainShortly = "Try again shortly.";
    public const string ChallengeKind = "dealoware.challenge";
    public const int ChallengeFormatVersion = 1;

    public static string TooMany => $"You already have {CallbackAddress.MostPerParticipant} callback addresses. Remove one first.";

    public const string TooManyChallenges = "Too many challenges. Try again later.";

    public static void MapCallbackEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/callbacks").WithTags("Callbacks");
        group.MapPost("", AddAsync).WithName("AddCallbackAddress");
        group.MapGet("", ListAsync).WithName("ListCallbackAddresses");
        group.MapPost("/{id:guid}/challenge", ChallengeAsync).WithName("ChallengeCallbackAddress");
        group.MapPost("/{id:guid}/prove", ProveAsync).WithName("ProveCallbackAddress");
        group.MapDelete("/{id:guid}", RemoveAsync).WithName("RemoveCallbackAddress");
    }

    public sealed record AddRequest(string? Url);

    public sealed record ProveRequest(string? Code);

    private static async Task<IResult> AddAsync(
        HttpContext context,
        AddRequest? request,
        DealowareDbContext db,
        IOutboundSender sender,
        AddressRuleSettings rule,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        // The form, then the names, then a fresh lookup, before any row is held.
        var form = AddressRule.CheckForm(request?.Url, rule.RefusedHosts);
        if (form.Verdict == AddressRule.Verdict.WrongForm)
            return Results.BadRequest(new { error = AddressRule.BadForm });
        if (!form.IsAllowed || await sender.CheckAsync(request!.Url!, cancellationToken) != AddressRule.Verdict.Allowed)
            return Results.BadRequest(new { error = AddressRule.CannotBeUsed });

        var url = form.Url!.AbsoluteUri;
        CallbackAddress? added = null;
        string? refusal = null;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                // The participant's row is held, so two adds at once count each other.
                if (await participants.ClaimForNewListingAsync(sub, ct) != 1)
                    return false;
                var live = await db.CallbackAddresses.AsNoTracking()
                    .Where(c => c.OwnerSub == sub && c.RemovedAt == null)
                    .Select(c => c.Url)
                    .ToListAsync(ct);
                if (live.Contains(url, StringComparer.Ordinal))
                {
                    refusal = AlreadyAdded;
                    return false;
                }

                if (live.Count >= CallbackAddress.MostPerParticipant)
                {
                    refusal = TooMany;
                    return false;
                }

                added = CallbackAddress.Add(sub, url, form.Host!, DateTimeOffset.UtcNow);
                db.CallbackAddresses.Add(added);
                return true;
            },
            cancellationToken);

        if (refusal is not null)
            return Results.Conflict(new { error = refusal });
        if (!stored)
            return Results.NotFound();

        return Results.Created($"/callbacks/{added!.Id}", new
        {
            id = added.Id,
            url = added.Url,
            status = added.Status,
            createdAt = added.CreatedAt
        });
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var rows = await db.CallbackAddresses.AsNoTracking()
            .Where(c => c.OwnerSub == sub && c.RemovedAt == null)
            .ToListAsync(cancellationToken);
        return Results.Ok(rows
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new { id = c.Id, url = c.Url, status = c.Status, createdAt = c.CreatedAt, provedAt = c.ProvedAt }));
    }

    /// <summary>
    /// The challenge. Already proved: 409, nothing sent or counted. More than
    /// <see cref="CallbackChallengeGate.MostAtOnce"/> at once on this copy: 503, nothing counted.
    /// Then, in one transaction committed before the call: the address's count and the
    /// participant's count taken by conditional updates (over either limit: 429 with
    /// <c>Retry-After</c>, nothing written), and the new code's hash and expiry stored. Then the
    /// call: refused by the rule, 422 with the add's sentence; not accepted, 422; any 2xx, 200.
    /// </summary>
    private static async Task<IResult> ChallengeAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IOutboundSender sender,
        EventSigner signer,
        CallbackChallengeGate gate,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var address = await OwnAsync(db, id, sub, cancellationToken);
        if (address is null)
            return Results.NotFound();
        if (address.Status == CallbackAddress.Proved)
            return Results.Conflict(new { error = AlreadyProved });

        using var slot = gate.TryEnter();
        if (slot is null)
        {
            context.Response.Headers.RetryAfter = "5";
            return Results.Json(new { error = TryAgainShortly }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var now = DateTimeOffset.UtcNow;
        await OpenWindowAsync(db, sub, now, cancellationToken);

        var code = CallbackAddress.NewCode();
        var hash = CallbackAddress.HashOf(code);
        var taken = await TakeChallengeAsync(db, id, sub, hash, now, cancellationToken);
        if (taken is { } wait)
        {
            if (wait == TimeSpan.MinValue)
                return Results.NotFound();
            if (wait == TimeSpan.MaxValue)
                return Results.Conflict(new { error = AlreadyProved });
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = TooManyChallenges }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        var messageId = Guid.NewGuid();
        var body = JsonSerializer.Serialize(new
        {
            kind = ChallengeKind,
            id = messageId,
            time = SignedDeal.Time(now),
            formatVersion = ChallengeFormatVersion,
            callbackId = id,
            recipient = sub,
            code
        });
        var result = await sender.PostAsync(
            new OutboundCall(address.Url, body, EventHeaders.Of(messageId, signer.KeyId, signer.Sign(body))),
            cancellationToken);

        var logger = loggers.CreateLogger("Dealoware.Api.Callbacks");
        logger.LogInformation(
            "Callback challenge {CallbackId} to host {Host}: {Outcome} {StatusCode}",
            id, address.Host, result.Outcome, result.StatusCode);

        return result.Outcome switch
        {
            OutboundOutcome.Delivered => Results.Ok(new { id, challengeSentAt = now }),
            OutboundOutcome.Refused => Results.UnprocessableEntity(new { error = AddressRule.CannotBeUsed }),
            _ => Results.UnprocessableEntity(new { error = NotAccepted })
        };
    }

    /// <summary>
    /// The participant's window row, inserted in a step of its own when it is missing. Of two
    /// first challenges at once, the one that breaks the key goes on with the row the other made.
    /// </summary>
    private static async Task OpenWindowAsync(DealowareDbContext db, string sub, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await db.CallbackChallengeWindows.AsNoTracking().AnyAsync(w => w.OwnerSub == sub, cancellationToken))
            return;
        db.CallbackChallengeWindows.Add(CallbackChallengeWindow.Open(sub, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (DatabaseErrors.IsUniqueViolation(ex))
        {
            // Made by the other first challenge.
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// The address's and the participant's counts, and the new code, in one transaction. Null when
    /// taken; otherwise how long to wait (<see cref="TimeSpan.MinValue"/>: the address is gone;
    /// <see cref="TimeSpan.MaxValue"/>: it was proved meanwhile).
    /// </summary>
    private static async Task<TimeSpan?> TakeChallengeAsync(
        DealowareDbContext db, Guid id, string sub, string hash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var windowOpenedBefore = now - CallbackAddress.ChallengeWindow;
        var expires = now + CallbackAddress.CodeLifetime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        IQueryable<CallbackAddress> Pending() => db.CallbackAddresses
            .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null && c.Status == CallbackAddress.Pending);

        // The address: a new window when the last one is over, otherwise one more while below the limit.
        var address = await Pending()
            .Where(c => c.ChallengeWindowStart == null || c.ChallengeWindowStart <= windowOpenedBefore)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Challenges, 1)
                .SetProperty(c => c.ChallengeWindowStart, now)
                .SetProperty(c => c.CodeHash, hash)
                .SetProperty(c => c.CodeExpiresAt, expires)
                .SetProperty(c => c.WrongCodes, 0), cancellationToken);
        if (address == 0)
        {
            address = await Pending()
                .Where(c => c.ChallengeWindowStart > windowOpenedBefore && c.Challenges < CallbackAddress.ChallengesPerAddress)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Challenges, c => c.Challenges + 1)
                    .SetProperty(c => c.CodeHash, hash)
                    .SetProperty(c => c.CodeExpiresAt, expires)
                    .SetProperty(c => c.WrongCodes, 0), cancellationToken);
        }

        if (address == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            var now2 = await db.CallbackAddresses.AsNoTracking()
                .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null)
                .Select(c => new { c.Status, c.ChallengeWindowStart })
                .FirstOrDefaultAsync(cancellationToken);
            if (now2 is null)
                return TimeSpan.MinValue;
            if (now2.Status == CallbackAddress.Proved)
                return TimeSpan.MaxValue;
            return (now2.ChallengeWindowStart ?? now) + CallbackAddress.ChallengeWindow - now;
        }

        // The participant, across all its addresses, removed ones included.
        var window = await db.CallbackChallengeWindows
            .Where(w => w.OwnerSub == sub && w.WindowStart <= windowOpenedBefore)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Challenges, 1).SetProperty(w => w.WindowStart, now), cancellationToken);
        if (window == 0)
        {
            window = await db.CallbackChallengeWindows
                .Where(w => w.OwnerSub == sub && w.WindowStart > windowOpenedBefore && w.Challenges < CallbackAddress.ChallengesPerParticipant)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Challenges, w => w.Challenges + 1), cancellationToken);
        }

        if (window == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            var start = await db.CallbackChallengeWindows.AsNoTracking()
                .Where(w => w.OwnerSub == sub)
                .Select(w => (DateTimeOffset?)w.WindowStart)
                .FirstOrDefaultAsync(cancellationToken);
            return (start ?? now) + CallbackAddress.ChallengeWindow - now;
        }

        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>
    /// The proof. Already proved: 200, nothing changes. Otherwise the try is counted first, by a
    /// conditional update that matches only while the stored code is the one read and fewer than
    /// <see cref="CallbackAddress.MostWrongCodes"/> tries were made with it, so parallel guesses
    /// cannot pass the limit; then the code's hash is compared in fixed time. The right code,
    /// before it expires: proved. Anything else: 422.
    /// </summary>
    private static async Task<IResult> ProveAsync(
        HttpContext context,
        Guid id,
        ProveRequest? request,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var address = await OwnAsync(db, id, sub, cancellationToken);
        if (address is null)
            return Results.NotFound();
        if (address.Status == CallbackAddress.Proved)
            return Results.Ok(Proved(address.Id, address.Url, address.ProvedAt));

        var now = DateTimeOffset.UtcNow;
        var stored = address.CodeHash;
        if (stored is null
            || address.CodeExpiresAt is not { } expires || expires <= now
            || address.WrongCodes >= CallbackAddress.MostWrongCodes
            || string.IsNullOrWhiteSpace(request?.Code))
        {
            return Results.UnprocessableEntity(new { error = WrongCode });
        }

        var counted = await db.CallbackAddresses
            .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null && c.Status == CallbackAddress.Pending
                        && c.CodeHash == stored && c.WrongCodes < CallbackAddress.MostWrongCodes)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.WrongCodes, c => c.WrongCodes + 1), cancellationToken);
        if (counted != 1 || !CallbackAddress.SameHash(CallbackAddress.HashOf(request.Code), stored))
            return Results.UnprocessableEntity(new { error = WrongCode });

        var proved = await db.CallbackAddresses
            .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null && c.Status == CallbackAddress.Pending
                        && c.CodeHash == stored && c.CodeExpiresAt > now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Status, CallbackAddress.Proved)
                .SetProperty(c => c.ProvedAt, now)
                .SetProperty(c => c.CodeHash, (string?)null)
                .SetProperty(c => c.CodeExpiresAt, (DateTimeOffset?)null)
                .SetProperty(c => c.WrongCodes, 0), cancellationToken);
        if (proved == 1)
            return Results.Ok(Proved(id, address.Url, now));

        var again = await OwnAsync(db, id, sub, cancellationToken);
        return again?.Status == CallbackAddress.Proved
            ? Results.Ok(Proved(id, again.Url, again.ProvedAt))
            : Results.UnprocessableEntity(new { error = WrongCode });
    }

    /// <summary>Marks the address removed (the row stays, for the records and the limits) and drops its pending deliveries.</summary>
    private static async Task<IResult> RemoveAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var removed = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var now = DateTimeOffset.UtcNow;
                if (await db.CallbackAddresses
                        .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(c => c.Status, CallbackAddress.Removed)
                            .SetProperty(c => c.RemovedAt, now)
                            .SetProperty(c => c.CodeHash, (string?)null)
                            .SetProperty(c => c.CodeExpiresAt, (DateTimeOffset?)null), ct) != 1)
                {
                    return false;
                }

                await db.EventDeliveries
                    .Where(d => d.CallbackId == id && d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.DroppedAt, now), ct);
                return true;
            },
            cancellationToken);
        return removed ? Results.NoContent() : Results.NotFound();
    }

    private static object Proved(Guid id, string url, DateTimeOffset? provedAt)
        => new { id, url, status = CallbackAddress.Proved, provedAt };

    private static Task<CallbackAddress?> OwnAsync(DealowareDbContext db, Guid id, string sub, CancellationToken cancellationToken)
        => db.CallbackAddresses.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null, cancellationToken);

    private static async Task<string?> SubAsync(
        HttpContext context,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, apiKeys, jwt, cancellationToken);
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}
