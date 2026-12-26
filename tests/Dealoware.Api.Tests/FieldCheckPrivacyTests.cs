using System.Net;
using System.Text.Json;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-16 (S7, task document 2.8): who learns of a check. A listing's <c>hold</c> is in its owner's
/// own answers and the operator's only: not in a search, not for the other side, not at the doorway,
/// the owner's own assistant included, and the stored reason code is the operator's alone. The two
/// field classes are denied to every other caller. No checked text, no entry and no stored setting's
/// value is in a log line. Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class FieldCheckPrivacyTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private readonly FieldCheckHost _host;

    public FieldCheckPrivacyTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    private static readonly string[] HoldWords = ["\"hold", "field-check", "not-listed", "not-sure", "Held"];

    private static async Task<string> TextAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {text}");
        return text;
    }

    private static void AssertNoHold(string text, string where)
        => Assert.All(HoldWords, w => Assert.False(text.Contains(w, StringComparison.Ordinal), $"{where} holds {w}: {text}"));

    [Fact]
    public async Task T61_16_TheHold_IsInTheOwnersAnswers_AndNoOtherReaderGetsIt()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var word = ListingSearchCalls.Word();
        var listing = await CreateIdAsync(owner.Client, Body(word));
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await HoldByEditAsync(_host, owner.Client, listing, name: word);

        // The owner: the hold, with the one reason every owner is told, never the stored code.
        foreach (var path in new[] { $"/artifacts/{listing}", "/artifacts" })
        {
            var own = await TextAsync(owner.Client.GetAsync(path));
            Assert.Contains("\"reason\":\"not-sure\"", own, StringComparison.Ordinal);
            Assert.DoesNotContain(FieldCheckReasons.NotListed, own, StringComparison.Ordinal);
        }

        // The other side and a stranger: the listing's own read is the owner's, a search does not find
        // it, and the negotiation, its history and its offers say nothing of it.
        Assert.Equal(string.Empty, await TextAsync(buyer.Client.GetAsync($"/artifacts/{listing}"), HttpStatusCode.NotFound));
        AssertNoHold(await TextAsync(buyer.Client.GetAsync($"/search/artifacts?q={word}")), "the search");
        foreach (var path in new[] { $"/negotiations/{negotiation}", $"/negotiations/{negotiation}/history", "/negotiations", "/offers" })
            AssertNoHold(await TextAsync(buyer.Client.GetAsync(path)), path);

        // The doorway: neither side's assistant reads it, on any of the five reads.
        foreach (var party in new[] { owner, buyer })
        {
            foreach (var (tool, parameters) in new (string, object?)[]
                     {
                         ("get_profile", null), ("get_negotiation", new { negotiationId = negotiation }),
                         ("get_strategy", new { negotiationId = negotiation }), ("list_artifacts", new { q = word }),
                         ("get_listing", new { artifactId = listing }),
                     })
            {
                using var response = await InvokeAsync(party.Assistant, tool, parameters);
                if (party == buyer && tool == "get_listing")
                {
                    await DoorwayTestSupport.AssertNotFoundAsync(response);
                    continue;
                }

                var text = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{tool}: {(int)response.StatusCode} {text}");
                // An assistant reads its owner's listing's status, as built (T22), and nothing of why.
                foreach (var hidden in HoldWords.Where(w => w != "Held"))
                    Assert.False(text.Contains(hidden, StringComparison.Ordinal), $"{tool} holds {hidden}: {text}");
            }
        }

        // The operator reads the code in the audit row of the release (T61-12).
        await ReleaseOkAsync(_host, listing);
        AssertNoHoldMember(await TextAsync(owner.Client.GetAsync($"/artifacts/{listing}")));
    }

    private static void AssertNoHoldMember(string text)
        => Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(text).RootElement.GetProperty("hold").ValueKind);

    /// <summary>
    /// The texts, the entries and the values of the settings of refused, held and accepted writes are
    /// in no log line; a setting that cannot be read is named by its key alone.
    /// </summary>
    [Fact]
    public async Task T61_16_NoText_NoEntry_AndNoValue_InTheLogs()
    {
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        const string entry = "zyxwentry", text = "zyxwtext", contact = "zyxwcontact@example.com", value = "zyxwvalue";
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, entry);
        await SetAsync(_host, FieldCheckSetting.ListingContactCheckKey, value);
        await SetAsync(_host, FieldCheckSetting.OfferTermsContactCheckKey, value);
        _host.LogCollector.Clear();

        // Refused by the list and by the rules.
        await TextAsync(PostJsonAsync(owner.Client, "/artifacts", Body($"{text} {entry}")), HttpStatusCode.BadRequest);
        await TextAsync(PostJsonAsync(owner.Client, "/artifacts", Body(contact)), HttpStatusCode.BadRequest);
        // Held, released, and accepted.
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        var listing = await CreateIdAsync(owner.Client, Body(text));
        await ReleaseOkAsync(_host, listing);
        await TextAsync(NegotiationStartHelper.StartAsync(buyer.Client, listing, entry), HttpStatusCode.BadRequest);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await TextAsync(PostJsonAsync(buyer.Client, $"/negotiations/{negotiation}/offers",
            JsonSerializer.Serialize(new { amount = 1m, currency = "USD", terms = contact })), HttpStatusCode.BadRequest);

        var lines = _host.LogCollector.Lines;
        Assert.NotEmpty(lines);
        foreach (var hidden in new[] { entry, text, contact, value })
            Assert.DoesNotContain(lines, l => l.Contains(hidden, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.Contains("|Warning|", StringComparison.Ordinal) && l.Contains(FieldCheckSetting.ListingContactCheckKey, StringComparison.Ordinal));
    }

    // ---- The two field classes ------------------------------------------------------------------------

    private const string Caller = "participant:caller";
    private const string Other = "participant:other";

    private static readonly FieldPolicy Policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    private static readonly FieldClass[] Classes = [FieldClass.FieldCheckSetup, FieldClass.ListingHold];

    private static readonly FieldResourceContext[] Contexts =
    [
        FieldResourceContext.ForSelfProfile(Caller),
        FieldResourceContext.ForSelfProfile(Other),
        FieldResourceContext.ForSelfProfile(string.Empty),
        FieldResourceContext.ForNegotiation(Caller, Other),
        FieldResourceContext.ForNegotiation(Other, Caller),
        FieldResourceContext.ForAcceptedNegotiation(Caller, Other),
        FieldResourceContext.ForAcceptedNegotiation(Other, Caller),
    ];

    [Fact]
    public void T61_16_TheTwoClasses_AreRegistered_TheOperatorsAlone_ButAnOwnerReadsItsListingsHold()
    {
        Assert.Equal(["FieldCheckSetup", "ListingHold"], Classes.Select(c => c.Name));
        Assert.All(Classes, c => Assert.True(Policy.IsRegistered(c), c.Name));

        var callers = new[]
        {
            FieldPrincipal.CoreOwner(TestCoreOwner.Email), FieldPrincipal.User(Caller), FieldPrincipal.User(Other),
            FieldPrincipal.Agent(Caller), FieldPrincipal.Agent(Other), FieldPrincipal.Platform("k1"), FieldPrincipal.Unauthenticated(),
        };
        foreach (var principal in callers)
            foreach (var context in Contexts)
                foreach (var fieldClass in Classes)
                    foreach (var action in Actions)
                    {
                        var expected = principal.Type == PrincipalType.CoreOwner
                            ? action != FieldAction.ShareOutbound
                            : principal.GetTypeForContext(context) == PrincipalType.User
                              && fieldClass == FieldClass.ListingHold
                              && action == FieldAction.Read;
                        Assert.True(
                            expected == Policy.Evaluate(principal, fieldClass, action, context),
                            $"{principal.GetTypeForContext(context)} {fieldClass.Name} {action}: expected {expected}");
                    }
    }
}
