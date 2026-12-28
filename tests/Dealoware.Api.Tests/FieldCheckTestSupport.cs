using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.FieldChecks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61: the field checks' setup as a test makes it: a setting, a kind's chain, an entry. Each is
/// written to the host's store as the console writes it, so the next write reads it. A class that
/// uses it puts the store back with <see cref="ResetAsync"/>, since other classes share it.
/// </summary>
internal static class FieldCheckTestSupport
{
    /// <summary>
    /// The two settings an engine before T23 had, which refused contact details: each one's key and the
    /// id of its row. A database may still hold the rows; this engine reads neither.
    /// </summary>
    public static readonly (string Key, Guid Id)[] OldContactSwitches =
    [
        ("offer-terms-contact-check", new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101500")),
        ("listing-contact-check", new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101600")),
    ];

    /// <summary>One step: the term list, stopping on allow and deny, as in the starting setup.</summary>
    public static readonly FieldCheckStep TermsStep = FieldCheckChain.StartingSteps[0];

    public static FieldCheckStep Step(string adapter, string onAllow = "stop", string onDeny = "stop", string onUnsure = "next")
        => new(adapter, onAllow, onDeny, onUnsure);

    /// <summary>
    /// A participant of the Platform's host, where nobody registers alone: the person's client, its
    /// contact email verified.
    /// </summary>
    public static async Task<ListingParty> RegisterAsync(FieldCheckHost host, string role)
        => (await DoorwayTestSupport.PartyAsync(host, role)).Person;

    /// <summary>An owner's listing with a buyer's negotiation and the owner's open offer in it, on that host.</summary>
    public static async Task<NegotiationDealHelper.Deal> OpenDealAsync(FieldCheckHost host, bool repeatable = false)
    {
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        var listing = await CreateIdAsync(owner.Client, repeatable ? RepeatableBody() : Body());
        return new NegotiationDealHelper.Deal(owner, listing, await NegotiationDealHelper.SideAsync(owner, buyer, listing));
    }

    /// <summary>Stores a setting's value, whatever it is: a bad one as a hand edit of the database would.</summary>
    public static Task SetAsync(WebApplicationFactory<Program> host, string key, string value, Guid? rowId = null) => ReadAsync(host, async db =>
    {
        await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
        var row = EngineSetting.Unsaved(rowId ?? FieldCheckSetting.RowIds[key], key);
        row.Edit(value, DateTimeOffset.UtcNow);
        db.EngineSettings.Add(row);
        return await db.SaveChangesAsync();
    });

    public static Task UnsetAsync(WebApplicationFactory<Program> host, string key)
        => ReadAsync(host, db => db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync());

    /// <summary>Stores a kind's chain: these steps (the starting one when none is given) and this end rule.</summary>
    public static Task SetChainAsync(WebApplicationFactory<Program> host, string kind, string endRule, params FieldCheckStep[] steps)
        => ReadAsync(host, async db =>
        {
            await db.FieldCheckChains.Where(c => c.Kind == kind).ExecuteDeleteAsync();
            var chain = FieldCheckChain.Starting(kind);
            chain.Edit(steps.Length == 0 ? FieldCheckChain.StartingSteps : steps, endRule, DateTimeOffset.UtcNow);
            db.FieldCheckChains.Add(chain);
            return await db.SaveChangesAsync();
        });

    public static Task AddTermAsync(WebApplicationFactory<Program> host, string kind, string list, string term)
        => ReadAsync(host, db =>
        {
            db.FieldCheckTerms.Add(FieldCheckTerm.Create(kind, list, term, DateTimeOffset.UtcNow));
            return db.SaveChangesAsync();
        });

    /// <summary>A word that waits in the queue, as the AI model's adapter stores one.</summary>
    public static Task<FieldTermProposal> AddProposalAsync(
        WebApplicationFactory<Program> host, string word, string kind = FieldKinds.Description, string list = FieldTermLists.Refuse)
        => ReadAsync(host, async db =>
        {
            var proposal = FieldTermProposal.Propose(kind, list, word, FieldCheckAdapters.Model, DateTimeOffset.UtcNow);
            db.FieldTermProposals.Add(proposal);
            await db.SaveChangesAsync();
            // As the database keeps it: PostgreSQL's times have microseconds, and the edit token holds the time.
            return await db.FieldTermProposals.AsNoTracking().SingleAsync(p => p.Id == proposal.Id);
        });

    /// <summary>The setup as on a new engine: no stored chain, no entry, no proposed word, no setting. Holds are left as they are.</summary>
    public static Task ResetAsync(WebApplicationFactory<Program> host) => ReadAsync(host, async db =>
    {
        await db.FieldCheckChains.ExecuteDeleteAsync();
        await db.FieldCheckTerms.ExecuteDeleteAsync();
        await db.FieldTermProposals.ExecuteDeleteAsync();
        string[] keys = [.. FieldCheckSetting.Keys, .. OldContactSwitches.Select(s => s.Key)];
        await db.EngineSettings.Where(s => keys.Contains(s.Key)).ExecuteDeleteAsync();
        return 0;
    });

    /// <summary>Every hold a listing has had, oldest first.</summary>
    public static Task<List<ListingHold>> HoldsAsync(WebApplicationFactory<Program> host, Guid listing)
        => ReadAsync(host, async db => (await db.ListingHolds.AsNoTracking().Where(h => h.ArtifactId == listing).ToListAsync())
            .OrderBy(h => h.HeldAt).ToList());

    /// <summary>
    /// An open hold as the release before T23 leaves one: the field check's doubt about a name, with no
    /// <c>Findings</c>. That release told its owner only when the listing became Held.
    /// </summary>
    public static Task SeedOldHoldAsync(WebApplicationFactory<Program> host, Guid listing) => ReadAsync(host, async db =>
    {
        var hold = ListingHold.Open(
            listing,
            ListingHoldFindings.Of(new ListingDoubt(ListingHold.SourceFieldCheck, FieldKinds.Subject, FieldCheckReasons.NotListed)),
            DateTimeOffset.UtcNow);
        db.ListingHolds.Add(hold);
        await db.SaveChangesAsync();
        return await db.ListingHolds.Where(h => h.Id == hold.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.Findings, (string?)null));
    });

    /// <summary>
    /// Puts a listing on hold through its owner's real edit, whose only change is a new free-text
    /// location: not material, so the open offers stay (T10 spec §5.5). The end rule of locations is
    /// hold for this one edit. An Active listing becomes Held; a Paused one stays Paused with an open
    /// hold. A later edit with a sure text takes this doubt out of the hold (T23). The edit's answer.
    /// </summary>
    public static async Task<JsonElement> HoldByEditAsync(WebApplicationFactory<Program> host, HttpClient owner, Guid listing, bool repeatable = false, string name = "Listing item")
    {
        await SetChainAsync(host, FieldKinds.Location, FieldCheckEndRules.Hold);
        try
        {
            var version = (await ListingAsync(host, listing)).Version;
            return await EditOkAsync(owner, listing, WithLocation($"near the river {Guid.NewGuid():N}", repeatable, name), version);
        }
        finally
        {
            await ReadAsync(host, db => db.FieldCheckChains.Where(c => c.Kind == FieldKinds.Location).ExecuteDeleteAsync());
        }
    }

    /// <summary>The harness's body with one free-text location added.</summary>
    public static string WithLocation(string location, bool repeatable = false, string name = "Listing item")
        => Body(name, extra: $"\"locations\": [{JsonSerializer.Serialize(location)}]" + (repeatable ? ", \"kind\": \"repeatable\"" : string.Empty));

    /// <summary>The operator's release; the answer.</summary>
    public static async Task<HttpResponseMessage> ReleaseAsync(WebApplicationFactory<Program> host, Guid session, Guid listing, string? ifMatch = null)
        => await AdminSendAsync(
            host, HttpMethod.Post, $"/admin/api/artifacts/{listing}/release", session,
            ifMatch: ifMatch ?? await AdminETagAsync(host, session, listing));

    public static async Task ReleaseOkAsync(WebApplicationFactory<Program> host, Guid listing)
    {
        var session = await AdminSessionAsync(host);
        using var response = await ReleaseAsync(host, session, listing);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"release: {(int)response.StatusCode} {text}");
    }

    // ---- The console's answers ----

    /// <summary>
    /// The same engine with a client for these outside services, as if their keys had been given: a
    /// stand-in that is there to be found and that no test asks.
    /// </summary>
    public static WebApplicationFactory<Program> WithServices(WebApplicationFactory<Program> host, params string[] adapters)
        => host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            foreach (var adapter in adapters)
                services.AddSingleton<IOutsideFieldCheck>(new NeverAsked(adapter));
        }));

    private sealed class NeverAsked(string name) : IOutsideFieldCheck
    {
        public string Name => name;

        public Task<OutsideFieldAnswer> AskAsync(OutsideFieldCall call, CancellationToken cancellationToken)
            => throw new InvalidOperationException("No test asks this service.");
    }

    /// <summary>
    /// The same engine as another copy that was given these services' keys, with the engine's own
    /// adapters and <paramref name="services"/> as their way out.
    /// </summary>
    public static WebApplicationFactory<Program> WithKeys(
        WebApplicationFactory<Program> host, FakeServices services, bool jev = true, bool model = true)
        => host.WithWebHostBuilder(builder =>
        {
            if (jev)
                builder.UseSetting(FieldCheckAccess.JevKeyVariable, FakeServices.JevKey);
            if (model)
                builder.UseSetting(FieldCheckAccess.ModelKeyVariable, FakeServices.ModelKey);
            builder.ConfigureTestServices(all =>
            {
                all.RemoveAll<FieldCheckTransport>();
                all.AddSingleton<FieldCheckTransport>(services);
            });
        });

    /// <summary>One of the three settings as the console reads it, with its token.</summary>
    public static async Task<(JsonElement Body, string ETag)> SettingAsync(WebApplicationFactory<Program> host, Guid session, string key)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, AdminEngineSettingsEndpoints.FieldCheckPaths[key], session);
        return (await JsonOfAsync(response, HttpStatusCode.OK), Assert.Single(response.Headers.GetValues("ETag")));
    }

    public static Task<HttpResponseMessage> PatchSettingAsync(WebApplicationFactory<Program> host, Guid session, string key, string json, string etag)
        => AdminSendAsync(host, HttpMethod.Patch, AdminEngineSettingsEndpoints.FieldCheckPaths[key], session, $$"""{"value":{{json}}}""", etag);

    /// <summary>The body of an answer with this status, or the test fails with the answer.</summary>
    public static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>The console's 400 with a fields map: each field's sentence.</summary>
    public static async Task<Dictionary<string, string>> FieldsAsync(HttpResponseMessage response)
    {
        var body = await JsonOfAsync(response, HttpStatusCode.BadRequest);
        Assert.True(body.TryGetProperty("fields", out var fields), body.GetRawText());
        return fields.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    /// <summary>The console's 400 that says nothing but that.</summary>
    public static async Task AssertGenericAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        Assert.Equal("""{"error":"BadRequest"}""", text);
    }

    /// <summary>The owner pauses, resumes or completes the listing: 200, and its new state.</summary>
    public static async Task<JsonElement> MoveOkAsync(HttpClient owner, Guid listing, string move)
    {
        using var response = await owner.PostAsync($"/artifacts/{listing}/{move}", null);
        return await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);
    }

    /// <summary>The console's 409 with this sentence.</summary>
    public static async Task AssertSentenceAsync(HttpResponseMessage response, string sentence)
    {
        var body = await JsonOfAsync(response, HttpStatusCode.Conflict);
        Assert.Equal((AdminDeny.GenericConflict, sentence), (body.GetProperty("error").GetString(), body.GetProperty("message").GetString()));
    }

    /// <summary>What an audit row keeps of a chain, an entry or a proposed word.</summary>
    public static JsonElement SetupOf(string? snapshot)
    {
        Assert.NotNull(snapshot);
        return JsonDocument.Parse(snapshot).RootElement.GetProperty("FieldCheckSetup").Clone();
    }

    /// <summary>The version an audit row names.</summary>
    public static int VersionOf(string? snapshot)
    {
        Assert.NotNull(snapshot);
        return JsonDocument.Parse(snapshot).RootElement.GetProperty("EntityVersion").GetInt32();
    }

    /// <summary>A 400 of the validator's shape with these lines under <c>errors</c>, in this order, and no other.</summary>
    public static async Task AssertInvalidAsync(HttpResponseMessage response, string key, params string[] lines)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors");
        Assert.Equal([key], errors.EnumerateObject().Select(p => p.Name));
        Assert.Equal(lines, errors.GetProperty(key).EnumerateArray().Select(e => e.GetString()!));
    }
}

/// <summary>
/// T61's host for the tests that change the field checks' setup or need the doorway: the Platform's
/// test host with a PostgreSQL database of its own, so no other class sees a changed switch.
/// </summary>
public class FieldCheckHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_field_checks";
}
