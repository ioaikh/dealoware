using System.Net;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61: the field checks' setup as a test makes it: a setting, a kind's chain, an entry. Each is
/// written to the host's store as the console writes it, so the next write reads it. A class that
/// uses it puts the store back with <see cref="ResetAsync"/>, since other classes share it.
/// </summary>
internal static class FieldCheckTestSupport
{
    public const string ContactInName =
        "Entities[0]: Name cannot contain contact details (an email address, a link or a phone number).";

    public const string ContactInDescription =
        "Entities[0]: Description cannot contain contact details (an email address, a link or a phone number).";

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
    public static Task SetAsync(WebApplicationFactory<Program> host, string key, string value) => ReadAsync(host, async db =>
    {
        await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
        var row = EngineSetting.Unsaved(FieldCheckSetting.RowIds[key], key);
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

    /// <summary>The setup as on a new engine: no stored chain, no entry, no setting. Holds are left as they are.</summary>
    public static Task ResetAsync(WebApplicationFactory<Program> host) => ReadAsync(host, async db =>
    {
        await db.FieldCheckChains.ExecuteDeleteAsync();
        await db.FieldCheckTerms.ExecuteDeleteAsync();
        await db.EngineSettings.Where(s => FieldCheckSetting.Keys.Contains(s.Key)).ExecuteDeleteAsync();
        return 0;
    });

    /// <summary>Every hold a listing has had, oldest first.</summary>
    public static Task<List<ListingHold>> HoldsAsync(WebApplicationFactory<Program> host, Guid listing)
        => ReadAsync(host, async db => (await db.ListingHolds.AsNoTracking().Where(h => h.ArtifactId == listing).ToListAsync())
            .OrderBy(h => h.HeldAt).ToList());

    /// <summary>
    /// Puts a listing on hold through its owner's real edit, whose only change is a new free-text
    /// location: not material, so the open offers stay (T10 spec §5.5). The end rule of locations is
    /// hold for this one edit. An Active listing becomes Held; a Paused one stays Paused with an open
    /// hold. The edit's answer.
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
public sealed class FieldCheckHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_field_checks";
}
