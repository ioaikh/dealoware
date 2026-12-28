using System.Net;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Prohibited;
using Microsoft.AspNetCore.Mvc.Testing;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// The server's part of T23-63 for the editor, and T23-60's audit viewer (A5, task document 3.11):
/// screen S-E4 "Prohibited list": the categories with their words, the lines of the task document,
/// each row's edit token and controls, the dialogs; what it shows without the right to write; the
/// operator's text shown as text; the audit viewer's record type and link. The menu entry is
/// <c>AdminConsoleShellTests</c>', the way back after sign-in <c>AdminReturnPathTests</c>', and what
/// the browser adds <c>e2e/console/prohibited-list.spec.ts</c>'.
/// </summary>
[Collection("WebAppTests")]
public class AdminProhibitedListPageTests : IClassFixture<ProhibitedListHost>, IAsyncLifetime
{
    private const string PagePath = AdminSignedInPage.ProhibitedList;
    private const string ScriptText = "<script>alert(1)</script>";
    private const string ImageText = "\"><img src=x onerror=alert(1)>";

    private readonly ProhibitedListHost _host;

    public AdminProhibitedListPageTests(ProhibitedListHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ProhibitedListSupport.ResetListAsync(_host);

    public Task DisposeAsync() => ProhibitedListSupport.ResetListAsync(_host);

    [Fact]
    public async Task T23_63_ThePage_ShowsEveryCategoryWithItsWords_TheDocumentsLines_AndTheControls()
    {
        var session = await AdminSessionAsync(_host);

        var html = await PageAsync(PagePath, session);

        Assert.Contains("<title>Prohibited list · Dealoware admin</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains($"href=\"{PagePath}\" aria-current=\"page\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "<p id=\"pl-from-now-on\">A change counts for listings created or edited from now on, with their photos. Listings already published are not checked again.</p>",
            html, StringComparison.Ordinal);
        Assert.Equal(
            ["Stolen property", "Weapons", "Another person's identity documents", "Controlled substances", "Sexual, gory or hateful pictures", "Words without a category"],
            Regex.Matches(html, "<h2 id=\"pl-[^\"]+-heading\"[^>]*>([^<]+)</h2>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)));

        // The line on photos: the same beside two categories, one of its own beside the third, none elsewhere.
        Assert.Equal("Photos of these are always held for you.", PhotosLineOf(html, ProhibitedListStart.Weapons));
        Assert.Equal("Photos of these are always held for you.", PhotosLineOf(html, ProhibitedListStart.ControlledSubstances));
        Assert.NotNull(PhotosLineOf(html, ProhibitedListStart.SexualGoryOrHatefulPictures));
        Assert.Equal(3, Regex.Matches(html, "pl-photos").Count);

        // A word with its own outcome, one with its category's, and a category with none.
        Assert.Contains($"<td class=\"pl-text\">rifle</td><td class=\"pl-outcome\">Hold</td>", html, StringComparison.Ordinal);
        Assert.Contains($"<td class=\"pl-text\">pipe bomb</td><td class=\"pl-outcome\">Block <span class=\"sub\">from its category</span></td>", html, StringComparison.Ordinal);
        Assert.Contains($"<p id=\"{AdminProhibitedListPage.RowId(ProhibitedListStart.SexualGoryOrHatefulPictures)}-words\">No words.</p>", html, StringComparison.Ordinal);

        // Each row has its token and an Edit; each but the three the photo check uses has a Delete.
        var (_, etag) = await ProhibitedListSupport.EntryAsync(_host, session, ProhibitedListSupport.StartingId("rifle"));
        Assert.Contains($"data-id=\"{ProhibitedListSupport.StartingId("rifle"):D}\" data-etag=\"{WebUtility.HtmlEncode(etag)}\"", html, StringComparison.Ordinal);
        var rows = ProhibitedListStart.Rows.Count;
        Assert.Equal(
            (rows, rows, rows - 3),
            (Regex.Matches(html, " data-etag=").Count, Regex.Matches(html, "class=\"secondary pl-edit\"").Count, Regex.Matches(html, "class=\"secondary pl-delete\"").Count));
        foreach (var dialog in new[] { "pl-term-dialog", "pl-category-dialog", "pl-delete-dialog" })
            Assert.Contains($"<dialog id=\"{dialog}\"", html, StringComparison.Ordinal);
        // Every control waits for the script.
        Assert.Equal(rows + 1, Regex.Matches(html, "<div (id=\"pl-add\" )?class=\"[a-z -]*(record|row)-actions[a-z -]*\" hidden>").Count);
        Assert.Contains($"<script src=\"{AdminProhibitedListPage.ScriptPath}\"", html, StringComparison.Ordinal);
        Assert.Contains(LiveRegion("live live-reserved"), html, StringComparison.Ordinal);
    }

    /// <summary>The line beside the category for pictures says what is true of clear nudity under its outcome.</summary>
    [Fact]
    public async Task T23_60_ThePicturesCategory_SaysWhatHappensToClearNudity_UnderBlock_AndUnderHold()
    {
        var session = await AdminSessionAsync(_host);
        var pictures = ProhibitedListStart.SexualGoryOrHatefulPictures;
        const string always = "Gore, hate symbols and doubtful nudity are always held for you.";
        Assert.Equal("Clear nudity in a photo is refused. " + always, PhotosLineOf(await PageAsync(PagePath, session), pictures));

        using (var held = await ProhibitedListSupport.PatchAsync(_host, session, pictures, new { outcome = "hold" }, (await ProhibitedListSupport.EntryAsync(_host, session, pictures)).ETag))
            Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        var html = await PageAsync(PagePath, session);
        Assert.Equal("Clear nudity in a photo is held for you. " + always, PhotosLineOf(html, pictures));
        Assert.DoesNotContain("Clear nudity in a photo is refused", html, StringComparison.Ordinal);

        // Under another name the line stays: it goes with the category, not with its name.
        using (var renamed = await ProhibitedListSupport.PatchAsync(_host, session, pictures, new { text = "Pictures", outcome = "block" }, (await ProhibitedListSupport.EntryAsync(_host, session, pictures)).ETag))
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Clear nudity in a photo is refused. " + always, PhotosLineOf(await PageAsync(PagePath, session), pictures));
    }

    [Fact]
    public async Task T23_63_WithoutTheWrite_ThePageOnlyReads_AndWithoutTheList_ItShowsNone()
    {
        await using (var noWrite = ProhibitedListSupport.Without(_host, FieldAction.Write))
        {
            var html = await PageAsync(PagePath, await AdminSessionAsync(noWrite), noWrite);
            Assert.Contains("<td class=\"pl-text\">rifle</td>", html, StringComparison.Ordinal);
            foreach (var part in new[] { "data-etag=", "pl-actions", "<dialog id=\"pl-", "id=\"pl-add\"", AdminProhibitedListPage.ScriptPath })
                Assert.DoesNotContain(part, html, StringComparison.Ordinal);
            Assert.Contains(LiveRegion("live"), html, StringComparison.Ordinal);
        }

        await using (var noList = ProhibitedListSupport.Without(_host, FieldAction.List))
        {
            var html = await PageAsync(PagePath, await AdminSessionAsync(noList), noList);
            foreach (var part in new[] { "rifle", "id=\"pl-root\"", AdminProhibitedListPage.ScriptPath })
                Assert.DoesNotContain(part, html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task T23_63_AScriptOrAnImageTag_IsShownAsText_OnThePageAndInTheAuditViewer()
    {
        var session = await AdminSessionAsync(_host);
        var category = await ProhibitedListSupport.AddOkAsync(_host, session, ImageText, outcome: "hold", kind: "category");
        var word = await ProhibitedListSupport.AddOkAsync(_host, session, ScriptText, category);

        var html = await PageAsync(PagePath, session);
        Assert.Contains($"<td class=\"pl-text\">{WebUtility.HtmlEncode(ScriptText)}</td>", html, StringComparison.Ordinal);
        AssertOnlyText(html);
        foreach (var id in new[] { category, word })
        {
            var entry = Assert.Single(await ProhibitedListSupport.AuditAsync(_host, id));
            AssertOnlyText(await PageAsync($"/admin/audit/{entry.Id:D}", session));
        }
    }

    [Fact]
    public async Task T23_60_TheAuditViewer_OffersTheRecordType_AndLinksALiveRowToItsPlaceOnThePage()
    {
        var session = await AdminSessionAsync(_host);
        var id = await ProhibitedListSupport.AddOkAsync(_host, session, "invented thing", outcome: "hold");
        var link = $"<a class=\"id\" href=\"{PagePath}#{AdminProhibitedListPage.RowId(id)}\">{id:D}</a>";
        const string list = "/admin/audit?entityType=ProhibitedEntry&limit=200";

        var html = await PageAsync(list, session);
        Assert.Contains("<option value=\"ProhibitedEntry\" selected>ProhibitedEntry</option>", html, StringComparison.Ordinal);
        Assert.Contains(link, html, StringComparison.Ordinal);
        Assert.Contains($"<tr id=\"{AdminProhibitedListPage.RowId(id)}\"", await PageAsync(PagePath, session), StringComparison.Ordinal);

        await ProhibitedListSupport.DeleteOkAsync(_host, session, id);
        html = await PageAsync(list, session);
        Assert.DoesNotContain(link, html, StringComparison.Ordinal);
        Assert.Contains($"<span class=\"id\">{id:D}</span>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void T23_63_TheScript_KeepsToTheHouseRules()
    {
        var script = Script();
        foreach (var banned in new[]
                 {
                     "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "localStorage", "sessionStorage",
                     "indexedDB", "document.cookie", "mode:", "eval(", "new Function", "setInterval", "XMLHttpRequest",
                     ".submit()", "confirm(", "alert(", "prompt(", "beforeunload"
                 })
        {
            Assert.DoesNotContain(banned, script, StringComparison.Ordinal);
        }

        // One place sends: with the anti-forgery token, following no redirect.
        Assert.Single(Regex.Matches(script, @"fetch\("));
        Assert.Contains("\"X-CSRF-TOKEN\": csrfToken()", script, StringComparison.Ordinal);
        Assert.Contains("{ \"If-Match\": target.etag }", script, StringComparison.Ordinal);
        Assert.Contains("redirect: \"error\"", script, StringComparison.Ordinal);
        Assert.Contains("var SESSION_ENDED = \"" + AdminSignInPages.SessionEndedLocation + "\";", script, StringComparison.Ordinal);
        // The confirm token goes in its header only, never in an address.
        Assert.Contains("var TOKEN_HEADER = \"" + AdminDeleteEndpoints.ConfirmTokenHeader + "\";", script, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(script, @"pending\.token"));
        Assert.DoesNotMatch(@"[?&]\w*[Tt]oken=", script);

        // Every word it shows comes from the page, and the page sends none it does not show.
        var used = Regex.Matches(script, @"copy\.([A-Za-z]+)").Select(m => m.Groups[1].Value)
            .Concat(Regex.Match(script, "var NOTES = \\[([^\\]]+)\\]").Groups[1].Value.Split(',').Select(n => n.Trim(' ', '"')))
            .Concat(Regex.Matches(script, "\"((?:add|edit)(?:Term|Category))\"").Select(m => m.Groups[1].Value))
            .Distinct().Order();
        Assert.Equal(AdminProhibitedListPage.Copy().Keys.Order(), used);
    }

    // ---- harness ---------------------------------------------------------------------------------------

    /// <summary>The line on photos in a category's section; null when it has none.</summary>
    private static string? PhotosLineOf(string html, Guid category)
    {
        var start = html.IndexOf($"<section id=\"{AdminProhibitedListPage.RowId(category)}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "The page has no such category.");
        var section = html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
        var line = Regex.Match(section, "<p class=\"hint pl-photos\">([^<]+)</p>");
        return line.Success ? WebUtility.HtmlDecode(line.Groups[1].Value) : null;
    }

    private static void AssertOnlyText(string html)
    {
        foreach (var raw in new[] { ScriptText, ImageText })
            Assert.DoesNotContain(raw, html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Equal(Regex.Matches(html, "<script src=").Count, Regex.Matches(html, "<script").Count);
    }

    private static string LiveRegion(string classes)
        => $"<p id=\"{AdminSignedInPage.LiveRegionId}\" class=\"{classes}\" role=\"status\" aria-live=\"polite\"></p>";

    private async Task<string> PageAsync(string path, Guid session, WebApplicationFactory<Program>? host = null)
    {
        using var response = await AdminSendAsync(host ?? _host, HttpMethod.Get, path, session);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {path}");
        return await response.Content.ReadAsStringAsync();
    }

    private static string Script()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "src", "Dealoware.Api", AdminSignedInPage.AssetFolder, "console-prohibited-list.js"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
