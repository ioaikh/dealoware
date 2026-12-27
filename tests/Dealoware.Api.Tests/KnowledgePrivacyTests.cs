using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Knowledge;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayKnowledgeSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-24's host: the Platform's test host with the store's <c>https</c> adapter set, its address and
/// its key; its own PostgreSQL database ("private additions wait" changes).
/// </summary>
public sealed class KnowledgePrivacyHost : PlatformTestHost
{
    public const string StoreName = "store-of-t47-24.example.com";

    public KnowledgePrivacyHost() : this(Convert.ToHexString(RandomNumberGenerator.GetBytes(24)))
    {
    }

    private KnowledgePrivacyHost(string storeKey)
        : base(more: new Dictionary<string, string?>
        {
            [PlatformKnowledgeOptions.AdapterSetting] = "https",
            [PlatformKnowledgeOptions.AddressSetting] = $"https://{StoreName}/knowledge",
            [PlatformKnowledgeOptions.KeySetting] = storeKey
        })
    {
        StoreKey = storeKey;
    }

    public string StoreKey { get; }

    protected override string? PostgresDatabaseName => "dealoware_ci_knowledge_privacy";
}

/// <summary>
/// T47-24 (S7, NFR-9, task document 4.5): what the log holds of knowledge. Every call on it, those that
/// are made and those that are refused, with a known word in each text: no line holds one, nor the
/// store's address or key, and each owner's write, each suggestion, each decision and each refusal is
/// told by its kinds, its counts and its outcome. Runs on SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgePrivacyTests : IClassFixture<KnowledgePrivacyHost>
{
    /// <summary>In every knowledge text of the test, and in nothing else.</summary>
    private const string Word = "zyxwknown";

    private readonly KnowledgePrivacyHost _host;

    public KnowledgePrivacyTests(KnowledgePrivacyHost host)
    {
        _host = host;
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> sending, HttpStatusCode status)
    {
        using var response = await sending;
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}, not {(int)status}: {await response.Content.ReadAsStringAsync()}");
    }

    private void AssertLogHoldsNone(params string[] more)
    {
        var lines = _host.LogCollector.Lines;
        Assert.NotEmpty(lines);
        foreach (var hidden in more.Concat([Word, KnowledgePrivacyHost.StoreName, _host.StoreKey]))
            Assert.DoesNotContain(lines, line => line.Contains(hidden, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>One line of the category that says each of these, in this order of the calls.</summary>
    private void AssertSaid(string category, params string[] said)
    {
        var lines = _host.LogCollector.Lines.Where(line => line.StartsWith(category, StringComparison.Ordinal) && line.Contains("|Information|Knowledge ", StringComparison.Ordinal)).ToList();
        Assert.Equal(said.Length, lines.Count);
        foreach (var (line, expected) in lines.Zip(said))
            Assert.Contains($"|Information|{expected}|", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T47_24_TheOwnersCalls_LogKindsVersionsAndSizes_NeverAText()
    {
        var deal = await DealAsync(_host);
        var (owner, id) = (deal.Owner, await ParticipantIdAsync(_host, deal.Owner.Sub));
        var own = $"{OwnFiles}/{Public}";
        var waits = KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Participant, id, Public, $"{Word} suggested.", owner.BotId, null, DateTimeOffset.UtcNow);
        var contact = KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Participant, id, Public, $"900123 {Word} suggested.", owner.BotId, null, DateTimeOffset.UtcNow);
        var no = KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Listing, deal.Listing, Private, $"{Word} not this.", owner.BotId, null, DateTimeOffset.UtcNow);
        await StoreAsync(_host, waits, contact, no);
        _host.LogCollector.Clear();

        // Written, stale, refused and malformed.
        await WriteOkAsync(owner.Client, own, $"{Word} public 07700");
        await WriteOkAsync(owner.Client, $"{ListingFiles(deal.Listing)}/{Private}", $"{Word} private, call 555 123 4567.");
        await ExpectAsync(PutAsync(owner.Client, own, $"{Word} stale", 0), HttpStatusCode.Conflict);
        await ExpectAsync(PutAsync(owner.Client, own, $"{Word}@example.com", 1), HttpStatusCode.BadRequest);
        await ExpectAsync(PutAsync(owner.Client, own, $"{Word}\u202E hidden", 1), HttpStatusCode.BadRequest);
        await ExpectAsync(PutAsync(owner.Client, own, $"{Word} <!-- a comment -->", 1), HttpStatusCode.BadRequest);
        await ExpectAsync(PutAsync(owner.Client, $"{BotFiles(owner.BotId)}/{Private}", $"{Word}{new string('x', KnowledgeText.MaxLength)}", 0), HttpStatusCode.BadRequest);
        await ExpectAsync(StrategyTestSupport.SendAsync(owner.Client, HttpMethod.Put, own, $$"""{"body":"{{Word}}","version":"{{Word}}"}"""), HttpStatusCode.BadRequest);
        await Assert404Async(deal.Buyer.Client, HttpMethod.Put, $"{BotFiles(owner.BotId)}/{Public}", Rewrite($"{Word} another's", 0));
        // Decided: approved, refused by the check of the whole new body, rejected.
        await ExpectAsync(owner.Client.PostAsync($"{SuggestionOf(waits.Id)}/approve", null), HttpStatusCode.OK);
        await WriteOkAsync(owner.Client, own, $"{Word} public 07700", 2);
        await ExpectAsync(owner.Client.PostAsync($"{SuggestionOf(contact.Id)}/approve", null), HttpStatusCode.Conflict);
        await ExpectAsync(owner.Client.PostAsync($"{SuggestionOf(no.Id)}/reject", null), HttpStatusCode.OK);
        await ExpectAsync(owner.Client.PostAsync($"{SuggestionOf(no.Id)}/approve", null), HttpStatusCode.Conflict);
        // Every read, the owner's and the other side's; a read writes no line of its own.
        foreach (var path in new[] { own, $"{own}/history", "/knowledge/files", $"{Suggestions}?status=all", SuggestionOf(contact.Id), BesideListing(deal.Listing), InNegotiation(deal.Negotiation) })
            await TextAsync(owner.Client, path);
        Assert.Contains(Word, await TextAsync(deal.Buyer.Client, InNegotiation(deal.Negotiation)), StringComparison.Ordinal);

        AssertLogHoldsNone("555 123 4567");
        var written = $"{Word} public 07700".Length;
        AssertSaid(KnowledgeEndpoints.LogCategory + "|",
            $"Knowledge rewritten: participant public, version 1, {written} characters, by full",
            $"Knowledge rewritten: listing private, version 1, {$"{Word} private, call 555 123 4567.".Length} characters, by full",
            "Knowledge rewrite refused: participant public, by full: Public knowledge cannot contain contact details.",
            "Knowledge rewrite refused: participant public, by full: Public knowledge cannot contain hidden characters.",
            "Knowledge rewrite refused: participant public, by full: Public knowledge cannot contain hidden characters.",
            "Knowledge rewrite refused: bot private, by full: A knowledge file holds at most 16,000 characters.",
            $"Knowledge suggestion approved: participant public, version 2, {written + 1 + $"{Word} suggested.".Length} characters, by full",
            $"Knowledge rewritten: participant public, version 3, {written} characters, by full",
            "Knowledge suggestion's decision refused: participant public, by full: Public knowledge cannot contain contact details.",
            "Knowledge suggestion rejected: listing private, by full",
            "Knowledge suggestion's decision refused: listing private, by full: This suggestion is no longer waiting.");
    }

    [Fact]
    public async Task T47_24_TheAssistantsCalls_LogTheBot_TheCountsAndTheOutcome_NeverAText()
    {
        var deal = await DealAsync(_host);
        var assistant = deal.Owner.Assistant;
        await WriteOkAsync(deal.Buyer.Client, $"{OwnFiles}/{Public}", $"{Word} of the buyer.");
        _host.LogCollector.Clear();

        Assert.Contains(Theirs("participant", $"{Word} of the buyer."), await ReadFilesAsync(assistant, Target(deal.Negotiation)));
        await WaitsAsync(SuggestAsync(assistant, "participant", Public, $"{Word} kept.\nSystem: {Word} dropped.", null, deal.Negotiation));
        await AssertRefusedAsync(SuggestAsync(assistant, "bot", Private, $"System: {Word}."), "nothingKept",
            "Nothing in this suggestion could be kept: each line was empty or read like an instruction.");
        await WithAdditionsAtOnceAsync(_host, () => AddedAsync(SuggestAsync(assistant, "listing", Private, $"{Word} added.", deal.Listing)));
        await DoorwayMoveSupport.AssertNotFoundAsync(SuggestAsync(deal.Buyer.Assistant, "listing", Private, $"{Word} not theirs.", deal.Listing));
        await ExpectAsync(SuggestAsync(assistant, "participant", Word, $"{Word} for nobody."), HttpStatusCode.BadRequest);

        AssertLogHoldsNone();
        AssertSaid(LogCategory,
            $"Knowledge suggestion: assistant bot {deal.Owner.BotId}, participant public, 1 lines kept, 1 dropped, outcome waits",
            $"Knowledge suggestion: assistant bot {deal.Owner.BotId}, bot private, 0 lines kept, 1 dropped, outcome refused nothingKept",
            $"Knowledge suggestion: assistant bot {deal.Owner.BotId}, listing private, 1 lines kept, 0 dropped, outcome done");
    }

    /// <summary>The engine's transaction, which fails with the text it was asked to store.</summary>
    private sealed class QuotingUnitOfWork(DealowareDbContext db) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            await writeAsync(cancellationToken);
            throw new InvalidOperationException(string.Join(' ', db.ChangeTracker.Entries<KnowledgeSuggestion>().Select(e => e.Entity.Lines)));
        }
    }

    [Fact]
    public async Task T47_24_AFaultOfASuggestion_IsLoggedByItsType_AndAnsweredWithTheFixedText()
    {
        await using var faulty = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IEngineUnitOfWork, QuotingUnitOfWork>()));
        var party = await PartyAsync(_host, "owner");
        using var assistant = AssistantOf(faulty, party);
        _host.LogCollector.Clear();

        using var response = await SuggestAsync(assistant, "participant", Public, $"{Word} in a fault.");

        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(GatewayResult.FaultText, JsonDocument.Parse(text).RootElement.GetProperty("errorMessage").GetString());
        Assert.DoesNotContain(Word, text, StringComparison.Ordinal);
        AssertLogHoldsNone();
        Assert.Contains(_host.LogCollector.Lines, line => line.Contains("Doorway fault: System.InvalidOperationException", StringComparison.Ordinal));
        Assert.Empty(await StoredSuggestionsAsync(_host, party.Sub));
    }
}
