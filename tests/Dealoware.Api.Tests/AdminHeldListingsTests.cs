using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.ProhibitedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-50, T23-54 for the release, and T23-61 through the console (A2, A5, task document 3.10, 3.11):
/// the nav's Held listings, which lists the open holds of every source; a listing's page with every
/// finding, the word marked, how many were left out, and "Nothing matches any more"; the release's
/// audit row with the entries' IDs and no word; and the page's Remove listing. Runs on both databases;
/// in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class AdminHeldListingsTests : IClassFixture<ProhibitedListHost>, IAsyncLifetime
{
    private readonly ProhibitedListHost _host;

    public AdminHeldListingsTests(ProhibitedListHost host)
    {
        _host = host;
    }

    public async Task InitializeAsync()
    {
        await FieldCheckTestSupport.ResetAsync(_host);
        await ProhibitedTestSupport.ResetAsync(_host);
    }

    public Task DisposeAsync() => InitializeAsync();

    private static string Listing(string name, string description, string location = "near the river")
        => JsonSerializer.Serialize(new { entities = new[] { new { name, description } }, intent = "sell", locations = new[] { location } });

    private async Task<string> PageAsync(string path, Guid session, WebApplicationFactory<Program>? host = null)
    {
        using var response = await AdminSendAsync(host ?? _host, HttpMethod.Get, path, session);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {path}");
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>What the page's row "Hold" says, decoded; its markup when <paramref name="raw"/>.</summary>
    private static string HoldRow(string html, bool raw = false)
    {
        var row = Regex.Match(html, "<dt>Hold</dt><dd>(.*?)</dd>", RegexOptions.Singleline).Groups[1].Value;
        return raw ? row : WebUtility.HtmlDecode(row);
    }

    private Task<List<AdminAuditEntry>> AuditAsync(Guid listing)
        => ReadAsync(_host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == listing).ToListAsync());

    // ---- The nav and the findings --------------------------------------------------------------------------------

    [Fact]
    public async Task T23_50_HeldListings_ListsTheHoldsOfEverySource_AndTheListingsPageShowsTheirWords()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var tag = "TESTheld" + Guid.NewGuid().ToString("N")[..12];
        var untouched = await CreateIdAsync(owner.Client, Listing(tag + " a", "zyxwone & zyxwtwo"));

        // T23-61: a word added in the console counts for the next create; a published listing stays.
        var entry = Guid.Empty;
        foreach (var word in new[] { "zyxwone & zyxwtwo", "zyxwthree" })
        {
            using var added = await AdminSendAsync(
                _host, HttpMethod.Post, AdminProhibitedListEndpoints.BasePath, session, JsonSerializer.Serialize(new { kind = "term", text = word, outcome = "hold" }));
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
            entry = entry == Guid.Empty ? JsonDocument.Parse(await added.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid() : entry;
        }

        Assert.Equal(("Active", false), StateOf(await ReadListingAsync(owner.Client, untouched)));
        var byWord = await CreateIdAsync(owner.Client, Listing(tag + " b", "zyxwone & zyxwtwo"));
        await SetChainAsync(_host, FieldKinds.Location, FieldCheckEndRules.Hold);
        var byField = await CreateIdAsync(owner.Client, Listing(tag + " c", "A steel frame"));
        var byBoth = await CreateIdAsync(owner.Client, Listing(tag + " zyxwthree", "zyxwone & zyxwtwo"));
        // A paused listing with an open hold belongs to the queue too.
        await SetStatusAsync(_host, byField, ListingStatus.Paused);

        var list = await PageAsync($"{AdminSignedInPage.HeldListings}&q={tag}", session);
        Assert.Contains("<li><a href=\"/admin/artifacts?onHold=true\" aria-current=\"page\">Held listings</a></li>", list, StringComparison.Ordinal);
        foreach (var held in new[] { byWord, byField, byBoth })
            Assert.Contains($"/admin/artifacts/{held:D}", list, StringComparison.Ordinal);
        Assert.DoesNotContain($"/admin/artifacts/{untouched:D}", list, StringComparison.Ordinal);
        // Without the filter it is the nav's Artifacts, and so is a listing's page.
        foreach (var path in new[] { $"/admin/artifacts?q={tag}", $"/admin/artifacts/{byWord:D}" })
            Assert.Contains("<li><a href=\"/admin/artifacts\" aria-current=\"page\">Artifacts</a></li>", await PageAsync(path, session), StringComparison.Ordinal);

        Assert.StartsWith(
            "<span id=\"hold-why\">Prohibited list, Description and facts: “<mark>zyxwone & zyxwtwo</mark>”</span> <span class=\"sub\">since <time ",
            HoldRow(await PageAsync($"/admin/artifacts/{byWord:D}", session)), StringComparison.Ordinal);
        Assert.Contains("<mark>zyxwone &amp; zyxwtwo</mark>", HoldRow(await PageAsync($"/admin/artifacts/{byWord:D}", session), raw: true), StringComparison.Ordinal);
        Assert.StartsWith(
            "<span id=\"hold-why\">Field check, Location: the text is on no list</span> <span class=\"sub\">since <time ",
            HoldRow(await PageAsync($"/admin/artifacts/{byField:D}", session)), StringComparison.Ordinal);
        Assert.StartsWith(
            "<ul id=\"hold-why\" class=\"hold-findings\">"
            + "<li>Prohibited list, Name: “<mark>zyxwthree</mark>”</li>"
            + "<li>Prohibited list, Description and facts: “<mark>zyxwone & zyxwtwo</mark>”</li>"
            + "<li>Field check, Location: the text is on no list</li></ul><span class=\"sub\">since <time ",
            HoldRow(await PageAsync($"/admin/artifacts/{byBoth:D}", session)), StringComparison.Ordinal);

        // The console's read has the same, with the list's rows.
        using var response = await AdminSendAsync(_host, HttpMethod.Get, $"/admin/api/artifacts/{byWord}", session);
        var hold = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("hold");
        var finding = Assert.Single(hold.GetProperty("findings").EnumerateArray().ToList());
        Assert.Equal(["source", "field", "reason", "word", "entryId"], finding.EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            (ListingHold.SourceProhibitedList, FieldKinds.Description, ListingDoubt.ListedWord, "zyxwone & zyxwtwo", entry, 0),
            (finding.GetProperty("source").GetString(), finding.GetProperty("field").GetString(), finding.GetProperty("reason").GetString(),
                finding.GetProperty("word").GetString(), finding.GetProperty("entryId").GetGuid(), hold.GetProperty("findingsLeftOut").GetInt32()));
    }

    [Fact]
    public async Task T23_50_WhenAnEditTookTheLastFindingAway_ThePageSaysSo_AndTheListingIsReleasedAllTheSame()
    {
        await AddWordAsync(_host, "zyxwone");
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing("Road bike", "zyxwone"));
        await EditOkAsync(owner.Client, listing, Listing("Road bike", "A steel frame"), (await ListingAsync(_host, listing)).Version);

        var html = await PageAsync($"/admin/artifacts/{listing:D}", session);
        Assert.StartsWith(
            "<span id=\"hold-why\">Nothing matches any more. It stays on hold until you release it.</span> <span class=\"sub\">since <time ",
            HoldRow(html), StringComparison.Ordinal);
        Assert.Contains("id=\"release-button\"", html, StringComparison.Ordinal);

        await ReleaseOkAsync(_host, listing);
        Assert.Equal(("Active", false), StateOf(await ReadListingAsync(owner.Client, listing)));
        var before = JsonDocument.Parse(Assert.Single(await AuditAsync(listing)).BeforeSnapshot!).RootElement.GetProperty("ListingHold");
        Assert.Equal((0, 0), (before.GetProperty("findings").GetArrayLength(), before.GetProperty("leftOut").GetInt32()));
    }

    // ---- T23-54: the release's audit row ----------------------------------------------------------------------------

    /// <summary>The most a hold keeps: fifty words, one more finding, and the number left out; each by its ID, and no word.</summary>
    [Fact]
    public async Task T23_54_TheReleasesAuditRow_NamesEveryFinding_ByTheEntrysId_AndHoldsNoWord()
    {
        var ids = new List<Guid>();
        foreach (var i in Enumerable.Range(0, 55))
            ids.Add((await AddWordAsync(_host, $"zyxw{i}")).Id);
        await SetChainAsync(_host, FieldKinds.Location, FieldCheckEndRules.Hold);
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing("Road bike", string.Join(' ', Enumerable.Range(0, 55).Select(i => $"zyxw{i}"))));

        var row = HoldRow(await PageAsync($"/admin/artifacts/{listing:D}", session));
        Assert.Equal(51, Regex.Matches(row, "<li>").Count);
        Assert.Contains("</ul><span id=\"hold-left-out\">5 more listed words</span> <span class=\"sub\">since <time ", row, StringComparison.Ordinal);

        await ReleaseOkAsync(_host, listing);
        var audit = Assert.Single(await AuditAsync(listing));
        var before = JsonDocument.Parse(audit.BeforeSnapshot!).RootElement.GetProperty("ListingHold");
        Assert.Equal(
            ids.Take(50).Select(id => $"description:{id:D}").Append("location:not-listed"),
            before.GetProperty("findings").EnumerateArray().Select(f => f.GetString()!));
        Assert.Equal(5, before.GetProperty("leftOut").GetInt32());
        Assert.DoesNotContain("zyxw", audit.BeforeSnapshot + audit.AfterSnapshot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Road bike", audit.BeforeSnapshot + audit.AfterSnapshot, StringComparison.Ordinal);
        // The audit page shows the row as it shows any other.
        Assert.Contains("location:not-listed", WebUtility.HtmlDecode(await PageAsync($"/admin/audit/{audit.Id}", session)), StringComparison.Ordinal);
    }

    [Fact]
    public void T23_50_TheWordsOfAFinding()
    {
        Assert.Equal("Prohibited list, Location: “rifle”", AdminConsoleCopy.HoldWhy(ListingHold.SourceProhibitedList, FieldKinds.Location, ListingDoubt.ListedWord, "rifle"));
        // A hold of the release before, renewed there: its columns know no word.
        Assert.Equal("Prohibited list, Location: a listed word", AdminConsoleCopy.HoldWhy(ListingHold.SourceProhibitedList, FieldKinds.Location, ListingDoubt.ListedWord));
        Assert.Equal(("1 more listed word", "1,200 more listed words"), (AdminConsoleCopy.HoldLeftOut(1), AdminConsoleCopy.HoldLeftOut(1200)));
    }

    // ---- T23-52: Remove listing on the listing's page ------------------------------------------------------------------

    [Fact]
    public async Task T23_52_AListingsPage_OffersRemoveListing_OnHoldOrNot_ButNotOnceRemoved_NorWithoutTheRight()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client, Listing("Road \"bike\"", "A rifle"));
        var path = $"/admin/artifacts/{listing:D}?onHold=true";

        var html = await PageAsync(path, session);
        Assert.Contains("id=\"release-button\"", html, StringComparison.Ordinal);
        var root = Regex.Match(html, "<span id=\"reports-root\"[^>]*>").Value;
        Assert.Contains(" data-api=\"/admin/api/artifacts\" data-return=\"/admin/artifacts?onHold=true\"", root, StringComparison.Ordinal);
        Assert.Equal(AdminReportsPage.Copy(), JsonSerializer.Deserialize<Dictionary<string, string>>(WebUtility.HtmlDecode(Regex.Match(root, " data-copy=\"([^\"]*)\"").Groups[1].Value)));
        Assert.Contains(
            $"<span class=\"report-listing\" data-id=\"{listing:D}\" data-etag=\"{WebUtility.HtmlEncode(await AdminETagAsync(_host, session, listing))}\" data-kind=\"listing\" data-name=\"Listing: Road &quot;bike&quot;\">"
            + "<span class=\"report-actions\" hidden><button type=\"button\" class=\"secondary report-remove\">Remove listing</button></span></span></span>",
            html, StringComparison.Ordinal);
        Assert.Contains("<h2 id=\"report-remove-title\">Remove this listing?</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"report-remove-hint\" class=\"hint\">The listing's owner will read this.</p>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("<textarea id=\"report-remove-reason\" rows=\"4\" maxlength=\"500\"", html, StringComparison.Ordinal);
        Assert.Contains($"<script src=\"{AdminReportsPage.ScriptPath}\"", html, StringComparison.Ordinal);
        // The queue's other two actions are the report's alone.
        foreach (var other in new[] { "report-dismiss", "report-suspend" })
            Assert.DoesNotContain(other, html, StringComparison.Ordinal);

        await ReleaseOkAsync(_host, listing);
        Assert.Contains("report-remove", await PageAsync(path, session), StringComparison.Ordinal);

        foreach (var field in AdminListingRemovalEndpoints.Writes)
        {
            await using var denied = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IFieldPolicy>();
                services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), FieldAction.Write, field));
            }));
            AssertNoRemoval(await PageAsync(path, session, denied));
        }

        await SetRemovedAsync(_host, listing);
        AssertNoRemoval(await PageAsync(path + "&includeDeleted=true", session));
        // The other records' pages have none.
        AssertNoRemoval(await PageAsync("/admin/artifacts", session));
    }

    private static void AssertNoRemoval(string html)
    {
        foreach (var part in new[] { "reports-root", "report-remove", AdminReportsPage.ScriptPath })
            Assert.DoesNotContain(part, html, StringComparison.Ordinal);
    }
}
