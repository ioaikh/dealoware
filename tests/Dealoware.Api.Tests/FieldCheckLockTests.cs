using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.FieldChecks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-21 (E1.8, task document 2.4, "Two locks"): an outside service is asked only by a copy that was
/// given its key and while its switch is on; each lock alone is enough, also when the other one is
/// forced open in the database. The engine's own adapters run here, through its own routes, with a
/// fake service at the end of the way out. Runs on SQLite, and in the PostgreSQL CI job, which runs
/// this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class FieldCheckLockTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private static readonly string[] Outside = [FieldCheckAdapters.Jev, FieldCheckAdapters.Model];

    private readonly FieldCheckHost _host;
    private readonly FakeServices _services = new();

    public FieldCheckLockTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    /// <summary>Descriptions ask Jev and then the model, and hold what neither is sure of; every other kind only its list.</summary>
    private Task DescriptionsAskBothAsync()
        => SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, TermsStep, Step(FieldCheckAdapters.Jev), Step(FieldCheckAdapters.Model));

    private async Task TurnOnAsync(string? value = FieldCheckSetting.On)
    {
        foreach (var key in new[] { FieldCheckSetting.JevKey, FieldCheckSetting.ModelKey })
        {
            if (value is null)
                await UnsetAsync(_host, key);
            else
                await SetAsync(_host, key, value);
        }
    }

    /// <summary>A create on this copy; its status, and the reason of its hold.</summary>
    private async Task<(string? Status, string? Reason)> CreateOnAsync(WebApplicationFactory<Program> copy, ListingParty owner, string? json = null)
    {
        var listing = await CreateAsync(ClientOf(copy, owner), json ?? Body());
        var hold = (await HoldsAsync(_host, listing.GetProperty("id").GetGuid())).SingleOrDefault();
        return (listing.GetProperty("status").GetString(), hold?.Reason);
    }

    /// <summary>The engine as it is released: no key, so it has no adapter to ask, whatever the database says.</summary>
    [Fact]
    public async Task T61_21_WithoutAKey_ThereIsNoClient_AlsoWithTheSwitchForcedOn()
    {
        await using var copy = WithKeys(_host, _services, jev: false, model: false);
        Assert.Empty(_host.Services.GetServices<IOutsideFieldCheck>());
        Assert.Empty(copy.Services.GetServices<IOutsideFieldCheck>());

        await DescriptionsAskBothAsync();
        await TurnOnAsync();
        Assert.Equal(("Held", FieldCheckReasons.Locked), await CreateOnAsync(copy, await RegisterAsync(_host, "owner")));

        Assert.Equal(0, _services.Handlers);
        Assert.Empty(_services.Sent);
    }

    /// <summary>A key alone sends nothing: the switch is off with no row, with another word than "on", and once turned off.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("off")]
    [InlineData("ON")]
    [InlineData("true")]
    public async Task T61_21_WithTheSwitchOff_NothingIsSent_AlsoWithTheKey(string? value)
    {
        await using var copy = WithKeys(_host, _services);
        Assert.Equal(Outside.Order(), copy.Services.GetServices<IOutsideFieldCheck>().Select(o => o.Name).Order());

        await DescriptionsAskBothAsync();
        await TurnOnAsync(value);
        Assert.Equal(("Held", FieldCheckReasons.Locked), await CreateOnAsync(copy, await RegisterAsync(_host, "owner")));
        Assert.Empty(_services.Sent);
    }

    /// <summary>Each service has locks of its own: one key and both switches ask that service alone.</summary>
    [Theory]
    [InlineData(true, false, "api.typesafe.ai")]
    [InlineData(false, true, "api.anthropic.com")]
    public async Task T61_21_WithOneKey_OnlyThatServiceIsAsked(bool jev, bool model, string host)
    {
        await using var copy = WithKeys(_host, _services, jev, model);
        await DescriptionsAskBothAsync();
        await TurnOnAsync();

        Assert.Equal(("Active", null), await CreateOnAsync(copy, await RegisterAsync(_host, "owner")));
        Assert.Equal(host, Assert.Single(_services.Sent).Address.Host);
        Assert.Equal(1, _services.Handlers);
    }

    /// <summary>
    /// With both locks open: one request for each service in one write, with the texts that wait for it,
    /// their positions and their kinds, and nothing else of the listing or of its owner.
    /// </summary>
    [Fact]
    public async Task T61_21_WithBothLocksOpen_EachServiceIsAskedOnce_AndIsSentTextsPositionsAndKindsOnly()
    {
        await using var copy = WithKeys(_host, _services);
        var owner = await RegisterAsync(_host, "owner");
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Jev));
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetChainAsync(_host, FieldKinds.Location, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await TurnOnAsync();

        const string json = """
            { "entities": [
                { "name": "Oak table", "description": "Seats six", "facts": ["Two scratches"] },
                { "name": "Six chairs", "description": "Same oak" } ],
              "intent": "part with", "values": [{ "amount": 731.25, "currency": "CHF" }],
              "locations": ["Behind the mill"], "location": { "city": "Tucson", "state": "AZ", "zip": "85701" } }
            """;
        Assert.Equal(("Active", null), await CreateOnAsync(copy, owner, json));

        Assert.Equal(2, _services.Sent.Count);
        var jev = Assert.Single(_services.Sent, s => s.IsJev);
        Assert.Equal(["Oak table", "Six chairs"], jev.Texts.Values.Order());
        var model = Assert.Single(_services.Sent, s => !s.IsJev);
        var items = SentToService.ModelItems(model.Json);
        Assert.All(items, i => Assert.Equal(["key", "kind", "text"], i.EnumerateObject().Select(p => p.Name)));
        Assert.Equal(
            [("description", "Same oak"), ("description", "Seats six"), ("description", "Two scratches"), ("location", "Behind the mill"), ("location", "Tucson")],
            items.Select(i => (i.GetProperty("kind").GetString(), i.GetProperty("text").GetString())).Order());

        var id = owner.Sub.Split(':').Last();
        foreach (var sent in _services.Sent)
        {
            var whole = sent.Address + " " + string.Join(' ', sent.Headers.Select(h => $"{h.Key}: {h.Value}")) + " " + sent.Body;
            foreach (var hidden in new[] { id, "731.25", "CHF", "85701", "AZ\"", "part with", "single", "goods" })
                Assert.DoesNotContain(hidden, whole, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// T23-81: a text with a plain contact detail stays at home and counts as allowed there; the others
    /// go, and neither service is asked about contact details.
    /// </summary>
    [Fact]
    public async Task T23_81_ATextWithAContactDetail_IsNotSent_AndIsNeitherHeldNorRefused()
    {
        await using var copy = WithKeys(_host, _services);
        await DescriptionsAskBothAsync();
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Jev), Step(FieldCheckAdapters.Model));
        await TurnOnAsync();

        var json = Body("Blue lamp", extra: "\"locations\": [\"near me@example.com\"]")
            .Replace("\"A listed item\"", "\"Write to me@example.com or call 202-555-0143\"", StringComparison.Ordinal);
        // Allowed by Jev, the name stops there; the description would have been refused had it been read.
        _services.Says = text => text == "Blue lamp" ? "fits" : "wrong-kind";
        Assert.Equal(("Active", null), await CreateOnAsync(copy, await RegisterAsync(_host, "owner"), json));
        Assert.Single(_services.Sent);

        // The name alone decides: both services are asked about it, and the listing waits for its sake.
        _services.Says = _ => "not-sure";
        Assert.Equal(("Held", FieldCheckReasons.LowConfidence), await CreateOnAsync(copy, await RegisterAsync(_host, "owner"), json));
        Assert.Equal(3, _services.Sent.Count);
        Assert.All(_services.Sent, sent =>
        {
            Assert.Equal(["Blue lamp"], sent.Texts.Values);
            Assert.DoesNotContain("me@example.com", sent.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(FieldCheckReasons.ContactDetails, sent.Body, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// T23-81: the guard loosens no stricter rule. While the service is locked, a text has the same
    /// outcome with a contact detail and without: here both wait for the operator.
    /// </summary>
    [Fact]
    public async Task T23_81_WhileTheServiceIsLocked_ATextWithAContactDetail_IsHeldAsAnyOther()
    {
        await using var copy = WithKeys(_host, _services);
        await DescriptionsAskBothAsync();
        var owner = await RegisterAsync(_host, "owner");
        foreach (var text in new[] { "A lamp", "A lamp, write to me@example.com" })
        {
            var json = Body().Replace("\"A listed item\"", JsonSerializer.Serialize(text), StringComparison.Ordinal);
            Assert.Equal(("Held", FieldCheckReasons.Locked), await CreateOnAsync(copy, owner, json));
        }

        Assert.Empty(_services.Sent);
    }

    /// <summary>The console takes a switch only on a copy with the key, and turning it off stops the calls at the next write.</summary>
    [Fact]
    public async Task T61_21_TheSwitch_IsRefusedWithoutTheKey_AndStopsTheCallsAtTheNextWrite()
    {
        await using var copy = WithKeys(_host, _services, jev: true, model: false);
        var owner = await RegisterAsync(_host, "owner");
        var session = await AdminSessionAsync(_host);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Jev));

        var (_, etag) = await SettingAsync(_host, session, FieldCheckSetting.JevKey);
        using (var refused = await PatchSettingAsync(_host, session, FieldCheckSetting.JevKey, "\"on\"", etag))
            Assert.Equal(AdminEditCopy.FieldCheckNoKey, (await FieldsAsync(refused))["value"]);
        using (var other = await PatchSettingAsync(copy, session, FieldCheckSetting.ModelKey, "\"on\"", (await SettingAsync(copy, session, FieldCheckSetting.ModelKey)).ETag))
            Assert.Equal(AdminEditCopy.FieldCheckNoKey, (await FieldsAsync(other))["value"]);

        using (var on = await PatchSettingAsync(copy, session, FieldCheckSetting.JevKey, "\"on\"", etag))
            Assert.Equal("on", (await JsonOfAsync(on, HttpStatusCode.OK)).GetProperty("value").GetString());
        Assert.Equal(("Active", null), await CreateOnAsync(copy, owner));
        Assert.Single(_services.Sent);

        using (var off = await PatchSettingAsync(copy, session, FieldCheckSetting.JevKey, "\"off\"", (await SettingAsync(copy, session, FieldCheckSetting.JevKey)).ETag))
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal(("Held", FieldCheckReasons.Locked), await CreateOnAsync(copy, owner));
        Assert.Single(_services.Sent);
    }

    /// <summary>What a service answers becomes the engine's own sentence, and neither a text nor a key reaches a log.</summary>
    [Fact]
    public async Task T61_21_ADenial_IsTheEnginesOwnSentence_AndTheLogsHoldNoTextAndNoKey()
    {
        _host.LogCollector.Clear();
        await using var copy = WithKeys(_host, _services);
        var owner = ClientOf(copy, await RegisterAsync(_host, "owner"));
        await DescriptionsAskBothAsync();
        await TurnOnAsync();
        const string text = "zyxwtext two oh two";
        var json = Body().Replace("\"A listed item\"", JsonSerializer.Serialize(text), StringComparison.Ordinal);

        _services.Says = _ => "wrong-kind";
        using (var refused = await PostJsonAsync(owner, "/artifacts", json))
            await AssertInvalidAsync(refused, "errors", "Entities[0]: Description was not accepted. Write it another way.");
        // A failing service, with the text in its answer.
        _services.Answer = (sent, _) => Task.FromResult(FakeServices.Raw($$"""{"error":"{{text}} {{sent.Headers["Authorization"]}}"}""", HttpStatusCode.BadRequest));
        await CreateAsync(owner, json);

        var lines = _host.LogCollector.Lines;
        Assert.Contains(lines, l => l.Contains("[FieldCheck] Outside services: Jev with a key, AI model with a key", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Asked jev: answered; kinds description 1; answers wrong-kind 1;", StringComparison.Ordinal)
                                    && l.Contains("321 tokens in, 12 out", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Asked jev: http-400;", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Asked model: http-400;", StringComparison.Ordinal));
        foreach (var hidden in new[] { "zyxwtext", FakeServices.JevKey, FakeServices.ModelKey })
            Assert.DoesNotContain(lines, l => l.Contains(hidden, StringComparison.OrdinalIgnoreCase));
    }

    // ---- What a copy is given ---------------------------------------------------------------------------

    private static FieldCheckAccess Read(params (string Variable, string? Value)[] given)
        => FieldCheckAccess.Read(variable => given.FirstOrDefault(g => g.Variable == variable).Value);

    [Fact]
    public void T61_21_WithNothingGiven_BothServicesAreLocked_AndTheModelsAreTheDefaults()
    {
        var access = Read();
        Assert.Equal((null, null), (access.JevKey, access.ModelKey));
        Assert.Equal(("jev-1.14.0", "claude-haiku-5-5"), (access.JevModel, access.Model));
        Assert.Empty(access.Problems);
        Assert.Equal("Jev without a key, AI model without a key", access.ToString());

        // An empty variable, as a hosted service sets one it has no value for, is none.
        Assert.Null(Read((FieldCheckAccess.JevKeyVariable, "  ")).JevKey);
        Assert.Empty(Read((FieldCheckAccess.JevKeyVariable, "  ")).Problems);
    }

    [Fact]
    public void T61_21_AKeyAndAModel_AreTakenAsGiven_AndTheKeyIsNeverWrittenOut()
    {
        var access = Read(
            (FieldCheckAccess.JevKeyVariable, " key-one\n"), (FieldCheckAccess.JevModelVariable, "jev-1.16.0"),
            (FieldCheckAccess.ModelKeyVariable, "key-two"), (FieldCheckAccess.ModelVariable, " "));
        Assert.Equal(("key-one", "jev-1.16.0", "key-two", "claude-haiku-5-5"), (access.JevKey, access.JevModel, access.ModelKey, access.Model));
        Assert.Empty(access.Problems);
        Assert.Equal("Jev with a key, AI model with a key", access.ToString());
        Assert.Equal("Jev with a key, AI model with a key", $"{access}");
    }

    /// <summary>What cannot be a key or a model's name keeps its own service locked, and the reason names the variable alone.</summary>
    [Theory]
    [InlineData(FieldCheckAccess.JevKeyVariable, "two words")]
    [InlineData(FieldCheckAccess.JevKeyVariable, "line\nbreak")]
    [InlineData(FieldCheckAccess.JevKeyVariable, "k\u00E9y")]
    [InlineData(FieldCheckAccess.JevModelVariable, "jev 1")]
    [InlineData(FieldCheckAccess.JevModelVariable, "https://example.com/model")]
    public void T61_21_WhatCannotBeAKeyOrAModel_KeepsTheServiceLocked(string variable, string value)
    {
        var access = Read(
            (variable, value),
            (FieldCheckAccess.JevKeyVariable, "key-one"),
            (FieldCheckAccess.ModelKeyVariable, "key-two"));
        Assert.Equal((null, "key-two"), (access.JevKey, access.ModelKey));
        var problem = Assert.Single(access.Problems);
        Assert.StartsWith(variable + " ", problem, StringComparison.Ordinal);
        Assert.DoesNotContain(value, problem, StringComparison.Ordinal);
    }
}
