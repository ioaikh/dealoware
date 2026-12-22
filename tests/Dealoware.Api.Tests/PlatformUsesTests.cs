using System.Net;
using System.Text.Json;
using Dealoware.Domain.Platform;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformSignatureTests;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-22 (E6.1, task document 2.9): every power call writes one <see cref="PlatformUse"/> row in
/// its own transaction, with its power, outcome, IDs, key ID and nonce, and never an email, a
/// key, a pass, a signature or a session; a refused (409) or not-found (404) call writes its row
/// too; a power whose transaction fails leaves no row and no change.
/// </summary>
public class PlatformUsesTests
{
    [Fact]
    public async Task T20_22_EveryPower_WritesOneRow_WithItsPowerOutcomeIdsKeyIdAndNonce_AndNothingSecret()
    {
        await using var host = new PlatformTestHost();
        var secrets = new List<string>();

        async Task<(PlatformUse Row, string Text)> RunAsync(SignedCall call, HttpStatusCode expected)
        {
            using var response = await SendAsync(host, call);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == expected, $"{call.Target}: {(int)response.StatusCode} {text}");
            var nonce = Part(call.Header, "n");
            var row = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().SingleAsync(u => u.Nonce == nonce));
            Assert.Equal(PlatformTestHost.KeyId, row.PlatformKeyId);
            Assert.False(string.IsNullOrEmpty(row.RequestId));
            secrets.Add(Part(call.Header, "sig"));
            secrets.Add(Utf8(call.Body));
            return (row, text);
        }

        var email = NewEmail();
        var create = await RunAsync(Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = email }), HttpStatusCode.Created);
        var sub = JsonDocument.Parse(create.Text).RootElement.GetProperty("participant").GetString()!;
        var participantId = await host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());
        Assert.Equal((PlatformUse.ParticipantCreate, PlatformUse.Done, participantId), (create.Row.Power, create.Row.Outcome, create.Row.ParticipantId));
        secrets.Add(email);

        var newEmail = NewEmail();
        var contact = await RunAsync(Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = newEmail }), HttpStatusCode.OK);
        Assert.Equal((PlatformUse.ContactSet, PlatformUse.Done, participantId), (contact.Row.Power, contact.Row.Outcome, contact.Row.ParticipantId));
        secrets.Add(newEmail);

        var bot = await RunAsync(Sign(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "Watcher", scope = "full" }), HttpStatusCode.Created);
        var botBody = JsonDocument.Parse(bot.Text).RootElement;
        var botId = botBody.GetProperty("botId").GetGuid();
        Assert.Equal((PlatformUse.BotCreate, PlatformUse.Done, participantId, botId), (bot.Row.Power, bot.Row.Outcome, bot.Row.ParticipantId, bot.Row.BotId));
        secrets.Add(botBody.GetProperty("apiKey").GetString()!);

        var replace = await RunAsync(Sign(host, HttpMethod.Post, $"/platform/bots/{botId}/key"), HttpStatusCode.OK);
        Assert.Equal((PlatformUse.BotKeyReplace, PlatformUse.Done, participantId, botId), (replace.Row.Power, replace.Row.Outcome, replace.Row.ParticipantId, replace.Row.BotId));
        secrets.Add(JsonDocument.Parse(replace.Text).RootElement.GetProperty("apiKey").GetString()!);

        var session = NewSession();
        var pass = await RunAsync(Sign(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session }), HttpStatusCode.Created);
        var passText = JsonDocument.Parse(pass.Text).RootElement.GetProperty("pass").GetString()!;
        var jti = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(passText).Id;
        Assert.Equal((PlatformUse.PassIssue, PlatformUse.Done, participantId, jti), (pass.Row.Power, pass.Row.Outcome, pass.Row.ParticipantId, pass.Row.PassJti));
        secrets.Add(passText);
        secrets.Add(session);

        var end = await RunAsync(Sign(host, HttpMethod.Post, "/platform/sessions/end", new { session }), HttpStatusCode.NoContent);
        Assert.Equal((PlatformUse.SessionEnd, PlatformUse.Done, participantId), (end.Row.Power, end.Row.Outcome, end.Row.ParticipantId));

        var cancel = await RunAsync(Sign(host, HttpMethod.Post, $"/platform/bots/{botId}/cancel"), HttpStatusCode.OK);
        Assert.Equal((PlatformUse.BotCancel, PlatformUse.Done, botId), (cancel.Row.Power, cancel.Row.Outcome, cancel.Row.BotId));

        var rows = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().Where(u => u.ParticipantId == participantId || u.BotId == botId).ToListAsync());
        Assert.Equal(7, rows.Count);
        var stored = JsonSerializer.Serialize(rows);
        foreach (var secret in secrets.Where(s => s.Length > 0))
            Assert.DoesNotContain(secret, stored, StringComparison.Ordinal);
        Assert.DoesNotContain(Dealoware.Api.Platform.PlatformEndpoints.SessionHash(session), stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T20_22_ARefusedOrNotFoundCall_WritesItsRowToo_WithNoChange()
    {
        await using var host = new PlatformTestHost();
        var platformRef = NewRef();
        var (sub, id) = await CreateParticipantAsync(host, platformRef);
        await PlatformParticipantTests.SoftDeleteAsync(host, sub);

        var refused = Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = NewEmail() });
        using (var response = await SendAsync(host, refused))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var notFound = Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = NewEmail() });
        using (var response = await SendAsync(host, notFound))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var refusedNonce = Part(refused.Header, "n");
        var notFoundNonce = Part(notFound.Header, "n");
        var refusedRow = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().SingleAsync(u => u.Nonce == refusedNonce));
        var notFoundRow = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().SingleAsync(u => u.Nonce == notFoundNonce));
        Assert.Equal((PlatformUse.ParticipantCreate, PlatformUse.Refused, (Guid?)id), (refusedRow.Power, refusedRow.Outcome, refusedRow.ParticipantId));
        Assert.Equal((PlatformUse.ContactSet, PlatformUse.NotFound), (notFoundRow.Power, notFoundRow.Outcome));
        Assert.Equal(1, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == platformRef)));
    }

    [Fact]
    public async Task T20_22_APowerWhoseTransactionFails_LeavesNoRowAndNoChange()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var session = NewSession();
        var pass = await IssuePassAsync(host, sub, session);
        var before = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Id == id));
        var passes = await host.ReadAsync(db => db.PlatformPasses.CountAsync(p => p.ParticipantId == id));
        var rows = await UsesSinceAsync(host);
        var platformRef = NewRef();

        await PlatformUseFailure.AddAsync(host);
        try
        {
            await FailsAsync(host, Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = "never@example.com" }));
            await FailsAsync(host, Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = NewEmail() }));
            await FailsAsync(host, Sign(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key"));
            await FailsAsync(host, Sign(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "Never", scope = "full" }));
            await FailsAsync(host, Sign(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/cancel"));
            await FailsAsync(host, Sign(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session = NewSession() }));
            await FailsAsync(host, Sign(host, HttpMethod.Post, "/platform/sessions/end", new { session }));
        }
        finally
        {
            await PlatformUseFailure.RemoveAsync(host);
        }

        var after = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Id == id));
        Assert.Equal(before.ContactEmail, after.ContactEmail);
        Assert.Equal(before.Version, after.Version);
        Assert.False(await host.ReadAsync(db => db.Participants.AnyAsync(p => p.PlatformRef == platformRef)));
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId)));
        Assert.Equal(1, await host.ReadAsync(db => db.Bots.CountAsync(b => b.ParticipantId == id)));
        Assert.Null(await host.ReadAsync(db => db.Bots.Where(b => b.Id == bot.BotId).Select(b => b.CancelledAt).SingleAsync()));
        Assert.Equal(passes, await host.ReadAsync(db => db.PlatformPasses.CountAsync(p => p.ParticipantId == id)));
        Assert.Equal(rows, await UsesSinceAsync(host));
        using var client = KeyClient(host, bot.ApiKey);
        using var profile = await client.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        // The failed session end revoked nothing: the pass still works.
        using var withPass = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
        Assert.Equal(HttpStatusCode.OK, withPass.StatusCode);
    }
}
