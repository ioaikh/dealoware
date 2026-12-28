using Dealoware.Api.Auth;
using Dealoware.Api.Knowledge;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.FieldChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-09 (E9.6, E1.8, task document 2.6, D3; T61's task document, section 1): T61's field check
/// behind the seam of public knowledge, as the engine registers it. The whole text passes the
/// chain of descriptions, and no other kind's; a refused word, an end rule that
/// refuses and one that would hold a listing are each a refusal with the check's own sentence, and no
/// hold is made; with the starting setup an ordinary text passes. An outside service is asked once
/// with the text as it is, within the share of the participant whose request it is, and a word the AI
/// model proposes waits for the operator. At the owner's rewrite a refusal is 400 with that sentence,
/// and nothing is written. T23-80, T23-81: a contact detail refuses nothing, and a text in which the
/// engine's own rules find one is sent to no outside service. Runs on SQLite, and in the PostgreSQL CI
/// job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class KnowledgeFieldCheckTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private const string NotAccepted = "Public knowledge was not accepted. Write it another way.";
    private const string Text = "We restore old bicycles.\n\n- Steel frames, 48 to 60 cm\n- Collection on 2026-12-28";

    private static readonly string[] CountKinds = [SpeedWindow.FieldCheckDayKind, SpeedWindow.FieldCheckWhoKind];

    private readonly FieldCheckHost _host;

    public KnowledgeFieldCheckTests(FieldCheckHost host)
    {
        _host = host;
    }

    public async Task InitializeAsync()
    {
        await ResetAsync(_host);
        await ReadAsync(_host, db => db.SpeedWindows.Where(w => CountKinds.Contains(w.Kind)).ExecuteDeleteAsync());
    }

    public Task DisposeAsync() => InitializeAsync();

    /// <summary>
    /// The seam's answer to this text, asked as a write of the caller asks it: every registered check
    /// in a request's own scope, null when the text passes.
    /// </summary>
    private static async Task<string?> ReasonAsync(WebApplicationFactory<Program> host, string text, string? sub = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        if (sub is not null)
        {
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Items[CallerCheck.ItemKey] = new CheckedCaller(sub, Guid.Parse(sub["participant:".Length..]), Guid.NewGuid(), null, null, IsApiKey: true);
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        }

        var result = await scope.ServiceProvider.GetRequiredService<PublicKnowledgeChecks>().CheckAsync(text);
        Assert.Equal(result.Passes, result.Reason is null);
        return result.Reason;
    }

    [Fact]
    public async Task T47_09_TheEngineRegistersTheFieldCheck_BesideThePassingOne_AndAnOrdinaryTextPasses()
    {
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                // T23: the prohibited list before it, so that no outside call is made for a text the list refuses.
                [typeof(PassingPublicKnowledgeCheck), typeof(PublicKnowledgeProhibitedCheck), typeof(PublicKnowledgeFieldCheck)],
                scope.ServiceProvider.GetServices<IPublicKnowledgeCheck>().Select(c => c.GetType()));
        }

        // The starting setup: the term list, then allow.
        Assert.Null(await ReasonAsync(_host, Text));
        Assert.Null(await ReasonAsync(_host, new string('x', KnowledgeText.MaxLength)));
    }

    [Fact]
    public async Task T47_09_ARefusedWordOfDescriptions_RefusesThePublicText_AnotherKindsDoesNot()
    {
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Refuse, "bicycles");
        Assert.Null(await ReasonAsync(_host, Text));

        await AddTermAsync(_host, FieldKinds.Description, FieldTermLists.Refuse, "fireworks");
        Assert.Null(await ReasonAsync(_host, Text));
        Assert.Equal("Public knowledge cannot contain \"fireworks\".", await ReasonAsync(_host, Text + "\n- We also sell FIREWORKS."));

        // An entry for every kind reads the text too.
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "steel frames");
        Assert.Equal("Public knowledge cannot contain \"steel frames\".", await ReasonAsync(_host, Text));
    }

    /// <summary>D3: a listing with such a description would be held; a file has no held state.</summary>
    [Theory]
    [InlineData(FieldCheckEndRules.Hold)]
    [InlineData(FieldCheckEndRules.Refuse)]
    public async Task T47_09_ATextNoStepIsSureOf_IsRefused_WhereAListingWouldBeHeldOrRefused_AndNoHoldIsMade(string endRule)
    {
        var holds = await ReadAsync(_host, db => db.ListingHolds.CountAsync());
        await SetChainAsync(_host, FieldKinds.Description, endRule);
        Assert.Equal(NotAccepted, await ReasonAsync(_host, Text));
        Assert.Equal(holds, await ReadAsync(_host, db => db.ListingHolds.CountAsync()));

        // A cleared file has nothing to check, and a text that is an accepted entry is sure.
        foreach (var blank in new[] { string.Empty, " \r\n\t" })
            Assert.Null(await ReasonAsync(_host, blank));
        await AddTermAsync(_host, FieldKinds.Description, FieldTermLists.Accept, "collection only");
        Assert.Null(await ReasonAsync(_host, "Collection only."));

        // Another kind's end rule is not a public text's.
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Allow);
        await SetChainAsync(_host, FieldKinds.Subject, endRule);
        Assert.Null(await ReasonAsync(_host, Text));
    }

    /// <summary>
    /// T23-80, T23-81: with the starting setup, and with a service on that would refuse every text,
    /// one with a contact detail passes and is not sent. The end rule does not judge it either.
    /// </summary>
    [Theory]
    [InlineData("Write to anna@example.com")]
    [InlineData("call 202-555-0143 after six")]
    [InlineData("see www.example.org")]
    public async Task T23_80_AContactDetail_RefusesNoPublicText_AndIsSentToNoService(string contact)
    {
        Assert.Null(await ReasonAsync(_host, contact));

        var services = new FakeServices { Says = _ => "wrong-kind" };
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Refuse, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = await RegisterAsync(_host, "owner");
        Assert.Null(await ReasonAsync(copy, contact, owner.Sub));
        Assert.Empty(services.Sent);
        Assert.Equal(NotAccepted, await ReasonAsync(copy, Text, owner.Sub));
        Assert.Single(services.Sent);
    }

    [Fact]
    public async Task T47_09_AnOutsideService_IsAskedOnceWithTheWholeText_InTheCallersShare_AndAProposedWordWaits()
    {
        var services = new FakeServices { Proposes = sent => [new { key = sent.Texts.Keys.Single(), list = "refuse", word = "old bicycles" }] };
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = await RegisterAsync(_host, "owner");

        Assert.Null(await ReasonAsync(copy, Text, owner.Sub));
        Assert.Equal([Text], Assert.Single(services.Sent).Texts.Values);

        // Counted in this participant's share and in the day of all, as a listing's check is.
        var counts = await ReadAsync(_host, async db => (await db.SpeedWindows.AsNoTracking().Where(w => CountKinds.Contains(w.Kind)).ToListAsync())
            .Select(w => (w.Kind, w.Subject, w.Count)).Order().ToList());
        Assert.Equal(
            [(SpeedWindow.FieldCheckDayKind, FieldCheckAdapters.Model, 1), (SpeedWindow.FieldCheckWhoKind, SpeedWindow.FieldCheckWhoSubject(owner.Sub), 1)],
            counts);

        // The word waits for the operator and acts on nothing.
        var word = Assert.Single(await ReadAsync(_host, db => db.FieldTermProposals.AsNoTracking().ToListAsync()));
        Assert.Equal((FieldKinds.Description, FieldTermLists.Refuse, "old bicycles", FieldTermProposal.Pending), (word.Kind, word.List, word.Term, word.State));

        // Its deny is a refusal in the engine's own words; its doubt too, since a file cannot be held.
        foreach (var says in new[] { "wrong-kind", "not-sure" })
        {
            services.Says = _ => says;
            Assert.Equal(NotAccepted, await ReasonAsync(copy, Text, owner.Sub));
        }
    }

    // ---- At the owner's rewrite (2.4, 2.6) ----

    [Fact]
    public async Task T47_09_AtTheRewrite_ATextTheFieldCheckRefuses_Is400WithItsSentence_AndNothingIsWritten()
    {
        await AddTermAsync(_host, FieldKinds.Description, FieldTermLists.Refuse, "fireworks");
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var subjects = new[] { OwnFiles, BotFiles(owner.BotId), ListingFiles(listing) };
        const string refusedText = Text + "\n- We also sell FIREWORKS.";
        foreach (var files in subjects)
        {
            using (var refused = await PutAsync(owner.Client, $"{files}/public", refusedText, 0))
                Assert.Equal(["Public knowledge cannot contain \"fireworks\"."], await StrategyTestSupport.FaultsOfAsync(refused));
            AssertNeverWritten(await ReadJsonAsync(owner.Client, $"{files}/public"));

            // A private file is its owner's alone, and passes no such check (KNO-3).
            await WriteOkAsync(owner.Client, $"{files}/private", refusedText);
            await WriteOkAsync(owner.Client, $"{files}/public", Text);
        }

        // A text that would put a listing on hold is refused, and the file stays as it was.
        var holds = await ReadAsync(_host, db => db.ListingHolds.CountAsync());
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold);
        foreach (var files in subjects)
        {
            using (var refused = await PutAsync(owner.Client, $"{files}/public", "Collection on weekdays.", 1))
                Assert.Equal([NotAccepted], await StrategyTestSupport.FaultsOfAsync(refused));
            var stored = await ReadJsonAsync(owner.Client, $"{files}/public");
            Assert.Equal((Text, 1u), (stored.GetProperty("body").GetString(), stored.GetProperty("version").GetUInt32()));
        }

        Assert.Equal(holds, await ReadAsync(_host, db => db.ListingHolds.CountAsync()));
    }

    [Fact]
    public async Task T47_09_AtTheRewrite_AnOutsideService_IsAskedForAPublicFileAlone_InTheShareOfTheOwnerWhoWrites()
    {
        var services = new FakeServices();
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = await RegisterAsync(_host, "owner");
        using var client = ClientOf(copy, owner);

        await WriteOkAsync(client, $"{OwnFiles}/private", Text);
        Assert.Empty(services.Sent);
        await WriteOkAsync(client, $"{OwnFiles}/public", Text);
        Assert.Equal([Text], Assert.Single(services.Sent).Texts.Values);
        Assert.Equal(
            [SpeedWindow.FieldCheckWhoSubject(owner.Sub)],
            await ReadAsync(_host, db => db.SpeedWindows.AsNoTracking().Where(w => w.Kind == SpeedWindow.FieldCheckWhoKind).Select(w => w.Subject).ToListAsync()));
    }

    /// <summary>
    /// T61's task document 2.4: no text goes out for a write that is refused anyway, so neither a loop
    /// of an assistant nor one of stale rewrites uses up the share its owner's listings need.
    /// </summary>
    [Fact]
    public async Task T47_09_AWriteThatIsRefusedAnyway_AsksNoOutsideService()
    {
        var services = new FakeServices();
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var id = await ParticipantIdAsync(_host, owner.Sub);
        using var client = ClientOf(copy, owner.Person);
        using var assistant = DoorwayKnowledgeSupport.AssistantOf(copy, owner);
        const string file = $"{OwnFiles}/public";

        // A rewrite from a version that is not the file's, before its first write and after it.
        using (var early = await PutAsync(client, file, Text, 1))
            await AssertChangedAsync(early, 0);
        Assert.Empty(services.Sent);
        await WriteOkAsync(client, file, Text);
        Assert.Single(services.Sent);
        foreach (var version in new[] { 0u, 2u })
        {
            using var stale = await PutAsync(client, file, "Collection on weekdays.", version);
            await AssertChangedAsync(stale, 1);
        }

        // An approval of what makes the file too long.
        await WriteOkAsync(client, $"{BotFiles(owner.BotId)}/public", new string('x', KnowledgeText.MaxLength));
        Assert.Equal(2, services.Sent.Count);
        var suggestion = await StoreAsync(_host, KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Bot, owner.BotId, Public, "No room.", owner.BotId, null, DateTimeOffset.UtcNow));
        using (var tooLong = await client.PostAsync($"{SuggestionOf(suggestion.Id)}/approve", null))
            Assert.Equal(System.Net.HttpStatusCode.Conflict, tooLong.StatusCode);

        // A suggestion for a file where fifty wait already.
        await StoreAsync(_host, [.. Enumerable.Range(0, 50).Select(i =>
            KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Participant, id, Public, $"Line {i}.", owner.BotId, null, DateTimeOffset.UtcNow))]);
        await DoorwayMoveSupport.AssertRefusedAsync(
            DoorwayKnowledgeSupport.SuggestAsync(assistant, KnowledgeSubjectKind.Participant, Public, "One more."),
            "suggestionsFull", "Too many suggestions already wait for your owner on this file.");
        Assert.Equal(2, services.Sent.Count);

        // One that can be stored is asked about, and only what was sent is in the owner's share.
        await DoorwayKnowledgeSupport.WaitsAsync(DoorwayKnowledgeSupport.SuggestAsync(assistant, KnowledgeSubjectKind.Bot, Public, "One more."));
        Assert.Equal(3, services.Sent.Count);
        Assert.Equal(3, await ReadAsync(_host, db => db.SpeedWindows.AsNoTracking()
            .Where(w => w.Kind == SpeedWindow.FieldCheckWhoKind && w.Subject == SpeedWindow.FieldCheckWhoSubject(owner.Sub)).Select(w => w.Count).SingleAsync()));
    }
}
