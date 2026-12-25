using System.Net;
using Dealoware.Api.Auth;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21-17 (S6, task document 2.7, 4.2): who may call T21's fourteen routes. An <c>assistant</c>
/// bot key and a token from it are refused on every one by T20's gate (403, T20's text) and change
/// nothing; a <c>full</c> bot key and a signed pass act as their owner; the Platform alone has no
/// strategy route.
/// </summary>
public class StrategyScopeTests
{
    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    /// <summary>The fourteen routes of task document 3.1, each with a body where it takes one.</summary>
    private static IEnumerable<(HttpMethod Method, string Path, object? Body)> Routes(Guid strategy, Guid listing, Guid negotiation)
    {
        yield return (HttpMethod.Post, "/strategies", new { name = "By the assistant" });
        yield return (HttpMethod.Get, "/strategies", null);
        yield return (HttpMethod.Get, $"/strategies/{strategy}", null);
        yield return (HttpMethod.Put, $"/strategies/{strategy}", new { name = "Changed", guardrails = new { maxRounds = 100 } });
        yield return (HttpMethod.Patch, $"/strategies/{strategy}", new { guardrails = new { maxRounds = 100 } });
        yield return (HttpMethod.Delete, $"/strategies/{strategy}", null);
        foreach (var path in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            yield return (HttpMethod.Get, path, null);
            // T62 (T62-24): an attach gives the parameters the original has no default for, and
            // asks to save them to the profile (the end time, which the original has no default
            // for), so a profile row shows whether the attach got past the gate.
            yield return (HttpMethod.Put, path, new { strategyId = strategy, parameters = new { endsAfterMinutes = 60, noLimit = new[] { "lowestValue", "highestValue" } }, saveAsMyDefaults = true });
            yield return (HttpMethod.Patch, path, new { guardrails = new { maxRounds = 100 } });
            yield return (HttpMethod.Delete, path, null);
        }
    }

    /// <summary>A Platform-made owner with an original copied onto a listing and their side of a negotiation the buyer started.</summary>
    private static async Task<(ListingParty Owner, ListingParty Buyer, Guid Strategy, Guid Listing, Guid Negotiation)> SetUpAsync(PlatformTestHost host)
    {
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var strategy = await CreateIdAsync(owner.Client, """{"name":"TEST limits","guardrails":{"maxRounds":3}}""");
        await AttachOkAsync(owner.Client, OnListing(listing), strategy);
        await AttachOkAsync(owner.Client, OnNegotiation(negotiation), strategy);
        return (owner, buyer, strategy, listing, negotiation);
    }

    /// <summary>Every strategy and copy row of the participant, as one string.</summary>
    private static async Task<string> StateAsync(PlatformTestHost host, string sub)
    {
        var originals = await host.ReadAsync(db => db.Strategies.AsNoTracking().Where(s => s.OwnerParticipantId == sub).OrderBy(s => s.Id).ToListAsync());
        var copies = await CopyRowsAsync(host, sub);
        return string.Join('\n', originals.Select(s => $"{s.Id} {s.Name} {s.IsActive} {s.Version} {s.MaxRounds}").Concat(copies.Select(RowOf)));
    }

    /// <summary>T62: the participant's profile defaults row; null when none is stored.</summary>
    private static Task<Domain.Strategies.ParticipantStrategyDefaults?> ProfileRowAsync(PlatformTestHost host, string sub)
        => host.ReadAsync(db => (
                from d in db.ParticipantStrategyDefaults.AsNoTracking()
                join p in db.Participants on d.ParticipantId equals p.Id
                where p.Sub == sub
                select d)
            .SingleOrDefaultAsync());

    [Fact]
    public async Task T21_17_AnAssistantKeyAndItsToken_Are403_OnEveryT21Route_NothingChanged()
    {
        await using var host = new PlatformTestHost();
        var (owner, _, strategy, listing, negotiation) = await SetUpAsync(host);
        var assistant = await CreateBotAsync(host, owner.Sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);
        var before = await StateAsync(host, owner.Sub);
        var routes = Routes(strategy, listing, negotiation).ToList();
        Assert.Equal(14, routes.Count);

        var failures = new List<string>();
        foreach (var client in new[] { KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                foreach (var (method, path, body) in routes)
                {
                    using var response = await SendAsync(client, method, path, body is null ? null : System.Text.Json.JsonSerializer.Serialize(body, Web));
                    var text = await response.Content.ReadAsStringAsync();
                    if (response.StatusCode != HttpStatusCode.Forbidden || text != GateRefusal)
                        failures.Add($"{method} {path}: {(int)response.StatusCode} {text}");
                }
            }
        }

        Assert.True(failures.Count == 0, "Not refused to an assistant:\n" + string.Join('\n', failures));
        Assert.Equal(before, await StateAsync(host, owner.Sub));
        // The attach's saveAsMyDefaults saved nothing either: the owner has no profile defaults.
        Assert.Null(await ProfileRowAsync(host, owner.Sub));
    }

    [Fact]
    public async Task T21_17_AFullBotKeyAndASignedPass_ActAsTheOwner_OnEveryT21Route()
    {
        await using var host = new PlatformTestHost();
        // The owner's client signs in with a full bot's key (PlatformPartyAsync).
        var (owner, buyer, strategy, listing, negotiation) = await SetUpAsync(host);
        var pass = await IssuePassAsync(host, owner.Sub, NewSession());

        var failures = new List<string>();
        foreach (var byPass in new[] { false, true })
        {
            foreach (var (method, path, body) in Routes(strategy, listing, negotiation))
            {
                if (method == HttpMethod.Delete && path == $"/strategies/{strategy}")
                    continue; // the original is deleted last, below
                using var response = byPass
                    ? await WithPassAsync(host, pass, method, path, body)
                    : await SendAsync(owner.Client, method, path, body is null ? null : System.Text.Json.JsonSerializer.Serialize(body, Web));
                if (!response.IsSuccessStatusCode)
                    failures.Add($"{(byPass ? "pass" : "full bot")} {method} {path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }
        }

        Assert.True(failures.Count == 0, "Refused to the owner's own credential:\n" + string.Join('\n', failures));
        // Each made its own original, as the owner's (two creates).
        Assert.Equal(3, await host.ReadAsync(db => db.Strategies.CountAsync(s => s.OwnerParticipantId == owner.Sub && s.IsActive)));
        using (var delete = await WithPassAsync(host, pass, HttpMethod.Delete, $"/strategies/{strategy}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        // Every copy the two credentials made is the owner's: on each target the set-up's copy
        // (replaced), then per credential one attach, its edit and its detach. None is the buyer's.
        var rows = await CopyRowsAsync(host, owner.Sub);
        var made = rows.Where(r => r.DefaultKind == StrategyDefaultKind.None).ToList();
        Assert.Equal(6, made.Count);
        Assert.All(made, row => Assert.NotNull(row.DetachedAt));
        Assert.Equal([3, 3], made.GroupBy(r => r.TargetId).Select(g => g.Count()).ToArray());
        // T63f (T63-28): on the negotiation, the start's default copy (replaced by the set-up's)
        // and, after each detach, the side's default copy again (2.12); only the last is live.
        var defaults = rows.Where(r => r.DefaultKind != StrategyDefaultKind.None).ToList();
        Assert.Equal(3, defaults.Count);
        Assert.All(defaults, row => Assert.Equal((StrategyTargetKind.Negotiation, negotiation, StrategyDefaultKind.Platform), (row.TargetKind, row.TargetId, row.DefaultKind)));
        Assert.Single(defaults, row => row.DetachedAt is null);
        // The buyer's side holds only its own start's default copy.
        await AssertOnlyTheStartDefaultAsync(host, buyer.Sub, negotiation);
        // The attaches' saveAsMyDefaults saved the end time to the owner's own profile.
        Assert.Equal(60, (await ProfileRowAsync(host, owner.Sub))?.EndsAfterMinutes);
    }

    // ---- T62-07: the start naming an original (T62b) ---------------------------------------------

    /// <summary>A start naming <paramref name="strategy"/>, its end time given and saved to the caller's profile.</summary>
    private static object StartBody(Guid listing, Guid strategy)
        => new { artifactId = listing, callerIntent = "buy", strategyId = strategy, strategyParameters = new { endsAfterMinutes = 45, noLimit = new[] { "lowestValue", "highestValue" } }, saveAsMyDefaults = true };

    [Fact]
    public async Task T62_07_TheStartWithStrategyId_AnAssistantKeyAndItsToken403_NothingStored_AFullBotAndASignedPassStartAsTheOwner()
    {
        await using var host = new PlatformTestHost();
        var seller = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var strategy = await CreateIdAsync(buyer.Client, """{"name":"TEST buyer's","guardrails":{"maxRounds":3}}""");
        var listings = new List<Guid>();
        for (var i = 0; i < 3; i++)
            listings.Add(await ListingTestHarness.CreateIdAsync(seller.Client));

        // An assistant key and its token: T20's gate, 403; no negotiation, no copy, no profile row.
        var assistant = await CreateBotAsync(host, buyer.Sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);
        foreach (var client in new[] { KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                using var response = await SendAsync(client, HttpMethod.Post, "/negotiations", System.Text.Json.JsonSerializer.Serialize(StartBody(listings[0], strategy), Web));
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal(GateRefusal, await response.Content.ReadAsStringAsync());
            }
        }

        Assert.Equal(0, await host.ReadAsync(db => db.Negotiations.CountAsync(n => n.PartyAParticipantId == buyer.Sub)));
        Assert.Empty(await CopyRowsAsync(host, buyer.Sub));
        Assert.Null(await ProfileRowAsync(host, buyer.Sub));

        // A full bot key (the buyer's client) and a signed pass: each start is the buyer's, with
        // the buyer's copy, and the save goes to the buyer's own profile.
        var pass = await IssuePassAsync(host, buyer.Sub, NewSession());
        using (var byBot = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", System.Text.Json.JsonSerializer.Serialize(StartBody(listings[1], strategy), Web)))
            Assert.True(byBot.StatusCode == HttpStatusCode.Created, await byBot.Content.ReadAsStringAsync());
        using (var byPass = await WithPassAsync(host, pass, HttpMethod.Post, "/negotiations", StartBody(listings[2], strategy)))
            Assert.True(byPass.StatusCode == HttpStatusCode.Created, await byPass.Content.ReadAsStringAsync());

        var negotiations = await host.ReadAsync(db => db.Negotiations.AsNoTracking().Where(n => n.PartyAParticipantId == buyer.Sub).Select(n => n.Id).ToListAsync());
        Assert.Equal(2, negotiations.Count);
        var copies = await CopyRowsAsync(host, buyer.Sub);
        Assert.Equal(negotiations.Order(), copies.Select(c => c.TargetId).Order());
        Assert.All(copies, c => Assert.Equal(strategy, c.SourceStrategyId));
        // T63f (T63-28): the seller's side of each holds only the start's platform default copy.
        var sellers = await CopyRowsAsync(host, seller.Sub);
        Assert.Equal(negotiations.Order(), sellers.Select(c => c.TargetId).Order());
        Assert.All(sellers, c => Assert.Equal((StrategyDefaultKind.Platform, (DateTimeOffset?)null), (c.DefaultKind, c.DetachedAt)));
        Assert.Equal(45, (await ProfileRowAsync(host, buyer.Sub))?.EndsAfterMinutes);
    }

    [Fact]
    public async Task T21_17_ThePlatformAlone_HasNoStrategyRoute_401_NothingChanged()
    {
        await using var host = new PlatformTestHost();
        var (owner, _, strategy, listing, negotiation) = await SetUpAsync(host);
        var before = await StateAsync(host, owner.Sub);

        var failures = new List<string>();
        foreach (var (method, path, body) in Routes(strategy, listing, negotiation))
        {
            using var response = await SignedAsync(host, method, path, body);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
                failures.Add($"{method} {path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        Assert.True(failures.Count == 0, "Answered to the Platform alone:\n" + string.Join('\n', failures));
        Assert.Equal(before, await StateAsync(host, owner.Sub));
    }
}
