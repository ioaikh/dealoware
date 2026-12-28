using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-34 (A3, A4, task document section 4): the Reports page (S-F1, <see cref="AdminReportsPage"/>) as
/// the server writes it, in each of its states: what a report shows, which buttons it offers and with
/// which edit token, the filter, the pages, one report; the notes at the reason boxes; every value as
/// text; and what the audit pages say about a report. What the page does in a browser is in
/// e2e/console/reports.spec.ts. Its routes without a session, a token or the right origin are in the
/// table of AdminRouteDenialTests.
/// </summary>
[Collection("WebAppTests")]
public sealed class AdminReportsPageTests
{
    private const string PagePath = "/admin/reports";
    private const string SuspensionNote =
        "The person will read this. Do not say who reported it, and do not write names, emails or phone numbers.";

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    private static async Task<(HttpStatusCode Status, string Html)> PageAsync(WebApplicationFactory<Program> host, Guid session, string path = PagePath)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, path, session);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> OkPageAsync(WebApplicationFactory<Program> host, Guid session, string path = PagePath)
    {
        var (status, html) = await PageAsync(host, session, path);
        Assert.Equal(HttpStatusCode.OK, status);
        return html;
    }

    private static Task<Guid> IdOfAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());

    /// <summary>The reports on the page, in order.</summary>
    private static Guid[] Reports(string html)
        => Regex.Matches(html, "<section id=\"report-([0-9a-f-]{36})\"").Select(m => Guid.Parse(m.Groups[1].Value)).ToArray();

    /// <summary>One report's own part of the page.</summary>
    private static string Section(string html, Guid id)
        => Assert.Single(Regex.Matches(html, $"<section id=\"report-{id:D}\".*?</section>", RegexOptions.Singleline)).Value;

    /// <summary>What a record shows, by term: the value's markup.</summary>
    private static Dictionary<string, string> Details(string section)
        => Regex.Matches(section, "<div class=\"detail\"><dt>(.*?)</dt><dd>(.*?)</dd></div>", RegexOptions.Singleline)
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    /// <summary>The buttons a report offers, by class, in order.</summary>
    private static string[] Buttons(string section)
        => Regex.Matches(section, "<button type=\"button\" class=\"secondary (report-[a-z]+)\"").Select(m => m.Groups[1].Value).ToArray();

    private static string Attribute(string section, string name)
        => WebUtility.HtmlDecode(Regex.Match(section, $" {Regex.Escape(name)}=\"([^\"]*)\"").Groups[1].Value);

    private static string[] Scripts(string html)
        => Regex.Matches(html, "<script src=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();

    private static string[] Ticked(string html)
        => Regex.Matches(html, "name=\"status\" value=\"([a-z]+)\" checked").Select(m => m.Groups[1].Value).ToArray();

    private static string Canonical(string html) => WebUtility.HtmlDecode(Regex.Match(html, "data-canonical=\"([^\"]*)\"").Groups[1].Value);

    private static Report Decided(Report report, string outcome)
    {
        Assert.True(report.Decide(outcome, Start.AddHours(1)));
        return report;
    }

    /// <summary>A report of a listing that is not there: enough for the queue's order, its filter and its pages.</summary>
    private static Report Stored(int minute)
        => Report.OfListing("participant:reporter", Guid.NewGuid(), "participant:owner", $"Stored {minute}", Start.AddMinutes(minute));

    // ---- The page itself ----------------------------------------------------------------------------

    [Fact]
    public async Task T24_34_TheEmptyQueue_IsTheSharedShell_InTheMenuAfterOffers_WithItsFilterItsDialogsAndItsScripts()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);

        var html = await OkPageAsync(host, session);

        Assert.Contains("<title>Reports · Dealoware admin</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("<h1 id=\"page-heading\">Reports</h1>", html, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(html, "<h1[ >]"));
        var links = Regex.Matches(html, "<li><a href=\"([^\"]+)\"( aria-current=\"page\")?>([^<]+)</a></li>");
        // T23e's Held listings follow it in the nav.
        Assert.Equal(["Offers", "Reports", "Held listings"], links.Select(m => m.Groups[3].Value).Skip(4).Take(3));
        Assert.Equal(PagePath, Assert.Single(links, m => m.Groups[2].Success).Groups[1].Value);

        Assert.Contains("<p id=\"list-empty\" class=\"report-state\">No open reports.</p>", html, StringComparison.Ordinal);
        Assert.Contains("data-announce=\"0 results\"", html, StringComparison.Ordinal);
        Assert.Empty(Reports(html));
        Assert.DoesNotContain("id=\"pager\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"clear-filters\"", html, StringComparison.Ordinal);

        // The filter: the queue's four states, the open ones ticked, and the page size. A GET form with no token in it.
        var form = Regex.Match(html, "<form id=\"list-form\".*?</form>", RegexOptions.Singleline).Value;
        Assert.StartsWith("<form id=\"list-form\" class=\"list-form\" method=\"get\" action=\"/admin/reports\" data-canonical=\"/admin/reports\">", form, StringComparison.Ordinal);
        Assert.Equal(
            ["open:Open", "dismissed:Dismissed", "removed:Listing removed", "suspended:Participant suspended"],
            Regex.Matches(form, "<input type=\"checkbox\" id=\"status-([a-z]+)\" name=\"status\" value=\"\\1\"(?: checked)? data-auto><label for=\"status-\\1\">([^<]+)</label>")
                .Select(m => $"{m.Groups[1].Value}:{m.Groups[2].Value}"));
        Assert.Equal(AdminReportEndpoints.Statuses, Regex.Matches(form, "name=\"status\" value=\"([a-z]+)\"").Select(m => m.Groups[1].Value));
        Assert.Equal(["open"], Ticked(html));
        Assert.Contains("<option value=\"50\" selected>50</option><option value=\"100\">100</option><option value=\"200\">200</option>", form, StringComparison.Ordinal);
        Assert.DoesNotContain("csrf", form, StringComparison.OrdinalIgnoreCase);

        // The three dialogs, each named and described; two ask for a reason.
        foreach (var (key, title, confirm) in new[]
                 {
                     ("dismiss", "Dismiss this report?", "Dismiss report"),
                     ("remove", "Remove this listing?", "Remove listing"),
                     ("suspend", "Suspend this participant?", "Suspend participant")
                 })
        {
            Assert.Contains(
                $"<dialog id=\"report-{key}-dialog\" class=\"edit-dialog delete-dialog\" aria-modal=\"true\" aria-labelledby=\"report-{key}-title\" aria-describedby=\"report-{key}-about report-{key}-body\">",
                html, StringComparison.Ordinal);
            Assert.Contains($"<h2 id=\"report-{key}-title\">{title}</h2>", html, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(html, $" id=\"report-{key}-body\""));
            Assert.Matches($"<button type=\"button\" id=\"report-{key}-confirm\"[^>]*>{confirm}</button>", html);
            Assert.Contains($"<p id=\"report-{key}-alert\" class=\"edit-dialog-alert\" role=\"alert\"></p>", html, StringComparison.Ordinal);
        }

        Assert.Equal(3, Regex.Matches(html, "<dialog ").Count);
        Assert.Equal(2, Regex.Matches(html, "<textarea ").Count);

        // The shell's scripts, the page's own, then the one that moves the filter and the pages; nothing inline; one live region.
        Assert.Equal(
            ["/admin/auth/admin-request.js", "/admin/assets/console.js", "/admin/assets/session-timer.js", "/admin/auth/admin-dom.js", "/admin/assets/console-reports.js", "/admin/assets/console-audit.js"],
            Scripts(html));
        Assert.Equal(Regex.Matches(html, "<script src=").Count, Regex.Matches(html, "<script").Count);
        Assert.Contains("<p id=\"console-status\" class=\"live live-reserved\" role=\"status\" aria-live=\"polite\"></p>", html, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(html, "aria-live="));
        foreach (var banned in new[] { "<style", " style=", " onclick=", " onsubmit=", " onload=", "javascript:" })
            Assert.DoesNotContain(banned, html, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(AdminReportEndpoints.BasePath, Attribute(Regex.Match(html, "<div id=\"reports-root\"[^>]*>").Value, "data-api"));
    }

    /// <summary>
    /// The person who is suspended reads the reason, so each box where one is written says so: the edit
    /// page's, and the queue's for a suspension and for a removal; a reinstatement's, which only the
    /// audit log keeps, says that.
    /// </summary>
    [Fact]
    public async Task T24_34_EachOfTheFourReasonBoxes_HasItsNote_BesideIt()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var party = await PlatformPartyAsync(host);
        var id = await IdOfAsync(host, party.Sub);

        static void AssertBox(string html, string box, string label, string note, string error, int longest)
        {
            var hint = Regex.Match(html, $"<label for=\"{box}\">([^<]*)</label><p id=\"([a-z-]+)\" class=\"hint\">([^<]*)</p><textarea id=\"{box}\"([^>]*)></textarea><p id=\"([a-z-]+)\" class=\"field-error\"></p>");
            Assert.True(hint.Success, box);
            Assert.Equal((label, note, error), (hint.Groups[1].Value, hint.Groups[3].Value, hint.Groups[5].Value));
            Assert.Contains($" aria-describedby=\"{hint.Groups[2].Value} {error}\"", hint.Groups[4].Value, StringComparison.Ordinal);
            Assert.Contains($" maxlength=\"{longest}\"", hint.Groups[4].Value, StringComparison.Ordinal);
            Assert.Contains(" aria-required=\"true\"", hint.Groups[4].Value, StringComparison.Ordinal);
        }

        var queue = await OkPageAsync(host, session);
        AssertBox(queue, "report-suspend-reason", "Reason for the suspension (required)", SuspensionNote, "report-suspend-error", 500);
        AssertBox(queue, "report-remove-reason", "Reason for the removal (required)", SuspensionNote, "report-remove-error", 500);
        AssertBox(await OkPageAsync(host, session, $"/admin/participants/{id:D}"), "edit-reason", "Reason for the suspension (required)", SuspensionNote, "edit-reason-error", 500);
        await SuspendAsync(host, party.Sub);
        AssertBox(
            await OkPageAsync(host, session, $"/admin/participants/{id:D}"), "edit-reason", "Reason for the reinstatement (required)",
            "Kept in the audit log for good. Do not write names, emails or phone numbers.", "edit-reason-error", 500);
    }

    // ---- What a report shows, and what it offers --------------------------------------------------------

    [Fact]
    public async Task T24_34_AReportOfAListing_AndOneOfAPerson_ShowEachValueAsText_WithItsLinks_ItsButtonsAndTheReadsOwnToken()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await PlatformPartyAsync(host);
        var reporter = await PlatformPartyAsync(host);
        const string hostile = "<script>alert(1)</script> \"bike\" & 'more'";
        const string why = "First line\n<img src=x onerror=alert(1)>";
        var listing = await CreateIdAsync(owner.Client, ListingTestHarness.Body(hostile));
        var ofListing = await MadeAsync(ReportListingAsync(reporter.Client, listing, why));
        var ofPerson = await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub, "The person"));
        var (ownerId, reporterId) = (await IdOfAsync(host, owner.Sub), await IdOfAsync(host, reporter.Sub));
        string Person(Guid id, string sub) => $"<a href=\"/admin/participants/{id:D}\">Seller</a> <span class=\"badge badge-active\">Active</span> <span class=\"id\">{sub}</span>";
        var encoded = AdminSignedOutPage.Encode(hostile);

        var html = await OkPageAsync(host, session);
        Assert.Equal([ofListing, ofPerson], Reports(html));
        Assert.Contains("data-announce=\"2 results\"", html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"list-range\" class=\"range\">Showing 1–2 of 2</p>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);

        var section = Section(html, ofListing);
        Assert.Contains($"<h2 id=\"report-{ofListing:D}-heading\">Listing: {encoded}</h2><p class=\"badges\"><span class=\"badge\">Open</span></p>", section, StringComparison.Ordinal);
        Assert.Contains($" aria-labelledby=\"report-{ofListing:D}-heading\"", section, StringComparison.Ordinal);
        var details = Details(section);
        Assert.Equal(
            ["What the report says", "Reported", "Listing", "Owner", "Reported by", "Open reports about this listing"],
            details.Keys);
        Assert.Equal($"<span class=\"free-text\">{AdminSignedOutPage.Encode(why)}</span>", details["What the report says"]);
        Assert.StartsWith("<time class=\"ts\" datetime=", details["Reported"], StringComparison.Ordinal);
        Assert.Equal($"<a href=\"/admin/artifacts/{listing:D}\">{encoded}</a> <span class=\"badge badge-active\">Active</span>", details["Listing"]);
        Assert.Equal(Person(ownerId, owner.Sub), details["Owner"]);
        Assert.Equal(Person(reporterId, reporter.Sub), details["Reported by"]);
        Assert.Equal("1", details["Open reports about this listing"]);
        // Hidden until the script shows them, each named with what it is about.
        Assert.Contains("<div class=\"record-actions report-actions\" hidden>", section, StringComparison.Ordinal);
        Assert.Equal(["report-dismiss", "report-remove", "report-suspend"], Buttons(section));
        Assert.Contains($">Remove listing<span class=\"visually-hidden\"> ({encoded})</span></button>", section, StringComparison.Ordinal);
        // The person a suspension is of: the listing's owner, by name and by the identifier the request names.
        Assert.Equal((owner.Sub, "Seller", "listing"), (Attribute(section, "data-participant"), Attribute(section, "data-person"), Attribute(section, "data-kind")));
        Assert.Equal((ofListing.ToString("D"), "Listing: " + hostile), (Attribute(section, "data-id"), Attribute(section, "data-name")));

        var person = Section(html, ofPerson);
        Assert.Contains("Participant: Seller</h2>", person, StringComparison.Ordinal);
        details = Details(person);
        Assert.Equal(["What the report says", "Reported", "Participant", "Reported by", "Open reports about this participant"], details.Keys);
        Assert.Equal(Person(ownerId, owner.Sub), details["Participant"]);
        Assert.Equal(["report-dismiss", "report-suspend"], Buttons(person));
        Assert.Equal((owner.Sub, "participant"), (Attribute(person, "data-participant"), Attribute(person, "data-kind")));

        // Nothing a person wrote is markup, an address or a title.
        Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Equal(Regex.Matches(html, "<script src=").Count, Regex.Matches(html, "<script").Count);
        Assert.DoesNotContain(session.ToString("D"), html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestCoreOwner.Email, html, StringComparison.OrdinalIgnoreCase);

        // The page's token is the one the report's own read gives, and an action takes it.
        foreach (var (id, part) in new[] { (ofListing, section), (ofPerson, person) })
            Assert.Equal((await OpenAsync(host, session, id)).ETag, Attribute(part, "data-etag"));
        await AssertStatusAsync(ActAsync(host, session, ofPerson, "dismiss", null, Attribute(person, "data-etag")), HttpStatusCode.OK);
        await AssertStatusAsync(
            ActAsync(host, session, ofListing, "suspend", new { reason = "TEST why", participantId = Attribute(section, "data-participant") }, Attribute(section, "data-etag")),
            HttpStatusCode.OK);

        // Decided: gone from the queue, and shown with their time and no button when asked for.
        Assert.Empty(Reports(await OkPageAsync(host, session)));
        html = await OkPageAsync(host, session, PagePath + "?status=dismissed,suspended");
        Assert.Equal([ofListing, ofPerson], Reports(html));
        section = Section(html, ofListing);
        Assert.Contains("<span class=\"badge\">Participant suspended</span>", section, StringComparison.Ordinal);
        Assert.StartsWith("<time class=\"ts\" datetime=", Details(section)["Decided"], StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge badge-suspended\">Suspended</span>", Details(section)["Owner"], StringComparison.Ordinal);
        Assert.Equal("0", Details(section)["Open reports about this listing"]);
        Assert.Contains("<span class=\"badge\">Dismissed</span>", Section(html, ofPerson), StringComparison.Ordinal);
        Assert.DoesNotContain("report-actions", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-etag=", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T24_34_AnActionThatCouldOnlyBeRefused_HasNoButton_AndTheStateNowSaysWhy()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await PlatformPartyAsync(host);
        var reporter = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var ofListing = await MadeAsync(ReportListingAsync(reporter.Client, listing));
        var ofPerson = await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub));

        // The owner is suspended for something else: the listing can still be removed.
        await ReadAsync(host, db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false)));
        var html = await OkPageAsync(host, session);
        Assert.Equal(["report-dismiss", "report-remove"], Buttons(Section(html, ofListing)));
        Assert.Contains("badge-suspended\">Suspended<", Details(Section(html, ofListing))["Owner"], StringComparison.Ordinal);
        Assert.Equal(["report-dismiss"], Buttons(Section(html, ofPerson)));

        // The owner may act again and has removed the listing: they can be suspended, and the listing opens as a removed one.
        await ReadAsync(host, db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, true)));
        await SetRemovedAsync(host, listing);
        html = await OkPageAsync(host, session);
        Assert.Equal(["report-dismiss", "report-suspend"], Buttons(Section(html, ofListing)));
        Assert.Equal(
            $"<a href=\"/admin/artifacts/{listing:D}?includeDeleted=true\">Listing item</a> <span class=\"badge badge-deleted\">Removed</span>",
            Details(Section(html, ofListing))["Listing"]);

        // The person is removed too: nothing is left to do but dismiss, for either report.
        await ReadAsync(host, db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));
        html = await OkPageAsync(host, session);
        foreach (var report in new[] { ofListing, ofPerson })
            Assert.Equal(["report-dismiss"], Buttons(Section(html, report)));
        Assert.Contains("?includeDeleted=true\">Seller</a> <span class=\"badge badge-deleted\">Removed</span>", Details(Section(html, ofPerson))["Participant"], StringComparison.Ordinal);

        // A dismissal from the page as it stands goes through.
        await AssertStatusAsync(ActAsync(host, session, ofListing, "dismiss", null, Attribute(Section(html, ofListing), "data-etag")), HttpStatusCode.OK);
    }

    [Fact]
    public async Task T24_34_AListingThatChangedHands_ShowsBothOwners_AndSuspendsTheOneNow()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var (owner, heir, reporter) = (await PlatformPartyAsync(host), await PlatformPartyAsync(host), await PlatformPartyAsync(host));
        var listing = await CreateIdAsync(owner.Client);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, listing));
        using (var moved = await NegotiationDealHelper.OwnerMoveAsync(host, listing, heir.Sub, session))
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var section = Section(await OkPageAsync(host, session), report);
        var details = Details(section);
        Assert.Contains($"<span class=\"id\">{heir.Sub}</span>", details["Owner"], StringComparison.Ordinal);
        Assert.Contains($"<span class=\"id\">{owner.Sub}</span>", details["Owner when it was reported"], StringComparison.Ordinal);
        Assert.Equal(heir.Sub, Attribute(section, "data-participant"));
    }

    // ---- The filter, the pages and one report -----------------------------------------------------------

    [Fact]
    public async Task T24_34_TheFilter_ShowsTheStatesTicked_AndDropsWhatItDoesNotTake_NeverAnError()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var (open, dismissed, removed) = (Stored(5), Decided(Stored(1), Report.Dismissed), Decided(Stored(2), Report.Removed));
        await StoreAsync(host, [open, dismissed, removed]);

        async Task AssertAsync(string query, Guid[] shown, string[] ticked, string canonical)
        {
            var html = await OkPageAsync(host, session, PagePath + query);
            Assert.Equal(shown, Reports(html));
            Assert.Equal(ticked, Ticked(html));
            Assert.Equal(PagePath + canonical, Canonical(html));
        }

        await AssertAsync("", [open.Id], ["open"], "");
        // The default, named: the same page, and the shorter address.
        await AssertAsync("?status=open", [open.Id], ["open"], "");
        await AssertAsync("?status=", [open.Id], ["open"], "");
        await AssertAsync("?status=dismissed", [dismissed.Id], ["dismissed"], "?status=dismissed");
        // The open ones first, then the oldest.
        await AssertAsync("?status=REMOVED,dismissed,open", [open.Id, dismissed.Id, removed.Id], ["open", "dismissed", "removed"], "?status=open%2Cdismissed%2Cremoved");
        // The form without JavaScript: a value for each box, and what it does not use sent empty.
        await AssertAsync("?status=dismissed&status=removed&limit=50", [dismissed.Id, removed.Id], ["dismissed", "removed"], "?status=dismissed%2Cremoved");
        // What the page does not take is dropped; a size past the largest is the largest, one between two the larger.
        await AssertAsync("?status=closed&offset=-1&limit=x&sort=reason&bogus=%3Cx%3E&report=x", [open.Id], ["open"], "");
        await AssertAsync("?limit=9000", [open.Id], ["open"], "?limit=200");
        await AssertAsync("?limit=51", [open.Id], ["open"], "?limit=100");

        // A state nobody's report is in: not an error, and the way back to the open ones.
        var none = await OkPageAsync(host, session, PagePath + "?status=suspended&limit=100");
        Assert.Contains("<p id=\"list-miss\" class=\"report-state\">No results match these filters.</p>", none, StringComparison.Ordinal);
        Assert.Contains("<a id=\"clear-filters\" class=\"button-link\" href=\"/admin/reports?limit=100\" data-focus=\"main\">", none, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T24_34_ThePages_KeepTheOrderAndTheFilter_AndAPagePastTheEndShowsTheLast()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var stored = Enumerable.Range(0, 52).Select(i => Decided(Stored(i), Report.Dismissed)).ToList();
        await StoreAsync(host, stored);

        var html = await OkPageAsync(host, session, PagePath + "?status=dismissed");
        Assert.Equal(stored.Take(50).Select(r => r.Id), Reports(html));
        Assert.Contains("<p id=\"list-range\" class=\"range\">Showing 1–50 of 52</p>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/reports?status=dismissed&amp;offset=50\"", html, StringComparison.Ordinal);

        foreach (var offset in new[] { 50, 60, 5000 })
        {
            html = await OkPageAsync(host, session, PagePath + $"?status=dismissed&offset={offset}");
            Assert.Equal(stored.Skip(50).Select(r => r.Id), Reports(html));
            Assert.Contains("<p id=\"list-range\" class=\"range\">Showing 51–52 of 52</p>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            Assert.Equal(PagePath + "?status=dismissed&offset=50", Canonical(html));
        }

        // Nothing to page through: the address says so.
        Assert.Equal(PagePath, Canonical(await OkPageAsync(host, session, PagePath + "?offset=100")));
    }

    [Fact]
    public async Task T24_34_OneReport_IsShownWhateverItsState_WithTheWayToTheQueue_AndAnUnknownOneIsSaidSo()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var (open, dismissed) = (Stored(1), Decided(Stored(2), Report.Dismissed));
        await StoreAsync(host, [open, dismissed]);

        foreach (var report in new[] { open, dismissed })
        {
            // What an audit entry links to; a state beside it says nothing.
            var html = await OkPageAsync(host, session, AdminReportsPage.OneUrl(report.Id) + "&status=removed&offset=50");
            Assert.Equal([report.Id], Reports(html));
            Assert.Contains("<p id=\"one-report\">One report. <a href=\"/admin/reports\">Show the open reports</a></p>", html, StringComparison.Ordinal);
            Assert.Empty(Ticked(html));
            Assert.DoesNotContain("id=\"pager\"", html, StringComparison.Ordinal);
            Assert.Equal($"/admin/reports?report={report.Id:D}", Canonical(html));
            Assert.Equal(report.Status == Report.Open, html.Contains("report-actions", StringComparison.Ordinal));
        }

        var none = await OkPageAsync(host, session, AdminReportsPage.OneUrl(Guid.NewGuid()));
        Assert.Contains("<p id=\"list-miss\" class=\"report-state\">There is no such report.</p>", none, StringComparison.Ordinal);
        Assert.Contains("<p id=\"one-report\"><a href=\"/admin/reports\">Show the open reports</a></p>", none, StringComparison.Ordinal);
    }

    // ---- What the field policy does not let through, and a store that does not answer ----------------------

    [Fact]
    public async Task T24_34_WhatTheFieldPolicyDenies_IsNotOnThePage_ARightWithoutItsWriteHasNoButton()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await PlatformPartyAsync(host);
        var reporter = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var report = await MadeAsync(ReportListingAsync(reporter.Client, listing, "SECRET-OF-THE-REPORT"));

        async Task<string> WithoutAsync(FieldAction[] actions, params FieldClass[] denied)
        {
            await using var other = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IFieldPolicy>();
                services.AddSingleton<IFieldPolicy>(new DenyingPolicy(actions, denied));
            }));
            other.Services.GetRequiredService<FakeAdminClock>().UtcNow = host.Services.GetRequiredService<FakeAdminClock>().UtcNow;
            return await OkPageAsync(other, session);
        }

        FieldAction[] write = [FieldAction.Write], read = [FieldAction.Read, FieldAction.List];

        // No write at all: the page only reads, with no dialog and only the script that moves its filter.
        var html = await WithoutAsync(write, FieldClass.ReportStatus);
        Assert.Equal([report], Reports(html));
        foreach (var gone in new[] { "<dialog", "report-actions", "data-etag=", AdminReportsPage.ScriptPath, "<textarea" })
            Assert.DoesNotContain(gone, html, StringComparison.Ordinal);
        Assert.Equal("/admin/assets/console-audit.js", Scripts(html)[^1]);

        // One right missing: its button and its dialog are not there, the others are.
        html = await WithoutAsync(write, FieldClass.ParticipantSuspensionReason);
        Assert.Equal(["report-dismiss", "report-remove"], Buttons(Section(html, report)));
        Assert.DoesNotContain("report-suspend-dialog", html, StringComparison.Ordinal);
        html = await WithoutAsync(write, FieldClass.ListingRemovalReason);
        Assert.Equal(["report-dismiss", "report-suspend"], Buttons(Section(html, report)));
        Assert.DoesNotContain("report-remove-dialog", html, StringComparison.Ordinal);

        // What may not be read is not there, and neither is its row.
        html = await WithoutAsync(read, FieldClass.ReportReason, FieldClass.ReportReporter);
        Assert.DoesNotContain("SECRET-OF-THE-REPORT", html, StringComparison.Ordinal);
        Assert.DoesNotContain(reporter.Sub, html, StringComparison.Ordinal);
        Assert.DoesNotContain("What the report says", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Reported by", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T24_34_AQueueThatCannotBeRead_SaysSo_WithRetry_AndKeepsItsFilter()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        await StoreAsync(host, [Stored(1)]);
        await using var broken = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(new NoReports()))));
        broken.Services.GetRequiredService<FakeAdminClock>().UtcNow = host.Services.GetRequiredService<FakeAdminClock>().UtcNow;

        var (status, html) = await PageAsync(broken, session, PagePath + "?status=open,dismissed&limit=100");

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("<p id=\"list-error\" class=\"report-state\">We couldn't load reports.</p>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("<a id=\"retry\" class=\"button-link\" href=\"/admin/reports?status=open%2Cdismissed&amp;limit=100\">Retry</a>", html, StringComparison.Ordinal);
        Assert.Equal(["open", "dismissed"], Ticked(html));
        Assert.Contains("<h1 id=\"page-heading\">Reports</h1>", html, StringComparison.Ordinal);
        foreach (var gone in new[] { "Exception", "SELECT", "data-announce", "<dialog", "TEST fault", AdminReportsPage.ScriptPath })
            Assert.DoesNotContain(gone, html, StringComparison.Ordinal);
    }

    private sealed class NoReports : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
            => command.CommandText.Contains("FROM \"Reports\"", StringComparison.Ordinal)
                ? throw new InvalidOperationException("TEST fault of the store")
                : ValueTask.FromResult(result);
    }

    private sealed class DenyingPolicy(FieldAction[] actions, FieldClass[] classes) : IFieldPolicy
    {
        private readonly FieldPolicy _inner = new();

        public bool IsRegistered(FieldClass fieldClass) => _inner.IsRegistered(fieldClass);

        public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
            => !(actions.Contains(action) && classes.Contains(fieldClass))
               && _inner.Evaluate(principal, fieldClass, action, resourceContext);
    }

    // ---- The audit pages -----------------------------------------------------------------------------------

    /// <summary>
    /// A suspension from one report and a removal from another, as the audit pages show them: the entity
    /// type, the link to the report whatever its state, and the new fields by their names.
    /// </summary>
    [Fact]
    public async Task T24_34_TheAuditPages_OfferReport_LinkItsEntriesToTheReport_AndNameTheNewFields()
    {
        await using var host = new PlatformTestHost();
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await PlatformPartyAsync(host);
        var reporter = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var ofListing = await MadeAsync(ReportListingAsync(reporter.Client, listing, "SECRET-OF-THE-REPORT"));
        var ofPerson = await MadeAsync(ReportPersonAsync(reporter.Client, owner.Sub));
        await RemovedFromAsync(host, session, ofListing);
        await OkBodyAsync(SuspendFromAsync(host, session, ofPerson, owner.Sub));
        var ownerId = await IdOfAsync(host, owner.Sub);

        var list = await OkPageAsync(host, session, "/admin/audit?entityType=Report");
        Assert.Contains("<option value=\"Report\" selected>Report</option>", list, StringComparison.Ordinal);
        foreach (var report in new[] { ofListing, ofPerson })
        {
            var link = $"<a class=\"id\" href=\"/admin/reports?report={report:D}\">{report:D}</a>";
            Assert.Contains(link, list, StringComparison.Ordinal);
            var row = Assert.Single(await AuditOfAsync(host, report));
            var entry = await OkPageAsync(host, session, $"/admin/audit/{row.Id:D}");
            Assert.Contains(link, entry, StringComparison.Ordinal);
            Assert.Contains("ReportStatus", entry, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET-OF-THE-REPORT", entry, StringComparison.Ordinal);
            Assert.DoesNotContain(reporter.Sub, entry, StringComparison.Ordinal);
            // The link opens the report, decided or not.
            Assert.Equal([report], Reports(await OkPageAsync(host, session, $"/admin/reports?report={report:D}")));
        }

        Assert.Equal(2, Regex.Matches(list, "<a class=\"entry\" ").Count);
        foreach (var (id, field, reason) in new[] { (listing, "ListingRemovalReason", WhyRemoved), (ownerId, "ParticipantSuspensionReason", Reason) })
        {
            var row = Assert.Single(await AuditOfAsync(host, id));
            var entry = await OkPageAsync(host, session, $"/admin/audit/{row.Id:D}");
            Assert.Contains(field, entry, StringComparison.Ordinal);
            Assert.Contains(AdminSignedOutPage.Encode(reason), entry, StringComparison.Ordinal);
        }
    }

    // ---- The script, read as text -----------------------------------------------------------------------------

    [Fact]
    public void T24_34_ReportsScript_KeepsToTheHouseRules_AndUsesEveryWordThePageCarries()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Dealoware.Api", AdminSignedInPage.AssetFolder, "console-reports.js"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (var banned in new[]
                 {
                     "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "localStorage", "sessionStorage",
                     "indexedDB", "document.cookie", "mode:", "eval(", "new Function", "setInterval", "XMLHttpRequest",
                     ".submit()", "confirm(", "alert(", "prompt(", "beforeunload"
                 })
        {
            Assert.DoesNotContain(banned, script, StringComparison.Ordinal);
        }

        // One place sends: the report's edit token and the anti-forgery token, following no redirect.
        Assert.Single(Regex.Matches(script, @"fetch\("));
        Assert.Contains("\"X-CSRF-TOKEN\": csrfToken()", script, StringComparison.Ordinal);
        Assert.Contains("\"If-Match\": report.etag", script, StringComparison.Ordinal);
        Assert.Contains("redirect: \"error\"", script, StringComparison.Ordinal);
        Assert.Contains("var SESSION_ENDED = \"" + AdminSignInPages.SessionEndedLocation + "\";", script, StringComparison.Ordinal);
        // The removal's confirm token goes in its header only, never in an address.
        Assert.Contains("var TOKEN_HEADER = \"" + AdminDeleteEndpoints.ConfirmTokenHeader + "\";", script, StringComparison.Ordinal);
        Assert.Contains("headers[TOKEN_HEADER] = confirmToken;", script, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"[?&]\w*[Tt]oken=", script);
        // What the page says after it loaded itself anew comes from its history entry's state, never the address.
        Assert.DoesNotContain("location.hash", script, StringComparison.Ordinal);
        // Escape is the page's own, in the capture phase, never during text composition.
        Assert.Contains("if (event.isComposing ||", script, StringComparison.Ordinal);

        // Every word the page carries is used, and the script asks for no other: the three notes by name.
        var used = Regex.Matches(script, @"\bcopy\.([A-Za-z]+)").Select(m => m.Groups[1].Value)
            .Concat(Regex.Match(script, @"var NOTES = \[([^\]]*)\]").Groups[1].Value.Split(',').Select(n => n.Trim().Trim('"')))
            .Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(AdminReportsPage.Copy().Keys.Order(StringComparer.Ordinal), used);
        Assert.All(AdminReportsPage.Copy().Values, words => Assert.False(string.IsNullOrWhiteSpace(words)));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
