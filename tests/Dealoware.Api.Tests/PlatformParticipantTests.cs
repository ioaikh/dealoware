using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Platform;
using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-05, T20-06 (power 1, task document 2.7, 3.2 to 3.4): the Platform makes a participant with
/// its verified email and mark, no key and (T64) no counter row; a repeat answers the sub and creation time
/// only; the contact set moves the email and mark together; the powers reach only participants
/// the Platform made; under the rule <c>PATCH /profile</c> refuses <c>contactEmail</c>.
/// </summary>
public class PlatformParticipantTests
{
    [Fact]
    public async Task T20_05_Create_Is201_WithTheMark_NoCounterRow_AndNoKey()
    {
        await using var host = new PlatformTestHost();
        var email = NewEmail();

        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants",
            new { platformRef = NewRef(), contactEmail = email, displayName = "Seller" });
        var body = await JsonOf(response, HttpStatusCode.Created);

        var sub = body.GetProperty("participant").GetString()!;
        Assert.StartsWith("participant:", sub);
        Assert.Equal("Seller", body.GetProperty("displayName").GetString());
        Assert.Equal(email, body.GetProperty("contactEmail").GetString());
        Assert.True(body.GetProperty("contactEmailVerified").GetBoolean());
        Assert.Equal(JsonValueKind.String, body.GetProperty("contactEmailVerifiedAt").ValueKind);
        Assert.Equal(JsonValueKind.String, body.GetProperty("createdAt").ValueKind);
        Assert.Equal(
            ["participant", "displayName", "contactEmail", "contactEmailVerified", "contactEmailVerifiedAt", "createdAt"],
            body.EnumerateObject().Select(p => p.Name).ToArray());

        var stored = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Sub == sub));
        Assert.NotNull(stored.ContactEmailVerifiedAt);
        Assert.NotNull(stored.PlatformRef);
        // T64-10 (E6.4): the September counter's row is not made any more.
        Assert.False(await host.ReadAsync(db => db.ParticipantBudgets.AnyAsync(b => b.ParticipantSub == sub)));
        Assert.Equal(0, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == stored.Id)));
    }

    [Fact]
    public async Task T20_05_ARepeat_Is200_WithTheSubAndCreationTimeOnly_AndNothingNew()
    {
        await using var host = new PlatformTestHost();
        var platformRef = NewRef();
        var (sub, id) = await CreateParticipantAsync(host, platformRef);
        // The user changed the name since: the repeat must not read it back.
        await host.ReadAsync(db => db.Participants.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.DisplayName, "Changed by the user")));
        var count = await host.ReadAsync(db => db.Participants.CountAsync());
        var createdAt = await host.ReadAsync(db => db.Participants.Where(p => p.Id == id).Select(p => p.CreatedAt).SingleAsync());

        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants",
            new { platformRef, contactEmail = NewEmail(), displayName = "Other" });
        var body = await JsonOf(response, HttpStatusCode.OK);

        Assert.Equal(["participant", "createdAt", "repeat"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(sub, body.GetProperty("participant").GetString());
        Assert.Equal(createdAt, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.True(body.GetProperty("repeat").GetBoolean());
        Assert.DoesNotContain("Changed by the user", body.GetRawText());
        Assert.Equal(count, await host.ReadAsync(db => db.Participants.CountAsync()));
    }

    [Fact]
    public async Task T20_05_ARepeat_OfADeletedParticipant_Is409()
    {
        await using var host = new PlatformTestHost();
        var platformRef = NewRef();
        var (sub, _) = await CreateParticipantAsync(host, platformRef);
        await SoftDeleteAsync(host, sub);

        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = NewEmail() });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{PlatformEndpoints.ParticipantDeleted}\"}}", await response.Content.ReadAsStringAsync());
    }

    public static TheoryData<string, string> BadBodies => new()
    {
        { "no platformRef", """{"contactEmail":"a@example.com"}""" },
        { "platformRef with a space", """{"platformRef":"a b","contactEmail":"a@example.com"}""" },
        { "platformRef too long", $$"""{"platformRef":"{{new string('a', 65)}}","contactEmail":"a@example.com"}""" },
        { "empty platformRef", """{"platformRef":"","contactEmail":"a@example.com"}""" },
        { "no email", """{"platformRef":"acct-1"}""" },
        { "two @", """{"platformRef":"acct-1","contactEmail":"a@b@example.com"}""" },
        { "no @", """{"platformRef":"acct-1","contactEmail":"a.example.com"}""" },
        { "a space", """{"platformRef":"acct-1","contactEmail":"a b@example.com"}""" },
        { "a control character", """{"platformRef":"acct-1","contactEmail":"a\u0001b@example.com"}""" },
        { "email too long", $$"""{"platformRef":"acct-1","contactEmail":"{{new string('a', 245)}}@example.com"}""" },
        { "display name too long", $$"""{"platformRef":"acct-1","contactEmail":"a@example.com","displayName":"{{new string('n', 257)}}"}""" },
        { "not JSON", "not json" },
        { "an array", "[]" },
        { "a wrong type", """{"platformRef":5,"contactEmail":"a@example.com"}""" },
    };

    [Theory]
    [MemberData(nameof(BadBodies))]
    public async Task T20_05_ABadBody_Is400_InTheValidationShape_AndWritesNoRow(string why, string body)
    {
        await using var host = new PlatformTestHost();
        var rows = await PlatformSignatureTests.UsesSinceAsync(host);

        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants", Encoding.UTF8.GetBytes(body));

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{why}: {(int)response.StatusCode} {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(JsonDocument.Parse(text).RootElement.TryGetProperty("errors", out _), why);
        Assert.Equal(rows, await PlatformSignatureTests.UsesSinceAsync(host));
    }

    [Fact]
    public async Task T20_06_ContactSet_MovesTheEmailAndTheMarkTogether_WithVersionAndUpdatedAt()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var before = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Id == id));
        host.Clock.Move(TimeSpan.FromSeconds(5));

        using var response = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = "seller.new@example.com" });
        var body = await JsonOf(response, HttpStatusCode.OK);

        Assert.Equal(["participant", "contactEmail", "contactEmailVerified", "contactEmailVerifiedAt"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(sub, body.GetProperty("participant").GetString());
        Assert.True(body.GetProperty("contactEmailVerified").GetBoolean());
        var after = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Id == id));
        Assert.Equal("seller.new@example.com", after.ContactEmail);
        Assert.True(after.ContactEmailVerifiedAt > before.ContactEmailVerifiedAt);
        Assert.Equal(before.Version + 1, after.Version);
        Assert.NotNull(after.UpdatedAt);
        Assert.Equal(after.ContactEmailVerifiedAt, after.UpdatedAt);
    }

    [Fact]
    public async Task T20_06_TheContactSet_BotCreateAndPassIssue_Are404_ForADeletedParticipant()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        await SoftDeleteAsync(host, sub);

        await AllNotFoundAsync(host, sub);
    }

    [Fact]
    public async Task T20_06_TheContactSet_BotCreateAndPassIssue_Are404_ForAParticipantMadeByOpenSignUp()
    {
        await using var host = new PlatformTestHost();
        var participant = Participant.Create("Made by open sign-up");
        await host.ReadAsync(db =>
        {
            db.Participants.Add(participant);
            return db.SaveChangesAsync();
        });

        await AllNotFoundAsync(host, participant.Sub);
        Assert.Null(await host.ReadAsync(db => db.Participants.Where(p => p.Id == participant.Id).Select(p => p.ContactEmail).SingleAsync()));
    }

    [Fact]
    public async Task T20_06_UnderTheRule_PatchProfile_RefusesContactEmail_AndStillChangesTheName()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host, email: "kept@example.com");
        var bot = await CreateBotAsync(host, sub);
        using var client = KeyClient(host, bot.ApiKey);

        using var refused = await client.PatchAsJsonAsync("/profile", new { contactEmail = "other@example.com", displayName = "Not this" });
        var problem = await JsonOf(refused, HttpStatusCode.Forbidden);
        Assert.Equal(ProfileEndpoints.ContactEmailThroughPlatform, problem.GetProperty("title").GetString());
        var unchanged = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Id == id));
        Assert.Equal("kept@example.com", unchanged.ContactEmail);
        Assert.NotEqual("Not this", unchanged.DisplayName);

        using var named = await client.PatchAsJsonAsync("/profile", new { displayName = "New name" });
        Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        Assert.Equal("New name", await host.ReadAsync(db => db.Participants.Where(p => p.Id == id).Select(p => p.DisplayName).SingleAsync()));
    }

    [Fact]
    public async Task T20_06_WithoutTheRule_PatchProfile_ChangesContactEmailAsToday_Unverified()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var party = await SpeedTestSupport.RegisterAsync(host);

        using var changed = await party.Client.PatchAsJsonAsync("/profile", new { contactEmail = "mine@example.com" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        using var profile = await party.Client.GetAsync("/profile");
        var body = await JsonOf(profile, HttpStatusCode.OK);
        Assert.Equal("mine@example.com", body.GetProperty("contactEmail").GetString());
        Assert.False(body.GetProperty("contactEmailVerified").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("contactEmailVerifiedAt").ValueKind);
    }

    [Fact]
    public async Task T20_06_WithoutTheRule_AMarkedParticipant_ChangingTheEmail_LosesTheMark()
    {
        // A participant the Platform marked, on an engine whose Platform identity has since been
        // removed (the rule off): a new email through PATCH /profile is not verified.
        await using var host = PlatformTestHost.WithoutIdentity();
        var party = await SpeedTestSupport.RegisterAsync(host);
        await MarkVerifiedAsync(host, party.Sub, "marked@example.com");
        using (var before = await party.Client.GetAsync("/profile"))
            Assert.True((await JsonOf(before, HttpStatusCode.OK)).GetProperty("contactEmailVerified").GetBoolean());

        using (var same = await party.Client.PatchAsJsonAsync("/profile", new { contactEmail = "marked@example.com" }))
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        using (var kept = await party.Client.GetAsync("/profile"))
            Assert.True((await JsonOf(kept, HttpStatusCode.OK)).GetProperty("contactEmailVerified").GetBoolean());

        using (var changed = await party.Client.PatchAsJsonAsync("/profile", new { contactEmail = "changed@example.com" }))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var after = await party.Client.GetAsync("/profile");
        var body = await JsonOf(after, HttpStatusCode.OK);
        Assert.Equal("changed@example.com", body.GetProperty("contactEmail").GetString());
        Assert.False(body.GetProperty("contactEmailVerified").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("contactEmailVerifiedAt").ValueKind);
    }

    [Fact]
    public async Task T20_05_TheProfile_ShowsTheMark()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        using var client = KeyClient(host, bot.ApiKey);

        using var profile = await client.GetAsync("/profile");
        var body = await JsonOf(profile, HttpStatusCode.OK);

        Assert.True(body.GetProperty("contactEmailVerified").GetBoolean());
        Assert.Equal(JsonValueKind.String, body.GetProperty("contactEmailVerifiedAt").ValueKind);
    }

    private static async Task AllNotFoundAsync(PlatformTestHost host, string sub)
    {
        using var contact = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = NewEmail() });
        using var bot = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "B", scope = "full" });
        using var pass = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session = NewSession() });

        foreach (var response in new[] { contact, bot, pass })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }
    }

    internal static Task SoftDeleteAsync(SpeedWebApplicationFactory host, string sub)
        => host.ReadAsync(db =>
        {
            DateTimeOffset? now = DateTimeOffset.UtcNow;
            return db.Participants.Where(p => p.Sub == sub).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.DeletedAt, now)
                .SetProperty(p => p.Version, p => p.Version + 1u));
        });

    internal static Task DeactivateAsync(SpeedWebApplicationFactory host, string sub)
        => host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.IsActive, false)
            .SetProperty(p => p.Version, p => p.Version + 1u)));
}
