using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dealoware.Api.Auth;
using Dealoware.Api.Doorway;
using Dealoware.Domain;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Platform;
using Dealoware.Domain.Ratings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Dealoware.Api.Platform;

/// <summary>
/// T20 (E6.1 powers 1 and 2, task document 2.3 to 2.9, 3.2 to 3.4): the Platform's routes. Mapped
/// only when a Platform identity is set; without one every <c>/platform</c> path is an unknown
/// route (404).
/// <para>
/// Each route needs a signed call with no <c>Authorization</c> header (else 401, no body, one
/// Warning line a minute in all), then a valid body (else 400 in the validation shape), then a
/// nonce not used before (else 401, reason class <c>replay</c>). The power then runs in one
/// transaction, and its <see cref="PlatformUse"/> row is added with that transaction's final save:
/// the change and its row commit together or not at all. A refused (409) or not-found (404)
/// answer rolls its work back and writes the row alone in a second transaction, so its nonce is
/// spent as well. A unique-index refusal on the nonce, in either transaction, is a replay (401).
/// The two create races (a participant's or a bot's <c>platformRef</c>) roll back and form their
/// answer, with the row, in a second transaction.
/// </para>
/// <para>
/// T49 (E6.1 power 4, E10.1, E10.4, T49 task document 2.3): the three <c>PUT .../rating</c> routes set
/// the rating of a participant, a bot or a listing, in the same way.
/// </para>
/// <para>
/// T28 (E4.1, E6.1 power 1): <c>PUT .../negotiations/{id}/contact</c> sets the contact email a
/// participant gives after a deal in one of its negotiations.
/// </para>
/// </summary>
public static partial class PlatformEndpoints
{
    public const string ParticipantDeleted = "The participant with this platformRef is deleted.";
    public const string ParticipantNotActive = "The participant is not active.";
    public const string BotPlatformRefUsed = "A bot with this platformRef exists.";
    public const string MostBots = "The participant has the most bots allowed.";
    public const string BotCancelled = "The bot is cancelled.";
    public const string ContactCanNoLongerChange = "The contact email of this negotiation can no longer be changed.";
    public const string NotThePlatformsField = "The Platform may not write this field.";

    /// <summary>T49 (E10.4): a bot's rating above its participant's, refused and not lowered.</summary>
    public const string BotAboveItsParticipant = "A bot's level cannot be higher than its participant's.";

    /// <summary>
    /// The field classes each power writes, checked with the one rulebook (GA C2) as the Platform's
    /// writes before any change (task document 3.6). A participant's display name given at create
    /// is the new record's first value, as register gives one, not a write of an existing field.
    /// </summary>
    internal static readonly FieldClass[] ContactWrites = [FieldClass.ContactEmail, FieldClass.ContactEmailVerified];

    internal static readonly FieldClass[] BotWrites = [FieldClass.BotName, FieldClass.BotScope];

    /// <summary>T49: what power 4 writes, of a participant, a bot or a listing.</summary>
    internal static readonly FieldClass[] RatingWrites = [FieldClass.RatingScore, FieldClass.RatingLevel, FieldClass.RatingReasons];

    /// <summary>The Platform is not remapped by ownership; its writes are judged under the rule.</summary>
    private static readonly FieldResourceContext WritesContext = new() { ContactEmailSetByPlatformOnly = true };

    public const int SessionMin = 16;
    public const int SessionMax = 200;
    public const int DisplayNameMax = 256;

    /// <summary>The SQLite form of the nonce index's columns, for <see cref="DatabaseErrors.IsUniqueViolationOfIndex"/>.</summary>
    private const string NonceColumns = "PlatformUses.PlatformKeyId, PlatformUses.Nonce";

    /// <summary>
    /// T49: the SQLite form of the ratings' key. It is the table's primary key, which SQLite refuses
    /// with a code of its own, so it is matched by <see cref="DoorwayMoveRunner.IsKeyClash"/>.
    /// </summary>
    private const string RatingKeyColumns = "Ratings.Kind, Ratings.SubjectId";

    private static readonly JsonSerializerOptions BodyJson = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformRefForm();

    public static void MapPlatformEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/platform").WithTags("Platform");

        group.MapPost("/participants", CreateParticipantAsync).WithName("PlatformCreateParticipant");
        group.MapPut("/participants/{sub}/contact", SetContactAsync).WithName("PlatformSetContact");
        group.MapPut("/participants/{sub}/negotiations/{id}/contact", SetNegotiationContactAsync).WithName("PlatformSetNegotiationContact");
        group.MapPost("/participants/{sub}/bots", CreateBotAsync).WithName("PlatformCreateBot");
        group.MapPost("/bots/{botId}/key", ReplaceBotKeyAsync).WithName("PlatformReplaceBotKey");
        group.MapPost("/bots/{botId}/cancel", CancelBotAsync).WithName("PlatformCancelBot");
        group.MapPost("/passes", IssuePassAsync).WithName("PlatformIssuePass");
        group.MapPost("/sessions/end", EndSessionAsync).WithName("PlatformEndSession");
        group.MapPut("/participants/{sub}/rating", SetParticipantRatingAsync).WithName("PlatformSetParticipantRating");
        group.MapPut("/bots/{botId}/rating", SetBotRatingAsync).WithName("PlatformSetBotRating");
        group.MapPut("/listings/{id}/rating", SetListingRatingAsync).WithName("PlatformSetListingRating");
    }

    /// <summary>The services the Platform's routes take (one <c>Power</c> per request).</summary>
    public static IServiceCollection AddPlatformEndpoints(this IServiceCollection services)
        => services.AddScoped<Power>();

    /// <summary>The SHA-256 of a Platform session reference, lower-case hex (the engine never keeps the reference).</summary>
    public static string SessionHash(string session)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(session)));

    // ---- The routes ----

    private sealed record CreateParticipantBody(string? PlatformRef, string? ContactEmail, string? DisplayName);

    private sealed record ContactBody(string? ContactEmail);

    private sealed record CreateBotBody(string? PlatformRef, string? Name, string? Scope);

    private sealed record PassBody(string? Participant, string? Session);

    private sealed record SessionBody(string? Session);

    private static async Task<IResult> CreateParticipantAsync(HttpContext context, Power power)
    {
        if (await power.BeginAsync<CreateParticipantBody>(context, PlatformUse.ParticipantCreate, Validate, ContactWrites) is { } early)
            return early.Answer;

        var body = power.Body<CreateParticipantBody>();
        var platformRef = body.PlatformRef!;

        async Task<Outcome> RepeatOfAsync(CancellationToken ct)
        {
            var existing = await power.Db.Participants.AsNoTracking()
                .Where(p => p.PlatformRef == platformRef)
                .Select(p => new { p.Id, p.Sub, p.CreatedAt, p.DeletedAt })
                .FirstAsync(ct);
            if (existing.DeletedAt is not null)
                return Outcome.Refused(Results.Conflict(new { error = ParticipantDeleted }), participantId: existing.Id);

            // R2: a repeat answers only the sub and creation time, never a stored field.
            return new Outcome(
                Results.Ok(new { participant = existing.Sub, createdAt = existing.CreatedAt, repeat = true }),
                PlatformUse.Repeat,
                ParticipantId: existing.Id);
        }

        return await power.RunAsync(
            async (now, ct) =>
            {
                if (await power.Db.Participants.AnyAsync(p => p.PlatformRef == platformRef, ct))
                    return await RepeatOfAsync(ct);

                var participant = Participant.CreateForPlatform(platformRef, body.ContactEmail!, body.DisplayName, now);
                power.Db.Participants.Add(participant);
                // No key is made (task document 2.12).

                return new Outcome(
                    Results.Created((string?)null, new
                    {
                        participant = participant.Sub,
                        displayName = participant.DisplayName,
                        contactEmail = participant.ContactEmail,
                        contactEmailVerified = true,
                        contactEmailVerifiedAt = participant.ContactEmailVerifiedAt,
                        createdAt = participant.CreatedAt
                    }),
                    PlatformUse.Done,
                    ParticipantId: participant.Id);
            },
            race: new Race("IX_Participants_PlatformRef", "Participants.PlatformRef", (_, ct) => RepeatOfAsync(ct)));

        static Dictionary<string, string[]> Validate(CreateParticipantBody body)
        {
            var errors = new Dictionary<string, string[]>();
            CheckPlatformRef(body.PlatformRef, errors);
            CheckContactEmail(body.ContactEmail, errors);
            if (body.DisplayName is { Length: > DisplayNameMax })
                errors["displayName"] = [$"At most {DisplayNameMax} characters."];
            else if (StoredText.HasNul(body.DisplayName))
                errors["displayName"] = [StoredText.NulFault("displayName")];
            return errors;
        }
    }

    private static async Task<IResult> SetContactAsync(HttpContext context, string sub, Power power)
    {
        if (await power.BeginAsync<ContactBody>(context, PlatformUse.ContactSet, ContactErrors, ContactWrites) is { } early)
            return early.Answer;

        var email = power.Body<ContactBody>().ContactEmail!;
        return await power.RunAsync(async (now, ct) =>
        {
            var id = await power.PlatformParticipantIdAsync(sub, ct);
            if (id is null)
                return Outcome.NotFound();

            // The email and its mark in one step; Version and UpdatedAt move as an admin edit's do.
            DateTimeOffset? at = now;
            var set = await power.Db.Participants
                .Where(p => p.Id == id && p.DeletedAt == null && p.PlatformRef != null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.ContactEmail, email)
                    .SetProperty(p => p.ContactEmailVerifiedAt, at)
                    .SetProperty(p => p.Version, p => p.Version + 1u)
                    .SetProperty(p => p.UpdatedAt, at), ct);
            if (set == 0)
                return Outcome.NotFound();

            return new Outcome(
                Results.Ok(new { participant = sub, contactEmail = email, contactEmailVerified = true, contactEmailVerifiedAt = at }),
                PlatformUse.Done,
                ParticipantId: id);
        });
    }

    private static Dictionary<string, string[]> ContactErrors(ContactBody body)
    {
        var errors = new Dictionary<string, string[]>();
        CheckContactEmail(body.ContactEmail, errors);
        return errors;
    }

    /// <summary>
    /// T28 (E4.1, E4.3, E6.1 power 1): the contact email of the participant's side of one negotiation,
    /// with its verified mark. In this order: the participant found (404) and its row held while it is
    /// active (409); the negotiation's row held, in any status, where it is a party and it is not
    /// removed (404); then its side as stored now. The address it holds already is a repeat in any
    /// status, and writes nothing, so a call sent again after a lost answer is right also when the deal
    /// was made in between. Otherwise only an open or paused negotiation takes it (409): the side is
    /// written, and the participant's own contact email with it, "the address used last", which its
    /// next negotiations start with.
    /// <para>
    /// The other side is not told: no event, no entry in a history, and the negotiation's
    /// <c>Version</c> does not move. Participant, then negotiation, is T21's lock order; an accept never
    /// waits for a participant's row, so the two cannot block each other for ever.
    /// </para>
    /// </summary>
    private static async Task<IResult> SetNegotiationContactAsync(
        HttpContext context,
        string sub,
        string id,
        Power power,
        IParticipantRepository participants,
        INegotiationRepository negotiations,
        TimeProvider clock)
    {
        if (await power.BeginAsync<ContactBody>(context, PlatformUse.NegotiationContactSet, ContactErrors, ContactWrites) is { } early)
            return early.Answer;

        var email = power.Body<ContactBody>().ContactEmail!;
        Guid? named = Guid.TryParse(id, out var parsed) ? parsed : null;

        return await power.RunAsync(async (_, ct) => await SetAsync(ct) with { NegotiationId = named });

        async Task<Outcome> SetAsync(CancellationToken ct)
        {
            if (await power.PlatformParticipantIdAsync(sub, ct) is not { } participantId)
                return Outcome.NotFound();

            if (await participants.ClaimForNewListingAsync(sub, ct) == 0)
            {
                return await power.PlatformParticipantIdAsync(sub, ct) is null
                    ? Outcome.NotFound()
                    : Outcome.Refused(Results.Conflict(new { error = ParticipantNotActive }), participantId);
            }

            if (named is not { } negotiationId || await negotiations.HoldForPartyAsync(negotiationId, sub, ct) == 0)
                return Outcome.NotFound(participantId);

            Outcome Set(DateTimeOffset verifiedAt, bool repeat) => new(
                Results.Ok(new
                {
                    participant = sub,
                    negotiationId,
                    contactEmail = email,
                    contactEmailVerified = true,
                    contactEmailVerifiedAt = verifiedAt,
                    repeat
                }),
                repeat ? PlatformUse.Repeat : PlatformUse.Done,
                ParticipantId: participantId);

            var state = await negotiations.GetContactStateAsync(negotiationId, sub, ct);
            if (state.Contact is { } stored && stored.Email == email)
                return Set(stored.VerifiedAt, repeat: true);

            // The time after the holds, which may have waited; as stored, so a repeat answers the same.
            var at = StrategyRules.ToStoredInstant(clock.GetUtcNow());
            if (state.EndedAs(at) is { } ended)
                return Outcome.Refused(Results.Conflict(new { error = ContactCanNoLongerChange, status = ended.ToString() }), participantId);

            await negotiations.SetContactAsync(negotiationId, sub, new VerifiedContact(email, at), at, ct);

            DateTimeOffset? mark = at;
            await power.Db.Participants
                .Where(p => p.Id == participantId && (p.ContactEmail != email || p.ContactEmailVerifiedAt == null))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.ContactEmail, email)
                    .SetProperty(p => p.ContactEmailVerifiedAt, mark)
                    .SetProperty(p => p.Version, p => p.Version + 1u)
                    .SetProperty(p => p.UpdatedAt, mark), ct);

            return Set(at, repeat: false);
        }
    }

    private static async Task<IResult> CreateBotAsync(HttpContext context, string sub, Power power, IParticipantRepository participants)
    {
        if (await power.BeginAsync<CreateBotBody>(context, PlatformUse.BotCreate, Validate, BotWrites) is { } early)
            return early.Answer;

        var body = power.Body<CreateBotBody>();
        var platformRef = body.PlatformRef!;
        var name = body.Name!.Trim();
        var scope = body.Scope!;

        async Task<Outcome> RefRefusalAsync(Guid? participantId, CancellationToken ct)
        {
            var botId = await power.Db.Bots.AsNoTracking()
                .Where(b => b.PlatformRef == platformRef)
                .Select(b => (Guid?)b.Id)
                .FirstOrDefaultAsync(ct);
            return Outcome.Refused(Results.Conflict(new { error = BotPlatformRefUsed, botId }), participantId, botId);
        }

        Guid? participantId = null;
        return await power.RunAsync(
            async (now, ct) =>
            {
                participantId = await power.PlatformParticipantIdAsync(sub, ct);
                if (participantId is not { } id)
                    return Outcome.NotFound();

                // The hold a new listing takes (active and not deleted), so two creates for one
                // participant, and a create and the operator's delete, run one after the other.
                if (await participants.ClaimForNewListingAsync(sub, ct) == 0)
                {
                    return await power.PlatformParticipantIdAsync(sub, ct) is null
                        ? Outcome.NotFound()
                        : Outcome.Refused(Results.Conflict(new { error = ParticipantNotActive }), id);
                }

                if (await power.Db.Bots.AnyAsync(b => b.PlatformRef == platformRef, ct))
                    return await RefRefusalAsync(id, ct);

                var live = await power.Db.Bots.CountAsync(b => b.ParticipantId == id && b.CancelledAt == null, ct);
                if (live >= Bot.MostPerParticipant)
                    return Outcome.Refused(Results.Conflict(new { error = MostBots }), id);

                var bot = Bot.Create(id, platformRef, name, scope, now);
                var (credential, rawKey) = ApiKeyCredential.CreateForBot(bot, now);
                power.Db.Bots.Add(bot);
                power.Db.ApiKeyCredentials.Add(credential);

                return new Outcome(
                    Results.Created($"/platform/bots/{bot.Id}", new
                    {
                        botId = bot.Id,
                        participant = sub,
                        name = bot.Name,
                        scope = bot.Scope,
                        apiKey = rawKey,
                        apiKeyPrefix = credential.KeyPrefix,
                        createdAt = bot.CreatedAt
                    }),
                    PlatformUse.Done,
                    ParticipantId: id,
                    BotId: bot.Id);
            },
            race: new Race("IX_Bots_PlatformRef", "Bots.PlatformRef", (_, ct) => RefRefusalAsync(participantId, ct)));

        static Dictionary<string, string[]> Validate(CreateBotBody body)
        {
            var errors = new Dictionary<string, string[]>();
            CheckPlatformRef(body.PlatformRef, errors);
            var name = body.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > Bot.NameMax || name.Any(char.IsControl))
                errors["name"] = [$"1 to {Bot.NameMax} characters after trimming, no control characters."];
            if (!Bot.IsScope(body.Scope))
                errors["scope"] = [$"'{Bot.ScopeFull}' or '{Bot.ScopeAssistant}'."];
            return errors;
        }
    }

    private static async Task<IResult> ReplaceBotKeyAsync(HttpContext context, string botId, Power power, CallerCheck callerCheck)
    {
        if (await power.BeginAsync<object>(context, PlatformUse.BotKeyReplace, validate: null) is { } early)
            return early.Answer;

        return await power.RunAsync(async (now, ct) =>
        {
            if (await power.BotAsync(botId, ct) is not { } bot)
                return Outcome.NotFound();

            // The bot's row held first: a second replace waits, then works on what this one
            // committed. Matching nothing means cancelled.
            if (await power.HoldBotAsync(bot.Id, now, cancel: false, ct) == 0)
                return Outcome.Refused(Results.Conflict(new { error = BotCancelled }), bot.ParticipantId, bot.Id);

            // Read after the hold: a deleted participant's bot is not re-keyed.
            var deleted = await power.Db.Participants.AsNoTracking()
                .Where(p => p.Id == bot.ParticipantId)
                .Select(p => p.DeletedAt)
                .FirstOrDefaultAsync(ct);
            if (deleted is not null)
                return Outcome.NotFound(bot.ParticipantId, bot.Id);

            var replaced = await power.RevokeLiveKeyAsync(bot.Id, now, ct);
            var (credential, rawKey) = ApiKeyCredential.CreateForBot(bot, now);
            power.Db.ApiKeyCredentials.Add(credential);

            return new Outcome(
                Results.Ok(new { botId = bot.Id, apiKey = rawKey, apiKeyPrefix = credential.KeyPrefix, replacedKeyPrefix = replaced?.KeyPrefix }),
                PlatformUse.Done,
                ParticipantId: bot.ParticipantId,
                BotId: bot.Id,
                AfterCommit: replaced is null ? null : () => callerCheck.DropKey(replaced.Id));
        });
    }

    private static async Task<IResult> CancelBotAsync(HttpContext context, string botId, Power power, CallerCheck callerCheck)
    {
        if (await power.BeginAsync<object>(context, PlatformUse.BotCancel, validate: null) is { } early)
            return early.Answer;

        return await power.RunAsync(async (now, ct) =>
        {
            if (await power.BotAsync(botId, ct) is not { } bot)
                return Outcome.NotFound();

            if (await power.HoldBotAsync(bot.Id, now, cancel: true, ct) == 0)
            {
                // Cancelled already: the same answer as the first time.
                var cancelledAt = await power.Db.Bots.AsNoTracking()
                    .Where(b => b.Id == bot.Id)
                    .Select(b => b.CancelledAt)
                    .FirstAsync(ct);
                return new Outcome(
                    Results.Ok(new { botId = bot.Id, cancelledAt }),
                    PlatformUse.Repeat,
                    ParticipantId: bot.ParticipantId,
                    BotId: bot.Id);
            }

            var revoked = await power.RevokeLiveKeyAsync(bot.Id, now, ct);
            return new Outcome(
                Results.Ok(new { botId = bot.Id, cancelledAt = now }),
                PlatformUse.Done,
                ParticipantId: bot.ParticipantId,
                BotId: bot.Id,
                AfterCommit: revoked is null ? null : () => callerCheck.DropKey(revoked.Id));
        });
    }

    private static async Task<IResult> IssuePassAsync(HttpContext context, Power power, JwtService jwtService, IFieldPolicy fieldPolicy)
    {
        if (await power.BeginAsync<PassBody>(context, PlatformUse.PassIssue, Validate) is { } early)
            return early.Answer;

        var body = power.Body<PassBody>();
        return await power.RunAsync(async (now, ct) =>
        {
            var participant = await power.Db.Participants.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Sub == body.Participant && p.PlatformRef != null && p.DeletedAt == null, ct);
            if (participant is null)
                return Outcome.NotFound();
            if (!participant.IsActive)
            {
                // T24 (E6.7, task document 3.2): the pass was asked for on this person's behalf, so
                // the suspension's reason is their own read, for the website to show them. The
                // Platform itself has no right on the field.
                var reason = SuspensionNotice.ReasonFor(FieldPrincipal.User(participant.Sub), participant, fieldPolicy);
                return Outcome.Refused(Results.Conflict(new SuspendedAnswer(ParticipantNotActive, reason)), participant.Id);
            }

            var hash = SessionHash(body.Session!);
            var (pass, jti, expiresAt) = jwtService.IssuePass(participant, hash, now);
            power.Db.PlatformPasses.Add(PlatformPass.Create(jti, participant.Id, hash, now, expiresAt));

            return new Outcome(
                Results.Created((string?)null, new { pass, participant = participant.Sub, expiresAt }),
                PlatformUse.Done,
                ParticipantId: participant.Id,
                PassJti: jti);
        });

        static Dictionary<string, string[]> Validate(PassBody body)
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(body.Participant) || body.Participant.Length > 256)
                errors["participant"] = ["A participant's sub."];
            else if (StoredText.HasNul(body.Participant))
                errors["participant"] = [StoredText.NulFault("participant")];
            CheckSession(body.Session, errors);
            return errors;
        }
    }

    private static async Task<IResult> EndSessionAsync(HttpContext context, Power power, IRevokedTokenRepository revokedTokens, CallerCheck callerCheck)
    {
        if (await power.BeginAsync<SessionBody>(context, PlatformUse.SessionEnd, Validate) is { } early)
            return early.Answer;

        var hash = SessionHash(power.Body<SessionBody>().Session!);
        return await power.RunAsync(async (now, ct) =>
        {
            // A pass is taken until its expiry plus the clock skew (JwtService.ValidatePassAsync), so
            // the end reaches every pass that can still be used, and its revoke lasts as long.
            var usableSince = now - JwtService.PassClockSkew;
            var passes = await power.Db.PlatformPasses.AsNoTracking()
                .Where(p => p.SessionHash == hash && p.ExpiresAt > usableSince)
                // One order for every end, so two ends of one session take the revoke keys alike and never deadlock.
                .OrderBy(p => p.Jti)
                .Select(p => new { p.Jti, p.ParticipantId, p.ExpiresAt })
                .ToListAsync(ct);
            var ids = passes.Select(p => p.ParticipantId).Distinct().ToList();
            var subs = await power.Db.Participants.AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.Sub })
                .ToDictionaryAsync(p => p.Id, p => p.Sub, ct);

            // Added only where absent: two ends at once, or an end racing a pass's own revoke,
            // each revoke a pass once and both answer 204.
            foreach (var pass in passes)
            {
                if (subs.TryGetValue(pass.ParticipantId, out var sub))
                    await revokedTokens.AddIfAbsentAsync(pass.Jti, sub, pass.ExpiresAt + JwtService.PassClockSkew, now, ct);
            }

            var jtis = passes.Select(p => p.Jti).ToList();
            return new Outcome(
                Results.NoContent(),
                PlatformUse.Done,
                ParticipantId: ids.Count == 1 ? ids[0] : null,
                AfterCommit: () =>
                {
                    foreach (var jti in jtis)
                        callerCheck.DropToken(jti);
                });
        });

        static Dictionary<string, string[]> Validate(SessionBody body)
        {
            var errors = new Dictionary<string, string[]>();
            CheckSession(body.Session, errors);
            return errors;
        }
    }

    // ---- Power 4: a rating (T49 task document 2.3) ----

    /// <summary>
    /// The body of the three sets, every member required. The score is read as a decimal, so a
    /// number that is not whole gets the score's own sentence; a number in quotes is not a number.
    /// </summary>
    private sealed record RatingBody(
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal? Score,
        string? Level,
        List<string?>? Reasons);

    /// <summary>
    /// What a set is about: its kind, its ID and its participant, as first read. Not
    /// <see cref="Reached"/>: the participant is deleted, or not one the Platform made (404).
    /// </summary>
    private sealed record RatedSubject(string Kind, Guid Id, Guid? ParticipantId, bool Reached)
    {
        public Guid? BotId => Kind == Rating.KindBot ? Id : null;

        public Guid? ListingId => Kind == Rating.KindListing ? Id : null;
    }

    private static Task<IResult> SetParticipantRatingAsync(
        HttpContext context, string sub, Power power, IParticipantRepository participants, IRatingRepository ratings)
        => SetRatingAsync(
            context,
            power,
            participants,
            ratings,
            findAsync: async ct => await power.PlatformParticipantIdAsync(sub, ct) is { } id
                ? new RatedSubject(Rating.KindParticipant, id, id, Reached: true)
                : null,
            againAsync: null,
            answer: (_, score, level, repeat) => new { participant = sub, score, level, repeat });

    private static Task<IResult> SetBotRatingAsync(
        HttpContext context, string botId, Power power, IParticipantRepository participants, IRatingRepository ratings)
        => SetRatingAsync(
            context,
            power,
            participants,
            ratings,
            findAsync: async ct =>
            {
                if (await power.BotAsync(botId, ct) is not { } bot)
                    return null;
                var reached = await power.Db.Participants.AsNoTracking()
                    .AnyAsync(p => p.Id == bot.ParticipantId && p.PlatformRef != null && p.DeletedAt == null, ct);
                return new RatedSubject(Rating.KindBot, bot.Id, bot.ParticipantId, reached);
            },
            againAsync: async (subject, ct) =>
                await power.Db.Bots.AsNoTracking().AnyAsync(b => b.Id == subject.Id && b.CancelledAt == null, ct)
                    ? null
                    : Outcome.Refused(Results.Conflict(new { error = BotCancelled })),
            answer: (subject, score, level, repeat) => new { botId = subject.Id, score, level, repeat });

    private static Task<IResult> SetListingRatingAsync(
        HttpContext context, string id, Power power, IParticipantRepository participants, IRatingRepository ratings)
        => SetRatingAsync(
            context,
            power,
            participants,
            ratings,
            findAsync: async ct =>
            {
                if (!Guid.TryParse(id, out var listingId))
                    return null;
                var owner = await power.Db.Artifacts.AsNoTracking()
                    .Where(a => a.Id == listingId && a.DeletedAt == null)
                    .Select(a => a.OwnerParticipantId)
                    .FirstOrDefaultAsync(ct);
                if (owner is null)
                    return null;
                var participantId = await power.PlatformParticipantIdAsync(owner, ct);
                return new RatedSubject(Rating.KindListing, listingId, participantId, Reached: participantId is not null);
            },
            // The operator can remove the listing, or move it to another owner, with no hold on a
            // participant: only a listing still of the held participant is rated. The Platform sends
            // again, and the new owner is then found and held.
            againAsync: async (subject, ct) =>
                await power.Db.Artifacts.AsNoTracking().AnyAsync(
                    a => a.Id == subject.Id
                         && a.DeletedAt == null
                         && power.Db.Participants.Any(p => p.Id == subject.ParticipantId && p.Sub == a.OwnerParticipantId),
                    ct)
                    ? null
                    : Outcome.NotFound(),
            answer: (subject, score, level, repeat) => new { listingId = subject.Id, score, level, repeat });

    /// <summary>
    /// One set of power 4, in this order (task document 2.3): the subject and its participant found
    /// (404); the participant's row held, not deleted (404), so every set on a participant, its bots
    /// and its listings runs one after the other; a bot or a listing read again under the hold
    /// (<paramref name="againAsync"/>); a bot above its participant refused (409, E10.4); the rating
    /// written, or nothing when it is already exactly this one; for a participant, its bots that
    /// stand above it lowered; the row of the use. So no bot's stored level is above its
    /// participant's at any commit.
    /// <para>
    /// Two first sets of one listing whose owner is moved between them can hold two participants.
    /// The second insert then meets the ratings' key, and the set is run once more, where it finds
    /// the first one's row and changes it.
    /// </para>
    /// </summary>
    private static async Task<IResult> SetRatingAsync(
        HttpContext context,
        Power power,
        IParticipantRepository participants,
        IRatingRepository ratings,
        Func<CancellationToken, Task<RatedSubject?>> findAsync,
        Func<RatedSubject, CancellationToken, Task<Outcome?>>? againAsync,
        Func<RatedSubject, int, string, bool, object> answer)
    {
        if (await power.BeginAsync<RatingBody>(context, PlatformUse.RatingSet, Validate, RatingWrites) is { } early)
            return early.Answer;

        var body = power.Body<RatingBody>();
        var score = (int)body.Score!.Value;
        var level = body.Level!;
        var reasons = Rating.ToStored(body.Reasons!);

        return await power.RunAsync(SetAsync, race: new Race(Rating.KeyName, RatingKeyColumns, SetAsync));

        async Task<Outcome> SetAsync(DateTimeOffset now, CancellationToken ct)
        {
            if (await findAsync(ct) is not { } subject)
                return Outcome.NotFound();

            Outcome Of(Outcome outcome)
                => outcome with { ParticipantId = subject.ParticipantId, BotId = subject.BotId, ArtifactId = subject.ListingId };

            if (!subject.Reached || subject.ParticipantId is not { } participantId || await participants.HoldAsync(participantId, ct) == 0)
                return Of(Outcome.NotFound());

            if (againAsync is not null && await againAsync(subject, ct) is { } gone)
                return Of(gone);

            if (subject.Kind == Rating.KindBot)
            {
                var own = await ratings.GetAsync(Rating.KindParticipant, participantId, ct);
                if (!RatingLevels.BotMayStandAt(level, own?.Level))
                    return Of(Outcome.Refused(Results.Conflict(new { error = BotAboveItsParticipant })));
            }

            var stored = await ratings.GetAsync(subject.Kind, subject.Id, ct);
            var repeat = stored is not null && stored.Is(score, level, reasons);
            if (stored is null)
                await ratings.AddAsync(Rating.Create(subject.Kind, subject.Id, score, level, body.Reasons!, now), ct);
            else if (!repeat)
                await ratings.ReplaceAsync(subject.Kind, subject.Id, score, level, reasons, now, ct);

            if (subject.Kind == Rating.KindParticipant)
                await ratings.LowerBotsAsync(participantId, level, now, ct);

            return Of(new Outcome(Results.Ok(answer(subject, score, level, repeat)), repeat ? PlatformUse.Repeat : PlatformUse.Done));
        }

        static Dictionary<string, string[]> Validate(RatingBody body)
        {
            var errors = new Dictionary<string, string[]>();
            if (!Rating.IsScore(body.Score))
                errors["score"] = [Rating.ScoreFault];
            if (!RatingLevels.IsLevel(body.Level))
                errors["level"] = [Rating.LevelFault];
            if (Rating.FaultOf(body.Reasons) is { } fault)
                errors["reasons"] = [fault];
            return errors;
        }
    }

    // ---- Body rules (task document 3.2) ----

    private static void CheckPlatformRef(string? value, Dictionary<string, string[]> errors)
    {
        if (value is null || !PlatformRefForm().IsMatch(value))
            errors["platformRef"] = ["1 to 64 characters of A-Z a-z 0-9 . _ : -"];
    }

    private static void CheckContactEmail(string? value, Dictionary<string, string[]> errors)
    {
        if (!IsEmailForm(value))
            errors["contactEmail"] = [$"At most {Participant.ContactEmailMax} characters, one @, no spaces or control characters."];
    }

    /// <summary>The form only: at most 256 characters, one <c>@</c> with text on each side, no space or control character.</summary>
    public static bool IsEmailForm(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > Participant.ContactEmailMax)
            return false;
        if (value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return false;
        var at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && at < value.Length - 1;
    }

    private static void CheckSession(string? value, Dictionary<string, string[]> errors)
    {
        if (value is null || value.Length is < SessionMin or > SessionMax || value.Any(c => c < 0x20 || c > 0x7E))
            errors["session"] = [$"{SessionMin} to {SessionMax} printable characters."];
    }

    // ---- The shared steps ----

    /// <summary>What a power's work decided: the answer, the outcome for its row, the IDs it concerned.</summary>
    private sealed record Outcome(
        IResult Answer,
        string Kind,
        Guid? ParticipantId = null,
        Guid? BotId = null,
        string? PassJti = null,
        Action? AfterCommit = null,
        Guid? ArtifactId = null,
        Guid? NegotiationId = null)
    {
        public bool Commits => Kind is PlatformUse.Done or PlatformUse.Repeat;

        public static Outcome NotFound(Guid? participantId = null, Guid? botId = null)
            => new(Results.NotFound(), PlatformUse.NotFound, participantId, botId);

        public static Outcome Refused(IResult answer, Guid? participantId = null, Guid? botId = null)
            => new(answer, PlatformUse.Refused, participantId, botId);
    }

    /// <summary>
    /// A create race: the unique index (T49: or the ratings' primary key) whose refusal sends the
    /// call to a second transaction that forms the answer. Matched by
    /// <see cref="DoorwayMoveRunner.IsKeyClash"/>, which takes a unique index as
    /// <see cref="DatabaseErrors.IsUniqueViolationOfIndex"/> does, and SQLite's primary-key code too.
    /// </summary>
    private sealed record Race(string Index, string SqliteColumns, Func<DateTimeOffset, CancellationToken, Task<Outcome>> AnswerAsync);

    private sealed record Early(IResult Answer);

    private sealed record LiveKey(Guid Id, string KeyPrefix);

    /// <summary>One power call: its checks before the work, the work's transaction, and its row.</summary>
    private sealed class Power
    {
        private readonly IEngineUnitOfWork _unitOfWork;
        private readonly IFieldPolicy _fieldPolicy;
        private readonly TimeProvider _clock;
        private readonly PlatformSignatureWarnings _warnings;
        private readonly ILogger _logger;
        private HttpContext? _context;
        private PlatformCall? _call;
        private string _power = string.Empty;
        private object? _body;

        public Power(DealowareDbContext db, IEngineUnitOfWork unitOfWork, IFieldPolicy fieldPolicy, TimeProvider clock, PlatformSignatureWarnings warnings, ILoggerFactory loggers)
        {
            Db = db;
            _unitOfWork = unitOfWork;
            _fieldPolicy = fieldPolicy;
            _clock = clock;
            _warnings = warnings;
            _logger = loggers.CreateLogger("Dealoware.Api.Platform");
        }

        public DealowareDbContext Db { get; }

        public T Body<T>() => (T)_body!;

        /// <summary>
        /// The checks before any work: a signed call with no <c>Authorization</c> (401), a valid
        /// body (400), a nonce not used before (401). Null when the call may go on.
        /// </summary>
        public async Task<Early?> BeginAsync<T>(HttpContext context, string power, Func<T, Dictionary<string, string[]>>? validate, IReadOnlyList<FieldClass>? writes = null)
            where T : class
        {
            _context = context;
            _power = power;
            var address = SpeedAddressText(context);

            _call = PlatformSignature.CallOf(context);
            if (_call is null || context.Request.Headers.ContainsKey(HeaderNames.Authorization))
            {
                _warnings.Report(_logger, _clock, address, PlatformSignature.Form);
                return new Early(Unauthorized(context));
            }

            // The Platform's writes go through the privacy rules as every caller's do (403, no row).
            var principal = FieldPrincipal.Platform(_call.KeyId);
            foreach (var fieldClass in writes ?? [])
            {
                if (!_fieldPolicy.Evaluate(principal, fieldClass, FieldAction.Write, WritesContext))
                    return new Early(Results.Json(new { error = NotThePlatformsField }, statusCode: StatusCodes.Status403Forbidden));
            }

            if (validate is not null)
            {
                T? body;
                try
                {
                    body = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, BodyJson, context.RequestAborted);
                }
                catch (JsonException)
                {
                    body = null;
                }

                if (body is null)
                    return new Early(Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["A JSON object."] }));

                var errors = validate(body);
                if (errors.Count > 0)
                    return new Early(Results.ValidationProblem(errors));
                _body = body;
            }

            if (await Db.PlatformUses.AsNoTracking().AnyAsync(u => u.PlatformKeyId == _call.KeyId && u.Nonce == _call.Nonce, context.RequestAborted))
                return Replay();

            return null;
        }

        /// <summary>
        /// The work in one transaction. Done and repeat commit with the row; refused and not found
        /// roll back and write the row alone; a create race forms its answer, with the row, anew.
        /// </summary>
        public async Task<IResult> RunAsync(Func<DateTimeOffset, CancellationToken, Task<Outcome>> work, Race? race = null)
        {
            var context = _context!;
            var call = _call!;
            var ct = context.RequestAborted;
            var now = _clock.GetUtcNow();
            Outcome? outcome = null;
            var raced = false;

            try
            {
                await _unitOfWork.ExecuteAsync(async token =>
                {
                    outcome = await work(now, token);
                    if (!outcome.Commits)
                        return false;
                    Db.PlatformUses.Add(RowOf(outcome, call, now));
                    return true;
                }, ct);
            }
            catch (Exception ex) when (IsNonce(ex))
            {
                return Replay().Answer;
            }
            catch (Exception ex) when (race is not null && DoorwayMoveRunner.IsKeyClash(ex, race.Index, race.SqliteColumns))
            {
                raced = true;
            }

            if (raced || !outcome!.Commits)
            {
                try
                {
                    await _unitOfWork.ExecuteAsync(async token =>
                    {
                        if (raced)
                            outcome = await race!.AnswerAsync(now, token);
                        Db.PlatformUses.Add(RowOf(outcome!, call, now));
                        return true;
                    }, ct);
                }
                catch (Exception ex) when (IsNonce(ex))
                {
                    return Replay().Answer;
                }
            }

            outcome!.AfterCommit?.Invoke();
            return outcome.Answer;
        }

        public Task<Guid?> PlatformParticipantIdAsync(string sub, CancellationToken ct)
            => Db.Participants.AsNoTracking()
                .Where(p => p.Sub == sub && p.PlatformRef != null && p.DeletedAt == null)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(ct);

        public async Task<Bot?> BotAsync(string botId, CancellationToken ct)
        {
            if (!Guid.TryParse(botId, out var id))
                return null;
            return await Db.Bots.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);
        }

        /// <summary>The bot's row held: its <c>Version</c> moved while it is not cancelled (and, to cancel, <c>CancelledAt</c> set).</summary>
        public Task<int> HoldBotAsync(Guid botId, DateTimeOffset now, bool cancel, CancellationToken ct)
        {
            DateTimeOffset? at = now;
            var bots = Db.Bots.Where(b => b.Id == botId && b.CancelledAt == null);
            return cancel
                ? bots.ExecuteUpdateAsync(s => s
                    .SetProperty(b => b.Version, b => b.Version + 1u)
                    .SetProperty(b => b.UpdatedAt, at)
                    .SetProperty(b => b.CancelledAt, at), ct)
                : bots.ExecuteUpdateAsync(s => s
                    .SetProperty(b => b.Version, b => b.Version + 1u)
                    .SetProperty(b => b.UpdatedAt, at), ct);
        }

        /// <summary>The bot's live key revoked (under the bot's hold); the key, or null when it had none.</summary>
        public async Task<LiveKey?> RevokeLiveKeyAsync(Guid botId, DateTimeOffset now, CancellationToken ct)
        {
            var live = await Db.ApiKeyCredentials.AsNoTracking()
                .Where(k => k.BotId == botId && k.RevokedAt == null)
                .Select(k => new LiveKey(k.Id, k.KeyPrefix))
                .FirstOrDefaultAsync(ct);
            if (live is null)
                return null;

            DateTimeOffset? at = now;
            await Db.ApiKeyCredentials
                .Where(k => k.Id == live.Id && k.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, at), ct);
            return live;
        }

        private PlatformUse RowOf(Outcome outcome, PlatformCall call, DateTimeOffset now)
        {
            var requestId = Activity.Current?.TraceId.ToHexString() ?? _context!.TraceIdentifier;
            if (requestId.Length > PlatformUse.RequestIdMax)
                requestId = requestId[..PlatformUse.RequestIdMax];
            return PlatformUse.Record(_power, outcome.Kind, call.KeyId, call.Nonce, now, outcome.ParticipantId, outcome.BotId, outcome.PassJti, requestId, outcome.ArtifactId, outcome.NegotiationId);
        }

        private Early Replay()
        {
            _warnings.Report(_logger, _clock, SpeedAddressText(_context!), PlatformSignature.Replay);
            return new Early(Unauthorized(_context!));
        }

        private static bool IsNonce(Exception ex) => DatabaseErrors.IsUniqueViolationOfIndex(ex, PlatformUse.NonceIndex, NonceColumns);

        private static string SpeedAddressText(HttpContext context)
            => Speed.SpeedLimitMiddleware.MaskedAddress(Dealoware.Infrastructure.Speed.SpeedAddress.Text(context.Connection.RemoteIpAddress));
    }

    private static IResult Unauthorized(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = PlatformSignature.Challenge;
        return Results.Unauthorized();
    }
}
