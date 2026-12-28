using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-06 (E1.8, task document 2.2 to 2.5, 3.2): the check on a listing's create and edit, through
/// the real routes. A refused word and an end rule that refuses are each a 400 that names the field,
/// with nothing stored and no open offer cancelled; the form, the owner, the version and the status
/// are asked first, and an edit that changes nothing is not checked. T23-80 (the owner's decision of
/// 28 December 2026): a contact detail in any free-text field is stored and answered as written. T61-26:
/// the examples of the README and the Postman collection answer what they say. Runs on SQLite, and in
/// the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingFieldCheckTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    /// <summary>16 characters or fewer, so it fits every checked field.</summary>
    private const string Contact = "me@example.com";

    private readonly FieldCheckHost _host;

    public ListingFieldCheckTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    /// <summary>A listing with a text in every free-text field, the one at <paramref name="path"/> being <paramref name="text"/>.</summary>
    private static string Listing(string? path = null, string text = Contact)
    {
        string At(string field, string usual) => field == path ? text : usual;
        return JsonSerializer.Serialize(new
        {
            entities = new[]
            {
                new
                {
                    name = At("name", "Road bike"),
                    description = At("description", "A steel frame, 56 cm, serviced on 2026-05-14"),
                    properties = new[]
                    {
                        new { name = At("property.name", "color"), type = At("property.type", "string"), value = At("property.value", "green") }
                    },
                    facts = new[] { "Serviced in May", At("fact", "Two new tires") }
                }
            },
            intent = At("intent", "sell"),
            values = new[] { new { amount = 450.25m, currency = At("currency", "USD") } },
            locations = new[] { At("location", "near the river") },
            location = new { city = At("city", "Austin"), state = "TX", zip = "78701" }
        });
    }

    /// <summary>Every checked field with the name the answer gives it (the validator's), and its kind.</summary>
    public static TheoryData<string, string, string> Fields => new()
    {
        { "name", "Entities[0]: Name", FieldKinds.Subject },
        { "description", "Entities[0]: Description", FieldKinds.Description },
        { "property.name", "Entities[0].Properties[0]: Name", FieldKinds.Property },
        { "property.type", "Entities[0].Properties[0]: Type", FieldKinds.Property },
        { "property.value", "Entities[0].Properties[0]: Value", FieldKinds.Property },
        { "fact", "Entities[0].Facts[1]", FieldKinds.Description },
        { "intent", "Intent", FieldKinds.Intent },
        { "currency", "Values[0]: Currency", FieldKinds.Value },
        { "location", "Location[0]", FieldKinds.Location },
        { "city", "Location city", FieldKinds.Location },
    };

    private Task<int> ListingsOfAsync(string sub)
        => ReadAsync(_host, db => db.Artifacts.IgnoreQueryFilters().CountAsync(a => a.OwnerParticipantId == sub));

    private static string WordLine(string field, string word = "blue whale") => $"{field} cannot contain \"{word}\".";

    /// <summary>The create refused with these lines, and nothing stored.</summary>
    private async Task AssertCreateRefusedAsync(ListingParty owner, string json, params string[] lines)
    {
        using var response = await PostJsonAsync(owner.Client, "/artifacts", json);
        await AssertInvalidAsync(response, "errors", lines);
        Assert.Equal(0, await ListingsOfAsync(owner.Sub));
    }

    // ---- T23-80: contact details ----------------------------------------------------------------------

    public static TheoryData<string, string> FieldsWithContacts
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var row in Fields)
                foreach (var text in new[] { Contact, "202-555-0143", "www.example.org" })
                    data.Add((string)row[0], text);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FieldsWithContacts))]
    public async Task T23_80_AContactDetailInAnyFreeText_IsStoredAndAnsweredAsWritten_AtACreateAndAnEdit(string path, string text)
    {
        var owner = await RegisterAsync(_host, "owner");
        // A currency is stored in upper case, as built.
        var written = path == "currency" ? text.ToUpperInvariant() : text;

        var created = await CreateAsync(owner.Client, Listing(path, text));
        AssertHolds(created);
        var plain = await CreateIdAsync(owner.Client, Listing());
        AssertHolds(await EditOkAsync(owner.Client, plain, Listing(path, text), 0));
        foreach (var listing in new[] { created.GetProperty("id").GetGuid(), plain })
        {
            AssertHolds(await PlatformTestSupport.JsonOf(await owner.Client.GetAsync($"/artifacts/{listing}"), HttpStatusCode.OK));
            Assert.Empty(await HoldsAsync(_host, listing));
        }

        void AssertHolds(JsonElement answer)
        {
            Assert.Equal("Active", answer.GetProperty("status").GetString());
            Assert.Contains($"\"{written}\"", answer.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("call 202-555-0143 after six")]
    [InlineData("details at www.example.org/bike")]
    [InlineData("\uFF2D\uFF25\uFF20example.com")]
    [InlineData("call 202\u200B5550143")]
    public async Task T23_80_LinksPhoneNumbersAndHiddenLetters_AreStoredAsWritten(string text)
        => Assert.Equal(text, (await CreateAsync((await RegisterAsync(_host, "owner")).Client, Listing("description", text)))
            .GetProperty("entities")[0].GetProperty("description").GetString());

    /// <summary>A refused word beside a contact detail is refused as anywhere, and its sentence says nothing of the detail.</summary>
    [Fact]
    public async Task T23_80_ARefusedWordBesideAContactDetail_IsRefusedForTheWordAlone()
    {
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "blue whale");
        await AssertCreateRefusedAsync(
            await RegisterAsync(_host, "owner"), Listing("description", $"A blue whale, {Contact}"), WordLine("Entities[0]: Description"));
    }

    // ---- What a refusal leaves ------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task T61_06_ARefusedTextInAnyFreeText_StoresNothing_AndCancelsNoOffer(string path, string field, string kind)
    {
        await AddTermAsync(_host, kind, FieldTermLists.Refuse, "blue whale");
        var owner = await RegisterAsync(_host, "owner");
        await AssertCreateRefusedAsync(owner, Listing(path, "blue whale"), WordLine(field));

        // The same text in an edit: refused, the listing and its open offer as they were.
        var listing = await CreateIdAsync(owner.Client, Listing());
        var buyer = await RegisterAsync(_host, "buyer");
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 400m));
        var rows = await ContentRowIdsAsync(_host, listing);
        using (var edit = await EditAsync(owner.Client, listing, Listing(path, "blue whale"), Tag(0)))
            await AssertInvalidAsync(edit, "errors", WordLine(field));
        var stored = await ListingAsync(_host, listing);
        Assert.Equal((0u, ListingStatus.Active), (stored.Version, stored.Status));
        Assert.Equal(rows, await ContentRowIdsAsync(_host, listing));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, offer)).Status);
        Assert.Empty(await HoldsAsync(_host, listing));
    }

    /// <summary>Numbers that are no contact detail: an ISBN, a bar code, dates with times, sizes, a ZIP, a hyphenless ID.</summary>
    [Theory]
    [InlineData("ISBN 978-3-16-148410-0, first edition")]
    [InlineData("bar code 4006381333931, 1200 x 800 x 760 mm")]
    [InlineData("free from 2026-12-26 10:30 to 2026-12-31 18:00, ZIP 78701-1234")]
    [InlineData("serial A2345678901B, id 3f2504e04f8911d39a0c0305e82c3301")]
    [InlineData("heater 220-240 1500 W, asking $300-400. 2019 model")]
    [InlineData("tolerance +0.0005 -0.0005 in, seen at +37.7749295, -122.4194155")]
    public async Task T61_06_OrdinaryNumbers_Pass(string text)
        => Assert.Equal("Active", (await CreateAsync((await RegisterAsync(_host, "owner")).Client, Listing("description", text))).GetProperty("status").GetString());

    /// <summary>
    /// Texts the checking form reads in a shorter copy: with U+FFFE, which Unicode's normal forms do
    /// not take, and with 4,096 combining marks. A create and an edit store and answer them as sent;
    /// a refused word beside them is still found.
    /// </summary>
    [Theory]
    [InlineData("A lamp\uFFFE, 40 cm")]
    [InlineData(null)]
    public async Task T61_06_ATextTheCheckReadsInAShorterCopy_IsStoredAsSent(string? given)
    {
        var text = given ?? new string('\u0300', 2048) + new string('\u0316', 2048);
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "blue whale");
        var owner = await RegisterAsync(_host, "owner");
        static string? Description(JsonElement answer) => answer.GetProperty("entities")[0].GetProperty("description").GetString();

        var created = await CreateAsync(owner.Client, Listing("description", text));
        var listing = created.GetProperty("id").GetGuid();
        Assert.Equal(text, Description(created));
        Assert.Equal(text, Description(await EditOkAsync(owner.Client, listing, Listing("description", text).Replace("Road bike", "Gravel bike", StringComparison.Ordinal), 0)));
        Assert.Equal(text, await ReadAsync(_host, db => db.Artifacts.Where(a => a.Id == listing).Select(a => a.Entities.Single().Description).SingleAsync()));

        using var refused = await EditAsync(owner.Client, listing, Listing("description", text[..10] + " blue whale"), Tag(1));
        await AssertInvalidAsync(refused, "errors", WordLine("Entities[0]: Description"));
    }

    /// <summary>The refused fields in the listing's order, ten at most.</summary>
    [Fact]
    public async Task T61_06_EveryRefusedField_IsNamed_TenAtMost()
    {
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "blue whale");
        const string word = "blue whale";
        var json = JsonSerializer.Serialize(new
        {
            entities = new[] { new { name = word, description = word, facts = Enumerable.Range(0, 12).Select(i => $"{i} {word}") } },
            intent = "sell"
        });
        await AssertCreateRefusedAsync(
            await RegisterAsync(_host, "owner"),
            json,
            [WordLine("Entities[0]: Name"), WordLine("Entities[0]: Description"), .. Enumerable.Range(0, 8).Select(i => WordLine($"Entities[0].Facts[{i}]"))]);
    }

    // ---- The lists and the end rule --------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task T61_06_ARefusedWord_OfTheFieldsKind_IsRefused_TheWordNamed(string path, string field, string kind)
    {
        await AddTermAsync(_host, kind, FieldTermLists.Refuse, "blue whale");
        var owner = await RegisterAsync(_host, "owner");
        await AssertCreateRefusedAsync(owner, Listing(path, "a Blue-Whale"), WordLine(field));

        // As part of longer words it is nothing, and in a field of another kind it is not looked for.
        await CreateAsync(owner.Client, Listing(path, "blue whales"));
        await CreateAsync(owner.Client, Listing(kind == FieldKinds.Subject ? "description" : "name", "a blue whale"));
    }

    [Fact]
    public async Task T61_06_AnEndRuleThatRefuses_LetsOnlyAcceptedEntriesPass_AndSaysNoWord()
    {
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Refuse);
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Accept, "road bike");
        var owner = await RegisterAsync(_host, "owner");

        await AssertCreateRefusedAsync(owner, Listing("name", "Mountain bike"), "Entities[0]: Name was not accepted. Write it another way.");
        Assert.Equal("Active", (await CreateAsync(owner.Client, Listing("name", "ROAD  bike!"))).GetProperty("status").GetString());
    }

    /// <summary>A change of a list acts on the next write.</summary>
    [Fact]
    public async Task T61_06_AnEntry_ActsOnTheNextWrite()
    {
        var owner = await RegisterAsync(_host, "owner");
        await CreateAsync(owner.Client, Listing("name", "TEST lantern"));
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "lantern");
        using var refused = await PostJsonAsync(owner.Client, "/artifacts", Listing("name", "TEST lantern"));
        await AssertInvalidAsync(refused, "errors", "Entities[0]: Name cannot contain \"lantern\".");
    }

    // ---- The order of the checks ------------------------------------------------------------------------

    [Fact]
    public async Task T61_06_TheForm_TheListing_TheVersion_AndTheStatus_AreAskedFirst()
    {
        var owner = await RegisterAsync(_host, "owner");
        var stranger = await RegisterAsync(_host, "stranger");
        var listing = await CreateIdAsync(owner.Client, Listing());
        const string word = "blue whale";
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, word);

        // The form: the validator's faults only.
        using (var form = await PostJsonAsync(owner.Client, "/artifacts", Body(word, intent: string.Empty)))
        {
            var text = await form.Content.ReadAsStringAsync();
            Assert.True(form.StatusCode == HttpStatusCode.BadRequest, $"{(int)form.StatusCode} {text}");
            Assert.DoesNotContain(word, text, StringComparison.Ordinal);
        }

        using (var notTheirs = await EditAsync(stranger.Client, listing, Listing("name", word), Tag(0)))
            Assert.Equal(HttpStatusCode.NotFound, notTheirs.StatusCode);
        using (var stale = await EditAsync(owner.Client, listing, Listing("name", word), Tag(7)))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await SetStatusAsync(_host, listing, ListingStatus.Completed);
        using (var ended = await EditAsync(owner.Client, listing, Listing("name", word), Tag(0)))
            Assert.Equal(HttpStatusCode.Conflict, ended.StatusCode);
    }

    /// <summary>
    /// A listing stored before a rule is not read again until its owner edits it: sent as it is
    /// stored, it answers 200 with nothing changed; any change checks every field, the old ones too.
    /// </summary>
    [Fact]
    public async Task T61_06_AnEditThatChangesNothing_IsNotChecked_AnyOtherChecksEveryField()
    {
        var owner = await RegisterAsync(_host, "owner");
        var stored = Listing("description", "a blue whale");
        var listing = await CreateIdAsync(owner.Client, stored);
        await AddTermAsync(_host, FieldKinds.Description, FieldTermLists.Refuse, "blue whale");

        await EditOkAsync(owner.Client, listing, stored, 0);
        Assert.Equal(0u, (await ListingAsync(_host, listing)).Version);

        var renamed = stored.Replace("Road bike", "Gravel bike", StringComparison.Ordinal);
        using var edit = await EditAsync(owner.Client, listing, renamed, Tag(0));
        await AssertInvalidAsync(edit, "errors", WordLine("Entities[0]: Description"));
    }

    // ---- The README's and the Postman collection's examples ---------------------------------------------

    /// <summary>
    /// T61-26: every create of a listing in the Postman collection answers with the code its own test
    /// expects; and there is one with an email address and one with an ISBN, each stored as written.
    /// </summary>
    [Fact]
    public async Task T61_26_ThePostmanCreates_AnswerWhatTheirTestsExpect()
    {
        var owner = await RegisterAsync(_host, "owner");
        using var collection = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepoRoot(), "postman", "Dealoware-PoC-Negotiations.postman_collection.json")));
        var creates = Requests(collection.RootElement)
            .Where(r => r.GetProperty("request") is var request
                && request.GetProperty("method").GetString() == "POST"
                && request.GetProperty("url").GetProperty("raw").GetString() == "{{baseUrl}}/artifacts")
            .ToList();
        Assert.True(creates.Count >= 6, $"{creates.Count} creates");

        var contact = 0;
        var isbn = 0;
        foreach (var item in creates)
        {
            var name = item.GetProperty("name").GetString();
            var script = string.Join('\n', item.GetProperty("event").EnumerateArray()
                .Where(e => e.GetProperty("listen").GetString() == "test")
                .SelectMany(e => e.GetProperty("script").GetProperty("exec").EnumerateArray().Select(line => line.GetString())));
            var body = item.GetProperty("request").GetProperty("body").GetProperty("raw").GetString()!;
            var expected = int.Parse(Regex.Match(script, @"to\.have\.status\((\d{3})\)").Groups[1].Value, CultureInfo.InvariantCulture);

            using var response = await PostJsonAsync(owner.Client, "/artifacts", body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(expected == (int)response.StatusCode, $"{name}: {(int)response.StatusCode} {text}");
            using var answer = JsonDocument.Parse(text);
            Assert.Equal(201, expected);
            Assert.Equal("Active", answer.RootElement.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, answer.RootElement.GetProperty("hold").ValueKind);
            if (body.Contains("@example.com", StringComparison.Ordinal))
            {
                contact++;
                var description = answer.RootElement.GetProperty("entities")[0].GetProperty("description").GetString();
                Assert.Contains("@example.com", description, StringComparison.Ordinal);
                Assert.Contains($"jsonData.entities[0].description).to.eql('{description}')", script, StringComparison.Ordinal);
            }

            if (body.Contains("ISBN 978-", StringComparison.Ordinal))
                isbn++;
        }

        Assert.Equal((1, 1), (contact, isbn));
    }

    /// <summary>T61-26: the README's create answers as its comments say, and its table has the sentences the engine gives.</summary>
    [Fact]
    public async Task T61_26_TheReadmesCreate_AndItsSentences_AreTheEngines()
    {
        var readme = await File.ReadAllTextAsync(Path.Combine(RepoRoot(), "README.md"));
        var create = Section(readme, "#### Create Artifact");
        var body = Regex.Match(create, @"-d '(\{.*?\n  \})'", RegexOptions.Singleline);
        Assert.True(body.Success, create);

        var owner = await RegisterAsync(_host, "owner");
        var stored = await CreateAsync(owner.Client, body.Groups[1].Value);
        Assert.Equal("Active", stored.GetProperty("status").GetString());
        Assert.Equal("single", stored.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("hold").ValueKind);

        var checks = Section(readme, "#### Field Checks (T61)");
        Assert.DoesNotContain("cannot contain contact details", readme, StringComparison.Ordinal);
        await AddTermAsync(_host, FieldKinds.Subject, FieldTermLists.Refuse, "road bike");
        await RefusedAsAsync(Listing(), checks, word: "road bike");
        await ReadAsync(_host, db => db.FieldCheckTerms.ExecuteDeleteAsync());
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Refuse);
        await RefusedAsAsync(Listing(), checks, word: null);

        async Task RefusedAsAsync(string listing, string section, string? word)
        {
            using var response = await PostJsonAsync(owner.Client, "/artifacts", listing);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
            using var answer = JsonDocument.Parse(text);
            var line = Assert.Single(Lines(answer.RootElement));
            Assert.Contains($"`{(word is null ? line : line.Replace(word, "<word>", StringComparison.Ordinal))}`", section, StringComparison.Ordinal);
        }
    }

    /// <summary>The part of the README under a heading, up to the next heading of its level or above.</summary>
    private static string Section(string readme, string heading)
    {
        var text = readme.ReplaceLineEndings("\n");
        var from = text.IndexOf($"\n{heading}\n", StringComparison.Ordinal);
        Assert.True(from >= 0, heading);
        var next = Regex.Match(text[(from + heading.Length + 2)..], "^#{1,4} ", RegexOptions.Multiline);
        return next.Success ? text.Substring(from, heading.Length + 2 + next.Index) : text[from..];
    }

    /// <summary>The lines of a refusal, as the validator gives them.</summary>
    private static List<string> Lines(JsonElement answer)
        => answer.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(line => line.GetString()!).ToList();

    private static IEnumerable<JsonElement> Requests(JsonElement folder)
        => folder.GetProperty("item").EnumerateArray()
            .SelectMany(item => item.TryGetProperty("item", out _) ? Requests(item) : [item]);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find Dealoware.sln");
    }
}
