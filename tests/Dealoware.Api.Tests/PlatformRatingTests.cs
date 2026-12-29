using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Platform;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Platform;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>The class's host: the Platform's test host, with a PostgreSQL database of its own.</summary>
public sealed class PlatformRatingHost : PlatformTestHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_platform_rating";
}

/// <summary>
/// T49-02 to T49-09, T49-11's refused key and T49-31 (E6.1 power 4, E10.1, E10.4, T49 task document
/// 2.3, 2.8): the Platform sets the rating of a participant, a bot or a listing. A first set, a
/// change and a repeat; every refusal of the body, naming its member; the subjects that are not
/// found; a cancelled bot and a suspended participant; the signature; the one row of each use, with
/// no rating in it; the cap on a bot, and the lowering of the bots when their participant falls; a
/// first row the key refuses. No log line holds a score, a level or a reason. Runs on both databases
/// (the PostgreSQL CI job runs it by name).
/// </summary>
[Collection("WebAppTests")]
public class PlatformRatingTests : IClassFixture<PlatformRatingHost>
{
    private const string Reason = "Most of your deals went through.";

    private readonly PlatformRatingHost _host;

    public PlatformRatingTests(PlatformRatingHost host)
    {
        _host = host;
    }

    // ---- helpers ----

    private sealed record Subject(string Kind, Guid Id, string Path)
    {
        public string Target => $"/platform/{Path}/rating";
    }

    private static Subject OfParticipant(string sub, Guid id) => new(Rating.KindParticipant, id, $"participants/{sub}");

    private static Subject OfBot(Guid id) => new(Rating.KindBot, id, $"bots/{id}");

    private static Subject OfListing(Guid id) => new(Rating.KindListing, id, $"listings/{id}");

    private sealed record Rated(Subject Participant, Subject Bot, Subject Listing, string Sub, HttpClient Client);

    /// <summary>A participant of the Platform with a <c>full</c> bot and a listing of its own.</summary>
    private static async Task<Rated> SubjectsAsync(PlatformTestHost host)
    {
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var client = KeyClient(host, bot.ApiKey);
        var listing = await ListingTestHarness.CreateIdAsync(client);
        return new Rated(OfParticipant(sub, id), OfBot(bot.BotId), OfListing(listing), sub, client);
    }

    private static object Body(int score, string level, params string[] reasons)
        => new { score, level, reasons = reasons.Length == 0 ? [Reason] : reasons };

    private static Task<HttpResponseMessage> SetAsync(PlatformTestHost host, Subject subject, int score, string level, params string[] reasons)
        => SignedAsync(host, HttpMethod.Put, subject.Target, Body(score, level, reasons));

    /// <summary>A set that must be taken; whether it was a repeat.</summary>
    private static async Task<bool> SetOkAsync(PlatformTestHost host, Subject subject, int score, string level, params string[] reasons)
    {
        using var response = await SetAsync(host, subject, score, level, reasons);
        return (await JsonOf(response, HttpStatusCode.OK)).GetProperty("repeat").GetBoolean();
    }

    private static Task<Rating?> RowAsync(PlatformTestHost host, Subject subject)
        => host.ReadAsync(db => db.Ratings.AsNoTracking().SingleOrDefaultAsync(r => r.Kind == subject.Kind && r.SubjectId == subject.Id));

    /// <summary>The stored rating as one text, its times and version with it; <c>none</c> with no row.</summary>
    private static async Task<string> StoredAsync(PlatformTestHost host, Subject subject)
        => await RowAsync(host, subject) is { } r
            ? $"{r.Score} {r.Level} {r.ReasonsJson} {r.CreatedAt.UtcTicks} {r.UpdatedAt?.UtcTicks} v{r.Version}"
            : "none";

    private static async Task<string?> LevelAsync(PlatformTestHost host, Subject subject) => (await RowAsync(host, subject))?.Level;

    /// <summary>The rating's stored name set past the engine, as a later step's change of the list would leave it.</summary>
    private static Task StoreLevelAsync(PlatformTestHost host, Subject subject, string level)
        => host.ReadAsync(db => db.Ratings.Where(r => r.Kind == subject.Kind && r.SubjectId == subject.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Level, level)));

    private static Task<PlatformUse?> UseOfAsync(PlatformTestHost host, SignedCall call)
    {
        var nonce = PlatformSignatureTests.Part(call.Header, "n");
        return host.ReadAsync(db => db.PlatformUses.AsNoTracking().SingleOrDefaultAsync(u => u.Nonce == nonce));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal((status, JsonSerializer.Serialize(new { error })), (response.StatusCode, JsonSerializer.Serialize(new { error = JsonDocument.Parse(text).RootElement.GetProperty("error").GetString() })));
        Assert.Single(JsonDocument.Parse(text).RootElement.EnumerateObject());
    }

    // ---- T49-02: a first set, a repeat and a change, on each route ----

    [Theory]
    [InlineData(Rating.KindParticipant, "participant")]
    [InlineData(Rating.KindBot, "botId")]
    [InlineData(Rating.KindListing, "listingId")]
    public async Task T49_02_AFirstSet_ARepeat_AndAChange(string kind, string member)
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        var subject = kind switch { Rating.KindBot => rated.Bot, Rating.KindListing => rated.Listing, _ => rated.Participant };
        // Under a participant at the top, so a bot may stand anywhere.
        if (kind == Rating.KindBot)
            Assert.False(await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted));

        // The first set: stored as sent, the reasons trimmed and in order.
        var first = Sign(host, HttpMethod.Put, subject.Target, Body(720, RatingLevels.Known, "  Most of your deals went through. ", "You answer fast."));
        using (var response = await SendAsync(host, first))
        {
            var body = await JsonOf(response, HttpStatusCode.OK);
            Assert.Equal([member, "score", "level", "repeat"], body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(kind == Rating.KindParticipant ? rated.Sub : subject.Id.ToString(), body.GetProperty(member).GetString());
            Assert.Equal((720, "known", false), (body.GetProperty("score").GetInt32(), body.GetProperty("level").GetString(), body.GetProperty("repeat").GetBoolean()));
        }

        var stored = (await RowAsync(host, subject))!;
        Assert.Equal((720, RatingLevels.Known, 0u, (DateTimeOffset?)null), (stored.Score, stored.Level, stored.Version, stored.UpdatedAt));
        Assert.Equal(["Most of your deals went through.", "You answer fast."], stored.Reasons);
        Assert.Equal(PlatformUse.Done, (await UseOfAsync(host, first))!.Outcome);

        // The same again, later: a repeat, which leaves the row as it was.
        var before = await StoredAsync(host, subject);
        host.Clock.Move(TimeSpan.FromMinutes(2));
        var again = Sign(host, HttpMethod.Put, subject.Target, Body(720, RatingLevels.Known, "Most of your deals went through.", "You answer fast."));
        using (var response = await SendAsync(host, again))
            Assert.True((await JsonOf(response, HttpStatusCode.OK)).GetProperty("repeat").GetBoolean());
        Assert.Equal(before, await StoredAsync(host, subject));
        Assert.Equal(PlatformUse.Repeat, (await UseOfAsync(host, again))!.Outcome);

        // A change of any one part: the row is replaced in place, its first time kept.
        var version = 0u;
        foreach (var (score, level, reasons) in new[]
                 {
                     (721, RatingLevels.Known, new[] { "Most of your deals went through.", "You answer fast." }),
                     (721, RatingLevels.New, new[] { "Most of your deals went through.", "You answer fast." }),
                     (721, RatingLevels.New, new[] { "You answer fast.", "Most of your deals went through." }),
                     (0, RatingLevels.Low, new[] { "Two deals did not go through." }),
                 })
        {
            host.Clock.Move(TimeSpan.FromMinutes(1));
            var change = Sign(host, HttpMethod.Put, subject.Target, Body(score, level, reasons));
            using (var response = await SendAsync(host, change))
            {
                var body = await JsonOf(response, HttpStatusCode.OK);
                Assert.Equal((score, level, false), (body.GetProperty("score").GetInt32(), body.GetProperty("level").GetString(), body.GetProperty("repeat").GetBoolean()));
            }

            var row = (await RowAsync(host, subject))!;
            Assert.Equal((score, level, ++version, stored.CreatedAt), (row.Score, row.Level, row.Version, row.CreatedAt));
            Assert.Equal(reasons, row.Reasons);
            Assert.True(row.UpdatedAt > stored.CreatedAt.AddMinutes(2), $"{row.UpdatedAt}");
            Assert.Equal(PlatformUse.Done, (await UseOfAsync(host, change))!.Outcome);
        }

        // Only this subject has a rating (the bot's participant was given one above).
        foreach (var other in new[] { rated.Participant, rated.Bot, rated.Listing }.Where(s => s != subject && !(kind == Rating.KindBot && s == rated.Participant)))
            Assert.Null(await RowAsync(host, other));
    }

    // ---- T49-03: every 400, each naming its member ----

    private const string ScoreFault = "score must be a whole number from 0 to 1000.";
    private const string LevelFault = "level must be one of: low, new, known, trusted.";
    private const string ReasonsFault = "reasons must be 1 to 5 texts of 1 to 200 characters each.";
    private const string ContactFault = "reasons cannot contain contact details.";
    private const string NotAnObject = "A JSON object.";

    private static readonly (string Json, string Member, string Fault)[] RefusedBodies =
    [
        ("""{"score":-1,"level":"known","reasons":["x"]}""", "score", ScoreFault),
        ("""{"score":1001,"level":"known","reasons":["x"]}""", "score", ScoreFault),
        ("""{"score":12.5,"level":"known","reasons":["x"]}""", "score", ScoreFault),
        ("""{"score":null,"level":"known","reasons":["x"]}""", "score", ScoreFault),
        ("""{"level":"known","reasons":["x"]}""", "score", ScoreFault),
        ("""{"score":1,"level":"gold","reasons":["x"]}""", "level", LevelFault),
        ("""{"score":1,"level":"Known","reasons":["x"]}""", "level", LevelFault),
        ("""{"score":1,"level":"","reasons":["x"]}""", "level", LevelFault),
        ("""{"score":1,"reasons":["x"]}""", "level", LevelFault),
        ("""{"score":1,"level":"known"}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":[]}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":["1","2","3","4","5","6"]}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":["x"," "]}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":[null]}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":["a\u0007b"]}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":["a\u0000b"]}""", "reasons", ReasonsFault),
        ($$"""{"score":1,"level":"known","reasons":["{{new string('a', 201)}}"]}""", "reasons", ReasonsFault),
        ("""{"score":1,"level":"known","reasons":["x","Write to buyer@example.com."]}""", "reasons", ContactFault),
        ("""{"score":1,"level":"known","reasons":["See https://example.com/a."]}""", "reasons", ContactFault),
        ("""{"score":1,"level":"known","reasons":["Call 512 555 0123."]}""", "reasons", ContactFault),
        // A value of the wrong JSON type, as in every power's body; a number in quotes is one.
        ("""{"score":"720","level":"known","reasons":["x"]}""", "body", NotAnObject),
        ("""{"score":1,"level":2,"reasons":["x"]}""", "body", NotAnObject),
        ("""{"score":1,"level":"known","reasons":"x"}""", "body", NotAnObject),
        ("""{"score":1,"level":"known","reasons":[5]}""", "body", NotAnObject),
        ("""[]""", "body", NotAnObject),
        ("""null""", "body", NotAnObject),
        ("", "body", NotAnObject),
    ];

    [Fact]
    public async Task T49_03_ARefusedBody_Is400NamingItsMember_OnEveryRoute_AndNothingIsStored()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        foreach (var (json, member, fault) in RefusedBodies)
        {
            foreach (var subject in new[] { rated.Participant, rated.Bot, rated.Listing })
            {
                var call = Sign(host, HttpMethod.Put, subject.Target, Encoding.UTF8.GetBytes(json));
                using var response = await SendAsync(host, call);
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{subject.Kind} {json}: {(int)response.StatusCode} {text}");
                var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors").EnumerateObject().Select(e => (e.Name, string.Join('|', e.Value.EnumerateArray().Select(v => v.GetString())))).ToArray();
                Assert.True(errors.SequenceEqual([(member, fault)]), $"{subject.Kind} {json}: {text}");
                Assert.Null(await UseOfAsync(host, call));
            }
        }

        foreach (var subject in new[] { rated.Participant, rated.Bot, rated.Listing })
            Assert.Null(await RowAsync(host, subject));
    }

    [Fact]
    public async Task T49_03_EveryMemberWrong_IsNamedAtOnce()
    {
        var host = _host;
        var (sub, id) = await CreateParticipantAsync(host);
        foreach (var json in new[] { "{}", """{"score":2000,"level":"best","reasons":[]}""" })
        {
            using var response = await SignedAsync(host, HttpMethod.Put, OfParticipant(sub, id).Target, Encoding.UTF8.GetBytes(json));
            await DoorwayTestSupport.AssertFaultsAsync(response, ("score", ScoreFault), ("level", LevelFault), ("reasons", ReasonsFault));
        }

        Assert.Null(await RowAsync(host, OfParticipant(sub, id)));
    }

    // ---- T49-04: the subjects that are not found ----

    [Fact]
    public async Task T49_04_ASubjectThatIsNotFound_Is404_WithNoRating_AndItsUseIsNotFound()
    {
        var host = _host;
        var deleted = await SubjectsAsync(host);
        await PlatformParticipantTests.SoftDeleteAsync(host, deleted.Sub);
        var own = await UnmarkedPartyAsync(host);
        var ownId = await host.ReadAsync(db => db.Participants.Where(p => p.Sub == own.Sub).Select(p => p.Id).SingleAsync());
        await StoredBotKeyAsync(host, own.Sub, "full");
        var ownBot = await host.ReadAsync(db => db.Bots.Where(b => b.ParticipantId == ownId).Select(b => b.Id).SingleAsync());
        await MarkVerifiedAsync(host, own.Sub);
        var ownListing = await ListingTestHarness.CreateIdAsync(own.Client);
        var live = await SubjectsAsync(host);
        await ListingTestHarness.SetRemovedAsync(host, live.Listing.Id);

        // What the use names: the subject and its participant when the engine found them, and
        // nothing when it did not.
        var cases = new (string What, string Path, Subject? Subject, Guid? Participant, Guid? Bot, Guid? Listing)[]
        {
            ("an unknown participant", $"participants/participant:{Guid.NewGuid()}", null, null, null, null),
            ("a deleted participant", deleted.Participant.Path, deleted.Participant, null, null, null),
            ("a participant the Platform did not make", $"participants/{own.Sub}", OfParticipant(own.Sub, ownId), null, null, null),
            ("an unknown bot", $"bots/{Guid.NewGuid()}", null, null, null, null),
            ("a bot ID that is none", "bots/not-an-id", null, null, null, null),
            ("a deleted participant's bot", deleted.Bot.Path, deleted.Bot, deleted.Participant.Id, deleted.Bot.Id, null),
            ("a bot of a participant the Platform did not make", $"bots/{ownBot}", OfBot(ownBot), ownId, ownBot, null),
            ("an unknown listing", $"listings/{Guid.NewGuid()}", null, null, null, null),
            ("a listing ID that is none", "listings/not-an-id", null, null, null, null),
            ("a removed listing", live.Listing.Path, live.Listing, null, null, null),
            ("a deleted participant's listing", deleted.Listing.Path, deleted.Listing, null, null, deleted.Listing.Id),
            ("a listing of a participant the Platform did not make", $"listings/{ownListing}", OfListing(ownListing), null, null, ownListing),
        };
        foreach (var c in cases)
        {
            var call = Sign(host, HttpMethod.Put, $"/platform/{c.Path}/rating", Body(500, RatingLevels.New));
            using var response = await SendAsync(host, call);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{c.What}: {(int)response.StatusCode}");
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
            var use = (await UseOfAsync(host, call))!;
            Assert.True(
                (PlatformUse.RatingSet, PlatformUse.NotFound, c.Participant, c.Bot, c.Listing) == (use.Power, use.Outcome, use.ParticipantId, use.BotId, use.ArtifactId),
                $"{c.What}: {use.Power} {use.Outcome} {use.ParticipantId} {use.BotId} {use.ArtifactId}");
            if (c.Subject is { } subject)
                Assert.Null(await RowAsync(host, subject));
        }
    }

    // ---- T49-05: a cancelled bot, a suspended participant, a listing in any status ----

    [Fact]
    public async Task T49_05_ACancelledBot_Is409_AndItsStoredRatingStays()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        await SetOkAsync(host, rated.Bot, 300, RatingLevels.New);
        var before = await StoredAsync(host, rated.Bot);
        using (var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/{rated.Bot.Path}/cancel"))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var call = Sign(host, HttpMethod.Put, rated.Bot.Target, Body(200, RatingLevels.Low));
        using var response = await SendAsync(host, call);

        await AssertRefusedAsync(response, HttpStatusCode.Conflict, "The bot is cancelled.");
        Assert.Equal(before, await StoredAsync(host, rated.Bot));
        var use = (await UseOfAsync(host, call))!;
        Assert.Equal((PlatformUse.Refused, (Guid?)rated.Participant.Id, (Guid?)rated.Bot.Id, (Guid?)null), (use.Outcome, use.ParticipantId, use.BotId, use.ArtifactId));
    }

    [Fact]
    public async Task T49_05_ASuspendedParticipant_ItsBotAndItsListing_CanBeRated()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        await PlatformParticipantTests.DeactivateAsync(host, rated.Sub);

        foreach (var subject in new[] { rated.Participant, rated.Bot, rated.Listing })
        {
            Assert.False(await SetOkAsync(host, subject, 100, RatingLevels.Low));
            Assert.Equal(RatingLevels.Low, await LevelAsync(host, subject));
        }

        // The set does not end the suspension.
        Assert.False(await host.ReadAsync(db => db.Participants.Where(p => p.Id == rated.Participant.Id).Select(p => p.IsActive).SingleAsync()));
    }

    [Fact]
    public async Task T49_05_AListing_CanBeRated_InEveryStatusButRemoved()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        var score = 0;
        foreach (var status in Enum.GetValues<ListingStatus>().Where(s => s != ListingStatus.Removed))
        {
            await ListingTestHarness.SetStatusAsync(host, rated.Listing.Id, status);
            Assert.False(await SetOkAsync(host, rated.Listing, ++score, RatingLevels.Trusted));
            Assert.Equal(score, (await RowAsync(host, rated.Listing))!.Score);
        }

        Assert.True(score >= 5, $"{score} statuses");
    }

    // ---- T49-06: only the Platform's signed call ----

    [Fact]
    public async Task T49_06_OnlyTheSignedCall_SetsARating_EveryOtherCallerIsRefused_WithNothingStored()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        var bot = await CreateBotAsync(host, rated.Sub);
        var assistant = await CreateBotAsync(host, rated.Sub, "assistant");
        var pass = await IssuePassAsync(host, rated.Sub, NewSession());
        var token = await SpeedTestSupport.TokenAsync(host, bot.ApiKey);
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        var uses = await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.Power == PlatformUse.RatingSet));

        foreach (var subject in new[] { rated.Participant, rated.Bot, rated.Listing })
        {
            var body = Json(Body(900, RatingLevels.New));

            // Unsigned: with no credential, a key, an assistant's key, a token, a pass, an admin session.
            // An assistant's key is refused before the route, as everywhere outside the doorway
            // (403), and so is a pass with no signature beside it (its own 401).
            foreach (var authorization in new[] { null, $"ApiKey {bot.ApiKey}", $"Bearer {token}", $"Bearer {pass}", $"ApiKey {assistant.ApiKey}" })
            {
                using var client = host.ClientFrom();
                using var request = new HttpRequestMessage(HttpMethod.Put, subject.Target) { Content = new ByteArrayContent(body) };
                if (authorization is not null)
                    request.Headers.TryAddWithoutValidation("Authorization", authorization);
                using var response = await client.SendAsync(request);
                if (authorization == $"ApiKey {assistant.ApiKey}")
                    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                else
                    await AssertUnauthorizedAsync(response, thePlatforms: authorization != $"Bearer {pass}");
            }

            // The console's host serves no route of the Platform; the session's cookie signs nothing in on the engine's.
            using (var response = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Put, subject.Target, session, Utf8(body)))
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using (var client = host.ClientFrom())
            using (var request = new HttpRequestMessage(HttpMethod.Put, subject.Target) { Content = new ByteArrayContent(body) })
            {
                request.Headers.TryAddWithoutValidation("Cookie", $"{Dealoware.Api.Admin.AdminSessionCookie.Name}={session:D}");
                using var response = await client.SendAsync(request);
                await AssertUnauthorizedAsync(response);
            }

            // Signed with another secret, with a changed body, and with a key or a pass beside the signature.
            using (var response = await SendAsync(host, Sign(host, HttpMethod.Put, subject.Target, body, secret: PlatformTestHost.NewSecret())))
                await AssertUnauthorizedAsync(response);
            using (var response = await SendAsync(host, Sign(host, HttpMethod.Put, subject.Target, body) with { Body = Json(Body(901, RatingLevels.New)) }))
                await AssertUnauthorizedAsync(response);
            foreach (var authorization in new[] { $"ApiKey {bot.ApiKey}", $"Bearer {pass}" })
            {
                using var response = await SignedAsync(host, HttpMethod.Put, subject.Target, body, authorization: authorization);
                await AssertUnauthorizedAsync(response);
            }

            Assert.Null(await RowAsync(host, subject));
        }

        Assert.Equal(uses, await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.Power == PlatformUse.RatingSet)));

        // A used nonce: the call a second time is 401, though another set ran in between.
        var call = Sign(host, HttpMethod.Put, rated.Participant.Target, Body(900, RatingLevels.New));
        using (var first = await SendAsync(host, call))
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await SetOkAsync(host, rated.Participant, 100, RatingLevels.Low);
        var stored = await StoredAsync(host, rated.Participant);
        using (var replay = await SendAsync(host, call))
            await AssertUnauthorizedAsync(replay);
        Assert.Equal(stored, await StoredAsync(host, rated.Participant));

        static async Task AssertUnauthorizedAsync(HttpResponseMessage response, bool thePlatforms = true)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            if (thePlatforms)
                Assert.Equal(PlatformSignature.Challenge, response.Headers.WwwAuthenticate.ToString());
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task T49_06_WithNoPlatformIdentity_AllThreeRoutes_Are404_SignedOrNot()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var party = await SpeedTestSupport.RegisterAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(party.Client);
        foreach (var subject in new[] { OfParticipant(party.Sub, party.Id), OfBot(Guid.NewGuid()), OfListing(listing) })
        {
            using var signed = await SendAsync(host, Sign(host, HttpMethod.Put, subject.Target, Body(500, RatingLevels.New), keyId: "k1", secret: PlatformTestHost.NewSecret()));
            using var unsigned = await party.Client.PutAsync(subject.Target, new ByteArrayContent(Json(Body(500, RatingLevels.New))));
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (signed.StatusCode, unsigned.StatusCode));
            Assert.Null(await RowAsync(host, subject));
        }
    }

    // ---- T49-07: the row of the use ----

    [Fact]
    public async Task T49_07_EachSet_WritesOneUse_WithItsSubject_AndNoScoreLevelOrReason()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        const string marked = "TEST-reason-for-the-use";
        foreach (var (subject, bot, listing) in new (Subject, Guid?, Guid?)[]
                 {
                     (rated.Participant, null, null),
                     (rated.Bot, rated.Bot.Id, null),
                     (rated.Listing, null, rated.Listing.Id),
                 })
        {
            var before = await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.ParticipantId == rated.Participant.Id));
            var call = Sign(host, HttpMethod.Put, subject.Target, Body(864, RatingLevels.Trusted, marked));
            using (var response = await SendAsync(host, call))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            Assert.Equal(before + 1, await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.ParticipantId == rated.Participant.Id)));
            var use = (await UseOfAsync(host, call))!;
            Assert.Equal(
                (PlatformUse.RatingSet, PlatformUse.Done, (Guid?)rated.Participant.Id, bot, listing, (string?)null, PlatformTestHost.KeyId),
                (use.Power, use.Outcome, use.ParticipantId, use.BotId, use.ArtifactId, use.PassJti, use.PlatformKeyId));
            // The row's other text columns hold the call's nonce and the request's ID only.
            Assert.False(string.IsNullOrEmpty(use.RequestId));
            var text = JsonSerializer.Serialize(use);
            Assert.DoesNotContain(marked, text, StringComparison.Ordinal);
            Assert.DoesNotContain(RatingLevels.Trusted, text, StringComparison.Ordinal);
        }

        // The use's columns: none is a score's, a level's or a reason's.
        Assert.Equal(
            ["ArtifactId", "At", "BotId", "Id", "NegotiationId", "Nonce", "Outcome", "ParticipantId", "PassJti", "PlatformKeyId", "Power", "RequestId"],
            await host.ReadAsync(db => Task.FromResult(db.Model.FindEntityType(typeof(PlatformUse))!.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray())));
    }

    // ---- T49-08: a bot never above its participant ----

    [Theory]
    [InlineData(null, 2)] // no rating: the participant stands at new
    [InlineData(RatingLevels.Low, 1)]
    [InlineData(RatingLevels.New, 2)]
    [InlineData(RatingLevels.Known, 3)]
    [InlineData(RatingLevels.Trusted, 4)]
    public async Task T49_08_ABotAboveItsParticipant_Is409AndUnchanged_EqualAndLowerAreTaken(string? participant, int allowed)
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        if (participant is not null)
            await SetOkAsync(host, rated.Participant, 500, participant);

        foreach (var level in RatingLevels.All.Take(allowed))
        {
            Assert.False(await SetOkAsync(host, rated.Bot, 400, level));
            Assert.Equal(level, await LevelAsync(host, rated.Bot));
        }

        var stored = await StoredAsync(host, rated.Bot);
        foreach (var level in RatingLevels.All.Skip(allowed))
        {
            var call = Sign(host, HttpMethod.Put, rated.Bot.Target, Body(999, level));
            using var response = await SendAsync(host, call);
            await AssertRefusedAsync(response, HttpStatusCode.Conflict, "A bot's level cannot be higher than its participant's.");
            Assert.Equal(stored, await StoredAsync(host, rated.Bot));
            var use = (await UseOfAsync(host, call))!;
            Assert.Equal((PlatformUse.Refused, (Guid?)rated.Participant.Id, (Guid?)rated.Bot.Id), (use.Outcome, use.ParticipantId, use.BotId));
        }

        // The cap is on a bot only: a listing may stand above its owner.
        await SetOkAsync(host, rated.Listing, 999, RatingLevels.Trusted);
        // A refused set wrote no rating for the participant either.
        Assert.Equal(participant, await LevelAsync(host, rated.Participant));
    }

    [Fact]
    public async Task T49_08_AFirstSetOfABotAboveItsParticipant_StoresNothing()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);

        using var response = await SetAsync(host, rated.Bot, 999, RatingLevels.Known);

        await AssertRefusedAsync(response, HttpStatusCode.Conflict, PlatformEndpoints.BotAboveItsParticipant);
        Assert.Null(await RowAsync(host, rated.Bot));
    }

    // ---- T49-09: the bots fall with their participant ----

    [Fact]
    public async Task T49_09_LoweringAParticipant_LowersOnlyItsBotsAboveTheNewLevel_AndRaisingItMovesNone()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted);
        await SetOkAsync(host, rated.Listing, 980, RatingLevels.Trusted);
        var bots = new Dictionary<string, Subject>();
        foreach (var level in RatingLevels.All)
        {
            var bot = OfBot((await CreateBotAsync(host, rated.Sub)).BotId);
            await SetOkAsync(host, bot, 700, level, $"Of the bot at {level}.");
            bots[level] = bot;
        }

        // A cancelled bot's stored rating falls as well.
        var cancelled = OfBot((await CreateBotAsync(host, rated.Sub)).BotId);
        await SetOkAsync(host, cancelled, 650, RatingLevels.Trusted);
        using (var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/{cancelled.Path}/cancel"))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        // Another participant's bot at the top.
        var other = await SubjectsAsync(host);
        await SetOkAsync(host, other.Participant, 990, RatingLevels.Trusted);
        await SetOkAsync(host, other.Bot, 700, RatingLevels.Trusted);
        var untouched = new[] { bots[RatingLevels.Low], bots[RatingLevels.New], rated.Listing, other.Participant, other.Bot };
        var before = await Task.WhenAll(untouched.Select(s => StoredAsync(host, s)));

        host.Clock.Move(TimeSpan.FromMinutes(1));
        Assert.False(await SetOkAsync(host, rated.Participant, 300, RatingLevels.New));

        foreach (var bot in new[] { bots[RatingLevels.Known], bots[RatingLevels.Trusted], cancelled })
        {
            var row = (await RowAsync(host, bot))!;
            Assert.Equal((RatingLevels.New, 1u), (row.Level, row.Version));
            Assert.NotNull(row.UpdatedAt);
        }

        // Their scores and reasons stay, and so does all of what did not stand above.
        Assert.Equal((700, "Of the bot at trusted."), ((await RowAsync(host, bots[RatingLevels.Trusted]))!.Score, (await RowAsync(host, bots[RatingLevels.Trusted]))!.Reasons.Single()));
        Assert.Equal((700, "Of the bot at known."), ((await RowAsync(host, bots[RatingLevels.Known]))!.Score, (await RowAsync(host, bots[RatingLevels.Known]))!.Reasons.Single()));
        Assert.Equal(before, await Task.WhenAll(untouched.Select(s => StoredAsync(host, s))));

        // Raised again, set again, and set with another score at the same level: no bot moves.
        var all = bots.Values.Append(cancelled).Append(rated.Bot).ToArray();
        var fallen = await Task.WhenAll(all.Select(s => StoredAsync(host, s)));
        Assert.False(await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted));
        Assert.True(await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted));
        Assert.False(await SetOkAsync(host, rated.Participant, 991, RatingLevels.Trusted));
        Assert.Equal(fallen, await Task.WhenAll(all.Select(s => StoredAsync(host, s))));
        // The bot with no rating got none.
        Assert.Null(await RowAsync(host, rated.Bot));
    }

    [Fact]
    public async Task T49_09_TheFallOfAParticipantAndItsBots_IsOneTransaction()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted);
        await SetOkAsync(host, rated.Bot, 700, RatingLevels.Trusted);
        var before = (await StoredAsync(host, rated.Participant), await StoredAsync(host, rated.Bot));

        // The last write, the use's row, is made to fail: neither rating moved.
        await PlatformUseFailure.AddAsync(host);
        try
        {
            await PlatformSignatureTests.FailsAsync(host, Sign(host, HttpMethod.Put, rated.Participant.Target, Body(10, RatingLevels.Low)));
        }
        finally
        {
            await PlatformUseFailure.RemoveAsync(host);
        }

        Assert.Equal(before, (await StoredAsync(host, rated.Participant), await StoredAsync(host, rated.Bot)));
        await SetOkAsync(host, rated.Participant, 10, RatingLevels.Low);
        Assert.Equal((RatingLevels.Low, RatingLevels.Low), (await LevelAsync(host, rated.Participant), await LevelAsync(host, rated.Bot)));
    }

    [Fact]
    public async Task T49_09_AStoredNameNotOnTheList_IsLoweredOnABot_AndLetsNoBotPassOnAParticipant()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted);
        await SetOkAsync(host, rated.Bot, 700, RatingLevels.Known);

        // On a bot it ranks above every level: the participant's next set lowers it, a repeat too.
        await StoreLevelAsync(host, rated.Bot, "gold");
        Assert.True(await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted));
        Assert.Equal(RatingLevels.Trusted, await LevelAsync(host, rated.Bot));

        // On a participant it ranks below every level: no set of its bots passes.
        await StoreLevelAsync(host, rated.Participant, "gold");
        var stored = await StoredAsync(host, rated.Bot);
        foreach (var level in RatingLevels.All)
        {
            using var response = await SetAsync(host, rated.Bot, 1, level);
            await AssertRefusedAsync(response, HttpStatusCode.Conflict, PlatformEndpoints.BotAboveItsParticipant);
        }

        Assert.Equal(stored, await StoredAsync(host, rated.Bot));
        // Set again by the Platform, it caps as before.
        Assert.False(await SetOkAsync(host, rated.Participant, 990, RatingLevels.Trusted));
        Assert.False(await SetOkAsync(host, rated.Bot, 1, RatingLevels.Trusted));
    }

    // ---- T49-11: a first set that meets a stored row at the key (the races are RatingPostgresTests') ----

    /// <summary>
    /// 2.3, "One case has no common row": the call's own look finds no row (as if another set's first
    /// row were stored after it), so its insert meets the stored one at the table's primary key. The
    /// set is run once more and changes that row: 200, never 500. By force, since on SQLite no two
    /// sets overlap; its primary key's own code must be matched all the same.
    /// </summary>
    [Fact]
    public async Task T49_11_ASetWhoseFirstRowTheKeyRefuses_IsRunOnceMore_200_WithOneRowAndOneUse()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        Assert.False(await SetOkAsync(host, rated.Listing, 111, RatingLevels.Low));
        await using var blind = host.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.Remove(services.Single(d => d.ServiceType == typeof(IRatingRepository)));
            services.AddScoped<IRatingRepository>(provider =>
                new FirstLookFindsNone(new RatingRepository(provider.GetRequiredService<DealowareDbContext>())));
        }));
        using var client = blind.CreateClient();

        var call = Sign(host, HttpMethod.Put, rated.Listing.Target, Body(500, RatingLevels.Known));
        using (var request = call.ToRequest())
        using (var response = await client.SendAsync(request))
            Assert.False((await JsonOf(response, HttpStatusCode.OK)).GetProperty("repeat").GetBoolean());

        var row = (await RowAsync(host, rated.Listing))!;
        Assert.Equal((500, RatingLevels.Known, 1u), (row.Score, row.Level, row.Version));
        var use = (await UseOfAsync(host, call))!;
        Assert.Equal((PlatformUse.Done, (Guid?)rated.Listing.Id), (use.Outcome, use.ArtifactId));
    }

    /// <summary>The real repository, but that a request's first look finds no row.</summary>
    private sealed class FirstLookFindsNone(IRatingRepository real) : IRatingRepository
    {
        private bool _looked;

        public Task<Rating?> GetAsync(string kind, Guid subjectId, CancellationToken cancellationToken = default)
        {
            if (_looked)
                return real.GetAsync(kind, subjectId, cancellationToken);
            _looked = true;
            return Task.FromResult<Rating?>(null);
        }

        public Task<Rating?> GetOfParticipantAsync(string sub, CancellationToken cancellationToken = default)
            => real.GetOfParticipantAsync(sub, cancellationToken);

        public Task AddAsync(Rating rating, CancellationToken cancellationToken = default) => real.AddAsync(rating, cancellationToken);

        public Task<int> ReplaceAsync(string kind, Guid subjectId, int score, string level, string reasonsJson, DateTimeOffset now, CancellationToken cancellationToken = default)
            => real.ReplaceAsync(kind, subjectId, score, level, reasonsJson, now, cancellationToken);

        public Task<int> LowerBotsAsync(Guid participantId, string level, DateTimeOffset now, CancellationToken cancellationToken = default)
            => real.LowerBotsAsync(participantId, level, now, cancellationToken);
    }

    // ---- T49-31: the logs ----

    [Fact]
    public async Task T49_31_NoLogLine_HoldsAScoreALevelOrAReason()
    {
        var host = _host;
        var rated = await SubjectsAsync(host);
        host.LogCollector.Clear();
        const string marked = "TEST-reason-for-the-logs";
        const string refused = "TEST-refused-reason at buyer@example.com";

        // Sets of each subject, a repeat, a change, a bot refused above, the bots lowered, a refused
        // body, a set that fails on the server, a not found one, and the person's own read.
        foreach (var subject in new[] { rated.Participant, rated.Bot, rated.Listing })
        {
            Assert.False(await SetOkAsync(host, subject, 737, RatingLevels.Trusted, marked));
            Assert.True(await SetOkAsync(host, subject, 737, RatingLevels.Trusted, marked));
        }

        await SetOkAsync(host, rated.Participant, 919, RatingLevels.Known, marked + "-changed");
        using (var above = await SetAsync(host, rated.Bot, 919, RatingLevels.Trusted, marked))
            Assert.Equal(HttpStatusCode.Conflict, above.StatusCode);
        using (var bad = await SetAsync(host, rated.Bot, 919, RatingLevels.Known, refused))
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using (var none = await SetAsync(host, OfListing(Guid.NewGuid()), 919, RatingLevels.Trusted, marked))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        await PlatformUseFailure.AddAsync(host);
        try
        {
            await PlatformSignatureTests.FailsAsync(host, Sign(host, HttpMethod.Put, rated.Participant.Target, Body(919, RatingLevels.Trusted, marked)));
        }
        finally
        {
            await PlatformUseFailure.RemoveAsync(host);
        }

        using (var own = await rated.Client.GetAsync("/profile/standing"))
            Assert.Contains(marked, await own.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var lines = host.LogCollector.Lines;
        Assert.NotEmpty(lines);
        Assert.DoesNotContain(lines, l => l.Contains("TEST-reason", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.Contains("TEST-refused", StringComparison.OrdinalIgnoreCase));
        // A level's name or a score standing alone, not inside an ID, a time or another word.
        var alone = new Regex("(?<![0-9A-Za-z.:_-])(trusted|known|737|919)(?![0-9A-Za-z.:_-])", RegexOptions.IgnoreCase);
        Assert.DoesNotContain(lines, l => alone.IsMatch(l));
    }
}
