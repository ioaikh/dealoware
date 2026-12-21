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

    /// <summary>Review C1, re-check S2: more than <see cref="CallbackAddress.AddsPerParticipant"/> add attempts in the window.</summary>
    public const string TooManyAdds = "Too many callback addresses added. Try again later.";

    /// <summary>Review C2: the largest body the add and the proof read.</summary>
    public const int MaxBodyBytes = 4096;

    public static void MapCallbackEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/callbacks").WithTags("Callbacks");
        group.MapPost("", AddAsync).WithName("AddCallbackAddress").Accepts<AddRequest>("application/json");
        group.MapGet("", ListAsync).WithName("ListCallbackAddresses");
        group.MapPost("/{id:guid}/challenge", ChallengeAsync).WithName("ChallengeCallbackAddress");
        group.MapPost("/{id:guid}/prove", ProveAsync).WithName("ProveCallbackAddress").Accepts<ProveRequest>("application/json");
        group.MapDelete("/{id:guid}", RemoveAsync).WithName("RemoveCallbackAddress");
    }

    public sealed record AddRequest(string? Url);

    public sealed record ProveRequest(string? Code);

    private static async Task<IResult> AddAsync(
        HttpContext context,
        DealowareDbContext db,
        IOutboundSender sender,
        AddressRuleSettings rule,
        CallbackAddGate gate,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var (request, unread) = await ReadBodyAsync<AddRequest>(context.Request, cancellationToken);
        if (unread is not null)
            return unread;

        // The form and the names first, with no lookup.
        var form = AddressRule.CheckForm(request?.Url, rule.RefusedHosts);
        if (form.Verdict == AddressRule.Verdict.WrongForm)
            return Results.BadRequest(new { error = AddressRule.BadForm });
        if (!form.IsAllowed)
            return Results.BadRequest(new { error = AddressRule.CannotBeUsed });

        // Review C1: then what the participant's own rows refuse, still before any lookup, so a
        // participant at a limit cannot make the engine look names up. Read again, with the
        // participant's row held, in the transaction below.
        var url = form.Url!.AbsoluteUri;
        if (await AddRefusalAsync(db, sub, url, cancellationToken) is { } early)
            return early;

        // Re-check S2: at most a few lookups at once on this copy (over that: 503, nothing
        // counted); then the attempt is counted, by a conditional update on the participant's
        // window row, before the lookup, so adds the lookup refuses count too.
        using var slot = gate.TryEnter();
        if (slot is null)
        {
            context.Response.Headers.RetryAfter = "5";
            return Results.Json(new { error = TryAgainShortly }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var attemptedAt = DateTimeOffset.UtcNow;
        await OpenWindowAsync(db, sub, attemptedAt, cancellationToken);
        if (await TakeAddAsync(db, sub, attemptedAt, cancellationToken) is { } wait)
        {
            if (wait == TimeSpan.MinValue)
                return Results.NotFound();
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = TooManyAdds }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        // Then the fresh lookup, before any row is held.
        if (await sender.CheckAsync(url, cancellationToken) != AddressRule.Verdict.Allowed)
            return Results.BadRequest(new { error = AddressRule.CannotBeUsed });

        CallbackAddress? added = null;
        IResult? refusal = null;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                // The participant's row is held (the same hold a new listing takes: the row's
                // version set to itself, only while the participant is active and not deleted), so
                // two adds at once count each other.
                if (await participants.ClaimForNewListingAsync(sub, ct) != 1)
                    return false;
                var now = DateTimeOffset.UtcNow;
                refusal = await AddRefusalAsync(db, sub, url, ct);
                if (refusal is not null)
                    return false;

                added = CallbackAddress.Add(sub, url, form.Host!, now);
                db.CallbackAddresses.Add(added);
                return true;
            },
            cancellationToken);

        if (refusal is not null)
            return refusal;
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

    /// <summary>
    /// What the participant's rows refuse: the same address already added (409), or the most live
    /// addresses (409). Null: none.
    /// </summary>
    private static async Task<IResult?> AddRefusalAsync(
        DealowareDbContext db, string sub, string url, CancellationToken cancellationToken)
    {
        var live = await db.CallbackAddresses.AsNoTracking()
            .Where(c => c.OwnerSub == sub && c.RemovedAt == null)
            .Select(c => c.Url)
            .ToListAsync(cancellationToken);
        if (live.Contains(url, StringComparer.Ordinal))
            return Results.Conflict(new { error = AlreadyAdded });
        if (live.Count >= CallbackAddress.MostPerParticipant)
            return Results.Conflict(new { error = TooMany });
        return null;
    }

    /// <summary>
    /// Re-check S2: one add attempt counted on the participant's window row, before the lookup:
    /// a new window when the last one is over, otherwise one more while below
    /// <see cref="CallbackAddress.AddsPerParticipant"/>; only while the participant is active and
    /// not deleted. Null when counted; otherwise how long to wait (<see cref="TimeSpan.MinValue"/>:
    /// the participant is no longer active).
    /// </summary>
    private static async Task<TimeSpan?> TakeAddAsync(
        DealowareDbContext db, string sub, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var windowOpenedBefore = now - CallbackAddress.AddWindow;
        IQueryable<CallbackChallengeWindow> Row() => db.CallbackChallengeWindows
            .Where(w => w.OwnerSub == sub && db.Participants.Any(p => p.Sub == sub && p.IsActive && p.DeletedAt == null));

        var counted = await Row()
            .Where(w => w.AddWindowStart <= windowOpenedBefore)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Adds, 1).SetProperty(w => w.AddWindowStart, now), cancellationToken);
        if (counted == 0)
        {
            counted = await Row()
                .Where(w => w.AddWindowStart > windowOpenedBefore && w.Adds < CallbackAddress.AddsPerParticipant)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Adds, w => w.Adds + 1), cancellationToken);
        }

        if (counted == 1)
            return null;
        if (!await db.Participants.AsNoTracking().AnyAsync(p => p.Sub == sub && p.IsActive && p.DeletedAt == null, cancellationToken))
            return TimeSpan.MinValue;
        var start = await db.CallbackChallengeWindows.AsNoTracking()
            .Where(w => w.OwnerSub == sub)
            .Select(w => (DateTimeOffset?)w.AddWindowStart)
            .FirstOrDefaultAsync(cancellationToken);
        return (start ?? now) + CallbackAddress.AddWindow - now;
    }

    /// <summary>
    /// Review C2: the body, at most <see cref="MaxBodyBytes"/> (more: 413, nothing read further);
    /// empty is null; not JSON of the form is 400.
    /// </summary>
    private static async Task<(T? Value, IResult? Refusal)> ReadBodyAsync<T>(HttpRequest request, CancellationToken cancellationToken)
        where T : class
    {
        if (request.ContentLength is > MaxBodyBytes)
            return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));

        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
                return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
            return (null, null);
        try
        {
            return (JsonSerializer.Deserialize<T>(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), JsonSerializerOptions.Web), null);
        }
        catch (JsonException)
        {
            return (null, Results.BadRequest());
        }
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
    /// first challenges or adds at once, the one that breaks the key goes on with the row the other made.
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

        // Review C3: only while the participant is active and not deleted (sign-in checks it too).
        IQueryable<CallbackAddress> Pending() => db.CallbackAddresses
            .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null && c.Status == CallbackAddress.Pending
                        && db.Participants.Any(p => p.Sub == sub && p.IsActive && p.DeletedAt == null));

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
            if (now2 is null
                || !await db.Participants.AsNoTracking().AnyAsync(p => p.Sub == sub && p.IsActive && p.DeletedAt == null, cancellationToken))
            {
                return TimeSpan.MinValue;
            }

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
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository apiKeys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, participants, apiKeys, jwt, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        var (request, unread) = await ReadBodyAsync<ProveRequest>(context.Request, cancellationToken);
        if (unread is not null)
            return unread;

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

        // Counted as a try, then compared; a code longer than any real one is wrong unhashed (C2).
        // Review C3: every write matches only while the participant is active and not deleted.
        var counted = await db.CallbackAddresses
            .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null && c.Status == CallbackAddress.Pending
                        && c.CodeHash == stored && c.WrongCodes < CallbackAddress.MostWrongCodes
                        && db.Participants.Any(p => p.Sub == sub && p.IsActive && p.DeletedAt == null))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.WrongCodes, c => c.WrongCodes + 1), cancellationToken);
        if (counted != 1
            || request.Code.Length > CallbackAddress.MaxCodeLength
            || !CallbackAddress.SameHash(CallbackAddress.HashOf(request.Code), stored))
        {
            return Results.UnprocessableEntity(new { error = WrongCode });
        }

        var proved = await db.CallbackAddresses
            .Where(c => c.Id == id && c.OwnerSub == sub && c.RemovedAt == null && c.Status == CallbackAddress.Pending
                        && c.CodeHash == stored && c.CodeExpiresAt > now
                        && db.Participants.Any(p => p.Sub == sub && p.IsActive && p.DeletedAt == null))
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
