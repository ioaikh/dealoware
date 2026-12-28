using System.Globalization;
using System.Text;
using System.Text.Json;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;

namespace Dealoware.Api.Admin;

/// <summary>
/// What the reports queue shows, as read from its address: one report, or the reports of some
/// statuses (none named: the open ones), a page and a page size. Every value has passed
/// <see cref="AdminReturnQuery.Filter"/>, so a hand-edited address shows the queue without what it
/// does not take, never an error.
/// </summary>
public sealed record AdminReportState
{
    public static readonly int[] PageSizes = [50, 100, 200];

    /// <summary>One report, whatever its status: what an audit entry links to. The rest then says nothing.</summary>
    public Guid? Report { get; init; }

    /// <summary>The statuses asked for; none for the default, the open ones alone.</summary>
    public IReadOnlyList<string> Statuses { get; init; } = [];

    public int Offset { get; init; }
    public int Limit { get; init; } = AdminListQuery.DefaultLimit;

    /// <summary>The statuses the page shows: those ticked in its filter.</summary>
    public IReadOnlyList<string> Shown => Statuses.Count == 0 ? [Domain.Reports.Report.Open] : Statuses;

    /// <summary>
    /// Reads the page's address. Checkboxes sent by a form without JavaScript repeat <c>status</c>:
    /// their values are joined first. A page size above the maximum is clamped to it.
    /// </summary>
    public static AdminReportState Read(HttpRequest request)
    {
        var pairs = new List<string>();
        foreach (var (key, values) in request.Query)
        {
            foreach (var value in key == "status" ? [string.Join(',', values.ToArray())] : values.ToArray())
            {
                var tooLarge = key == "limit"
                               && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var asked)
                               && asked > AdminListQuery.MaxLimit;
                pairs.Add(Uri.EscapeDataString(key) + "=" + (tooLarge
                    ? AdminListQuery.MaxLimit.ToString(CultureInfo.InvariantCulture)
                    : Uri.EscapeDataString(value ?? string.Empty)));
            }
        }

        var kept = QueryHelpers.ParseQuery(AdminReturnQuery.Filter(AdminSignedInPage.Reports, string.Join('&', pairs)));
        string? One(string key) => kept.TryGetValue(key, out var v) ? v.ToString() : null;

        if (Guid.TryParse(One("report"), out var report))
            return new AdminReportState { Report = report };
        var statuses = One("status")?.Split(',') ?? [];
        var limit = int.TryParse(One("limit"), NumberStyles.None, CultureInfo.InvariantCulture, out var l)
            ? PageSizes.First(size => l <= size || size == AdminListQuery.MaxLimit)
            : AdminListQuery.DefaultLimit;
        var offset = int.TryParse(One("offset"), NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        return new AdminReportState
        {
            Statuses = statuses is [Domain.Reports.Report.Open] ? [] : statuses,
            Limit = limit,
            Offset = offset / limit * limit
        };
    }

    /// <summary>The address of this state: only values that differ from the default, in the page's key order.</summary>
    public string Url()
    {
        var parts = new List<string>();
        if (Report is { } report)
            parts.Add("report=" + report.ToString("D"));
        if (Statuses.Count > 0)
            parts.Add("status=" + Uri.EscapeDataString(string.Join(',', Statuses)));
        if (Offset > 0)
            parts.Add("offset=" + Offset.ToString(CultureInfo.InvariantCulture));
        if (Limit != AdminListQuery.DefaultLimit)
            parts.Add("limit=" + Limit.ToString(CultureInfo.InvariantCulture));
        return AdminSignedInPage.Reports + (parts.Count == 0 ? string.Empty : "?" + string.Join('&', parts));
    }
}

/// <summary>
/// T24 (A3, ADM-2, ADM-4, task document 4.3): screen S-F1 "Reports" at
/// <see cref="AdminSignedInPage.Reports"/>, in the nav after "Offers", one call to the signed-in shell
/// (<see cref="AdminSignedInPage"/>). It shows the queue of <see cref="AdminReportEndpoints"/>, through
/// that API's own reads, so the order, the paging and the field policy are the API's: the open
/// reports, the oldest first, or those of the statuses its filter names. Each report is a record of
/// its own: what it is about and its state now, whose it is, what the report says, who reported, and
/// how many open reports the target has; links go to the record pages.
/// <para>
/// An open report has its edit token and up to three buttons, which its script
/// (<see cref="ScriptPath"/>) shows and drives: Dismiss, Remove listing and Suspend participant, each
/// through a dialog of the page. An action that could only be refused has no button: a removal of a
/// listing that is removed, a suspension of someone suspended or removed. Without JavaScript the page
/// only reads. Its filter and pages are a GET form and plain links; the audit log's script
/// (<see cref="AdminAuditPages.ScriptPath"/>), which knows only that markup, moves them.
/// </para>
/// <para>
/// A report's text and every name are shown encoded, as text: never in an address, a title or a log
/// line. The page's words travel as one JSON object in an attribute, from <see cref="AdminReportCopy"/>.
/// </para>
/// </summary>
public static class AdminReportsPage
{
    public const string ScriptPath = AdminSignedInPage.AssetPrefix + "/console-reports.js";

    /// <summary>The query keys the page reads, in the order it writes them: <see cref="AdminReturnQuery.KeysFor"/> for its path, which a test holds.</summary>
    public static readonly IReadOnlyList<string> QueryKeys = ["report", "status", "offset", "limit"];

    private static string E(string? value) => AdminSignedOutPage.Encode(value);

    /// <summary>The id of a report's record on the page.</summary>
    public static string RowId(Guid id) => "report-" + id.ToString("D");

    /// <summary>The page showing one report, whatever its status: what the audit viewer links an entry to.</summary>
    public static string OneUrl(Guid id) => new AdminReportState { Report = id }.Url();

    /// <summary>What the field policy lets the signed-in person do here.</summary>
    private sealed record Rights(bool Dismiss, bool Suspend, bool Remove)
    {
        public bool Any => Dismiss || Suspend || Remove;

        public static Rights Of(IFieldPolicy policy, FieldPrincipal principal)
        {
            bool May(params FieldClass[] fields) => fields.All(f => policy.Evaluate(
                principal, f, FieldAction.Write, FieldResourceContext.ForSelfProfile(string.Empty)));
            var act = May(FieldClass.ReportStatus) && AdminReadProjection.CanReadEditToken(policy, principal);
            return new Rights(
                act,
                act && May(FieldClass.ParticipantActive, FieldClass.ParticipantSuspensionReason),
                act && May(FieldClass.ListingRemovalReason, FieldClass.NegotiationStatus, FieldClass.OfferStatus));
        }
    }

    public static async Task<IResult> RenderAsync(
        HttpContext http,
        AdminAntiForgeryService antiforgery,
        DealowareDbContext db,
        IFieldPolicy policy,
        ILoggerFactory logs,
        CancellationToken ct)
    {
        var state = AdminReportState.Read(http.Request);
        var principal = AdminReadProjection.CoreOwnerFrom(http);
        var rights = Rights.Of(policy, principal);
        AdminReportEndpoints.QueuePage? page = null;
        try
        {
            page = await ReadAsync(db, policy, principal, state, ct);
            // A page past the last one shows the last one: the last report of a page may just have been decided.
            if (page.Items.Count == 0 && page.Total > 0)
            {
                state = state with { Offset = (page.Total - 1) / state.Limit * state.Limit };
                page = await ReadAsync(db, policy, principal, state, ct);
            }

            // Nothing to page through: the address says page 1.
            if (page.Total == 0)
                state = state with { Offset = 0 };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The kind of fault only.
            logs.CreateLogger(typeof(AdminReportsPage)).LogError("Admin reports could not be read: {Fault}", ex.GetType().Name);
            page = null;
        }

        var acts = page is not null && rights.Any;
        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavReports),
            Heading = AdminConsoleCopy.NavReports,
            Section = AdminConsoleSection.Reports,
            BodyHtml = Body(state, page, rights),
            // This page's script first: it reads what an action just did before the other tidies the address.
            Scripts = acts ? [AdminSignedOutPage.DomScriptPath, ScriptPath, AdminAuditPages.ScriptPath] : [AdminAuditPages.ScriptPath],
            StatusCode = page is null ? StatusCodes.Status500InternalServerError : StatusCodes.Status200OK,
            // The count said after a move and the note after an action: their space is kept, so nothing jumps.
            ReservesLiveRegion = page is not null
        });
    }

    private static async Task<AdminReportEndpoints.QueuePage> ReadAsync(
        DealowareDbContext db, IFieldPolicy policy, FieldPrincipal principal, AdminReportState state, CancellationToken ct)
    {
        if (state.Report is not { } id)
            return await AdminReportEndpoints.QueueAsync(db, policy, principal, state.Shown, state.Offset, state.Limit, ct);
        var one = await AdminReportEndpoints.ReadAsync(db, policy, principal, id, ct);
        return one is null ? new AdminReportEndpoints.QueuePage(0, []) : new AdminReportEndpoints.QueuePage(1, [one]);
    }

    // ---- The page's parts ----

    private static string Body(AdminReportState state, AdminReportEndpoints.QueuePage? page, Rights rights)
    {
        var html = new StringBuilder(32768);
        html.Append($"<p class=\"lede\">{E(AdminReportCopy.Lede)}</p>");
        html.Append(Filter(state));
        if (state.Report is not null)
        {
            var one = page is { Total: > 0 } ? E(AdminReportCopy.ShowingOne) + " " : string.Empty;
            html.Append($"<p id=\"one-report\">{one}<a href=\"{AdminSignedInPage.Reports}\">{E(AdminReportCopy.ShowQueue)}</a></p>");
        }

        html.Append($"<div id=\"reports-root\" data-api=\"{AdminReportEndpoints.BasePath}\" data-copy=\"{E(JsonSerializer.Serialize(Copy()))}\">");
        html.Append("<div id=\"list-region\" class=\"report-list\"");
        if (page is not null)
            html.Append($" data-announce=\"{E(AdminConsoleCopy.Results(page.Total))}\"");
        html.Append('>');
        if (page is null)
        {
            html.Append($"<p id=\"list-error\" class=\"report-state\">{E(AdminConsoleCopy.CouldNotLoadList(AdminReportCopy.ReportsType))}</p>");
            html.Append($"<a id=\"retry\" class=\"button-link\" href=\"{E(state.Url())}\">{E(AdminConsoleCopy.Retry)}</a>");
        }
        else if (page.Total == 0)
        {
            var (id, words) = state.Report is not null ? ("list-miss", AdminReportCopy.NoSuchReport)
                : state.Statuses.Count == 0 ? ("list-empty", AdminReportCopy.NoOpenReports)
                : ("list-miss", AdminConsoleCopy.NoResults);
            html.Append($"<p id=\"{id}\" class=\"report-state\">{E(words)}</p>");
            if (state.Statuses.Count > 0)
            {
                html.Append($"<a id=\"clear-filters\" class=\"button-link\" href=\"{E((state with { Statuses = [] }).Url())}\" data-focus=\"main\">{E(AdminConsoleCopy.ClearFilters)}</a>");
            }
        }
        else
        {
            foreach (var item in page.Items)
                html.Append(Record(item, rights));
        }

        html.Append("</div></div>");
        if (page is { Total: > 0 } && state.Report is null)
            html.Append(AdminAuditPages.PagerHtml(state.Offset, state.Limit, page.Total, offset => (state with { Offset = offset }).Url()));
        if (page is not null)
            html.Append(Dialogs(rights));
        return html.ToString();
    }

    /// <summary>The statuses and the page size: one GET form.</summary>
    private static string Filter(AdminReportState state)
    {
        var html = new StringBuilder(2048);
        html.Append($"<form id=\"list-form\" class=\"list-form\" method=\"get\" action=\"{AdminSignedInPage.Reports}\" data-canonical=\"{E(state.Url())}\">");
        html.Append($"<fieldset class=\"field statuses\"><legend>{E(AdminConsoleCopy.FilterStatus)}</legend><ul class=\"checks\">");
        foreach (var status in AdminReportEndpoints.Statuses)
        {
            // One report asked for by its ID: whatever its status, so no box says otherwise.
            var on = state.Report is null && state.Shown.Contains(status) ? " checked" : string.Empty;
            html.Append($"<li><input type=\"checkbox\" id=\"status-{status}\" name=\"status\" value=\"{status}\"{on} data-auto>");
            html.Append($"<label for=\"status-{status}\">{E(AdminReportCopy.StatusLabel(status))}</label></li>");
        }

        html.Append("</ul></fieldset><div class=\"list-options\"><div class=\"field page-size\">");
        html.Append($"<label for=\"limit\">{E(AdminConsoleCopy.PageSize)}</label><select id=\"limit\" name=\"limit\" data-auto>");
        foreach (var size in AdminReportState.PageSizes)
            html.Append($"<option value=\"{size}\"{(size == state.Limit ? " selected" : string.Empty)}>{size}</option>");
        html.Append("</select></div>");
        html.Append($"<button type=\"submit\" id=\"apply-filters\">{E(AdminConsoleCopy.ApplyFilters)}</button>");
        html.Append("</div></form>");
        return html.ToString();
    }

    // ---- One report ----

    /// <summary>
    /// One report, from the values the API's projection let through: one the policy denies is not
    /// there, and neither is its row.
    /// </summary>
    private static string Record(AdminReadEndpoints.Detail detail, Rights rights)
    {
        var item = detail.Dto;
        var id = (Guid)item["id"]!;
        var row = RowId(id);
        var isListing = item["kind"] is Report.KindListing;
        var target = (Dictionary<string, object?>)item["target"]!;
        // Who a suspension from this report suspends: the person reported, or the listing's owner now.
        var person = isListing ? item.GetValueOrDefault("owner") as Dictionary<string, object?> : target;
        var name = NameOf(target);

        var html = new StringBuilder(4096);
        var controls = detail.EditToken is not null && item.GetValueOrDefault("status") is Report.Open
            ? Controls(rights, isListing, target, person, name)
            : string.Empty;
        html.Append($"<section id=\"{row}\" class=\"report-record\" aria-labelledby=\"{row}-heading\"");
        if (controls.Length > 0)
        {
            html.Append($" data-id=\"{id:D}\" data-etag=\"{E(AdminEditToken.ToHeader(detail.EditToken!))}\" data-kind=\"{(isListing ? Report.KindListing : Report.KindParticipant)}\"");
            html.Append($" data-name=\"{E(AdminReportCopy.Heading(isListing, name))}\"");
        }

        html.Append('>');
        html.Append($"<h2 id=\"{row}-heading\">{E(AdminReportCopy.Heading(isListing, name))}</h2>");
        if (item.GetValueOrDefault("status") is string status)
            html.Append($"<p class=\"badges\"><span class=\"badge\">{E(AdminReportCopy.StatusLabel(status))}</span></p>");

        html.Append("<dl class=\"details\">");
        void Item(string term, string valueHtml)
            => html.Append($"<div class=\"detail\"><dt>{E(term)}</dt><dd>{valueHtml}</dd></div>");

        if (item.TryGetValue("reason", out var reason))
        {
            Item(AdminReportCopy.Why, reason is string { Length: > 0 } why
                ? $"<span class=\"free-text\">{E(why)}</span>"
                : E(AdminConsoleCopy.NoValue));
        }

        if (item.GetValueOrDefault("createdAt") is DateTimeOffset at)
            Item(AdminReportCopy.ReportedAt, AdminListPages.TimeHtml(at));
        if (item.GetValueOrDefault("decidedAt") is DateTimeOffset decided)
            Item(AdminReportCopy.DecidedAt, AdminListPages.TimeHtml(decided));
        if (isListing)
        {
            Item(AdminReportCopy.Listing, RecordLink(AdminSignedInPage.Artifacts, target["id"] as string, name, target));
            if (person is not null)
                Item(AdminReportCopy.Owner, PersonHtml(person));
            if (item.GetValueOrDefault("ownerAtReport") is Dictionary<string, object?> before)
                Item(AdminReportCopy.OwnerAtReport, PersonHtml(before));
        }
        else
        {
            Item(AdminReportCopy.Participant, PersonHtml(target));
        }

        if (item.GetValueOrDefault("reporter") is Dictionary<string, object?> reporter)
            Item(AdminReportCopy.Reporter, PersonHtml(reporter));
        if (item.GetValueOrDefault("openReports") is int open)
        {
            Item(
                isListing ? AdminReportCopy.OpenAboutListing : AdminReportCopy.OpenAboutParticipant,
                E(open.ToString("N0", CultureInfo.GetCultureInfo("en-US"))));
        }

        html.Append("</dl>").Append(controls).Append("</section>");
        return html.ToString();
    }

    /// <summary>
    /// The buttons an open report offers, hidden until the script shows them. One whose action could
    /// only be refused is not written: the state beside the name says why.
    /// </summary>
    private static string Controls(
        Rights rights, bool isListing, Dictionary<string, object?> target, Dictionary<string, object?>? person, string name)
    {
        static string Button(string css, string label, string about, string data = "")
            => $"<button type=\"button\" class=\"secondary {css}\"{data}>{E(label)}<span class=\"visually-hidden\"> ({E(about)})</span></button>";

        var html = new StringBuilder();
        if (rights.Dismiss)
            html.Append(Button("report-dismiss", AdminReportCopy.Dismiss, AdminReportCopy.Heading(isListing, name)));
        if (rights.Remove && isListing && target.GetValueOrDefault("state") is string listingState && listingState != nameof(ListingStatus.Removed))
            html.Append(Button("report-remove", AdminReportCopy.RemoveListing, name));
        if (rights.Suspend && person?.GetValueOrDefault("state") is AdminConsoleCopy.StatusActive && person["participantId"] is string sub)
        {
            html.Append(Button(
                "report-suspend", AdminConsoleCopy.SuspendParticipant, NameOf(person),
                $" data-participant=\"{E(sub)}\" data-person=\"{E(NameOf(person))}\""));
        }

        return html.Length == 0 ? string.Empty : $"<div class=\"record-actions report-actions\" hidden>{html}</div>";
    }

    /// <summary>A target or a person by name; by its identifier when it has none to show.</summary>
    private static string NameOf(Dictionary<string, object?> record)
        => record.GetValueOrDefault("name") is string { Length: > 0 } name ? name
            : record.GetValueOrDefault("participantId") as string ?? record.GetValueOrDefault("id")?.ToString() ?? AdminConsoleCopy.NoValue;

    /// <summary>A person: the name, linked, the state now, and the identifier the engine's answers use.</summary>
    private static string PersonHtml(Dictionary<string, object?> person)
        => RecordLink(AdminSignedInPage.Participants, person["id"] is Guid id ? id.ToString("D") : null, NameOf(person), person)
           + $" <span class=\"id\">{E(person["participantId"] as string)}</span>";

    /// <summary>
    /// The link to a record's page with the record's state beside it. A removed one opens only with
    /// deleted records shown, so its link asks for that; one that is not there at all is no link.
    /// </summary>
    private static string RecordLink(string path, string? id, string name, Dictionary<string, object?> record)
    {
        var state = record.GetValueOrDefault("state") as string;
        var removed = state == nameof(ListingStatus.Removed);
        var html = id is null
            ? E(name)
            : $"<a href=\"{path}/{E(id)}{(removed ? "?includeDeleted=true" : string.Empty)}\">{E(name)}</a>";
        return state is null
            ? html
            : html + $" <span class=\"badge badge-{(removed ? "deleted" : state.ToLowerInvariant())}\">{E(state)}</span>";
    }

    // ---- The dialogs ----

    private static string Dialogs(Rights rights)
    {
        var html = new StringBuilder(4096);
        if (rights.Dismiss)
        {
            html.Append(Dialog("dismiss", AdminReportCopy.DismissTitle,
                $"<p id=\"report-dismiss-body\">{E(AdminReportCopy.DismissBody)}</p>",
                reason: null, AdminReportCopy.DismissReport, danger: false));
        }

        if (rights.Suspend)
        {
            html.Append(Dialog("suspend", AdminReportCopy.SuspendTitle,
                $"<div id=\"report-suspend-body\"><p>{E(AdminConsoleCopy.SuspendEffects)}</p>"
                + $"<p id=\"report-suspend-listing\" hidden>{E(AdminReportCopy.SuspendListingToo)}</p></div>",
                (AdminConsoleCopy.SuspensionReasonLabel, Participant.SuspensionReasonMax), AdminConsoleCopy.SuspendParticipant, danger: true));
        }

        if (rights.Remove)
        {
            html.Append(RemoveDialog(AdminConsoleCopy.SuspensionReasonHint));
        }

        return html.ToString();
    }

    private static string RemoveDialog(string reasonHint)
        => Dialog("remove", AdminReportCopy.RemoveTitle,
            $"<div id=\"report-remove-body\"><p>{E(AdminReportCopy.RemoveBody)}</p><ul id=\"report-remove-numbers\" class=\"delete-list\">"
            + $"<li>{E(AdminReportCopy.RemoveEnds)} <span id=\"report-remove-negotiations\"></span></li>"
            + $"<li>{E(AdminReportCopy.RemoveCancels)} <span id=\"report-remove-offers\"></span></li>"
            + $"<li>{E(AdminReportCopy.RemoveKeeps)} <span id=\"report-remove-deals\"></span></li></ul></div>",
            (AdminReportCopy.RemovalReasonLabel, Artifact.RemovalReasonMax), AdminReportCopy.RemoveListing, danger: true, reasonHint);

    /// <summary>The removal on a listing's own page: its button, for the page's actions, and its dialog.</summary>
    internal sealed record ListingRemovalParts(string ButtonHtml, string DialogHtml);

    /// <summary>
    /// T23e (A2, task document 3.10): the queue's removal on a listing's own page
    /// (<see cref="AdminListPages"/>), driven by the same script against <see cref="AdminListingRemovalEndpoints"/>:
    /// the button, hidden until the script shows it, and the same dialog, whose note says that the
    /// listing's owner reads the reason. Once removed, the page goes to <paramref name="returnTo"/>, the
    /// list with its state, as after a delete.
    /// </summary>
    internal static ListingRemovalParts RemovalOf(Dictionary<string, object?> listing, string editToken, string returnTo)
    {
        var name = AdminDeletePage.NameOf(AdminListKind.Artifacts, listing);
        return new ListingRemovalParts(
            $"<span id=\"reports-root\" data-api=\"{AdminListingRemovalEndpoints.BasePath}\" data-return=\"{E(returnTo)}\" data-copy=\"{E(JsonSerializer.Serialize(Copy()))}\">"
            + $"<span class=\"report-listing\" data-id=\"{(Guid)listing["id"]!:D}\" data-etag=\"{E(AdminEditToken.ToHeader(editToken))}\""
            + $" data-kind=\"{Report.KindListing}\" data-name=\"{E(AdminReportCopy.Heading(true, name))}\">"
            + $"<span class=\"report-actions\" hidden><button type=\"button\" class=\"secondary report-remove\">{E(AdminReportCopy.RemoveListing)}</button></span></span></span>",
            RemoveDialog(AdminConsoleCopy.RemovalReasonHint));
    }

    /// <summary>T23 (A2, task document 3.10): the one confirmation of Remove photo, on a listing's own page.</summary>
    internal static string RemovePhotoDialog()
        => Dialog("photo", AdminReportCopy.RemovePhotoTitle,
            $"<p id=\"report-photo-body\">{E(AdminReportCopy.RemovePhotoBody)}</p>", null, AdminReportCopy.RemovePhoto, danger: true);

    /// <summary>
    /// One dialog: its title, whom or what it is about (the script names it), what will happen, the
    /// reason box with the note that the person reads it, and its buttons.
    /// </summary>
    private static string Dialog(string key, string title, string bodyHtml, (string Label, int Max)? reason, string confirm, bool danger,
        string reasonHint = AdminConsoleCopy.SuspensionReasonHint)
    {
        var id = "report-" + key;
        var html = new StringBuilder(2048);
        html.Append($"<dialog id=\"{id}-dialog\" class=\"edit-dialog delete-dialog\" aria-modal=\"true\" aria-labelledby=\"{id}-title\" aria-describedby=\"{id}-about {id}-body\">");
        html.Append($"<div class=\"edit-dialog-inner\"><h2 id=\"{id}-title\">{E(title)}</h2>");
        html.Append($"<p id=\"{id}-about\" class=\"delete-id\"></p>").Append(bodyHtml);
        if (reason is { } box)
        {
            html.Append($"<div id=\"{id}-field\" class=\"edit report-field\"><label for=\"{id}-reason\">{E(box.Label + AdminConsoleCopy.RequiredSuffix)}</label>");
            html.Append($"<p id=\"{id}-hint\" class=\"hint\">{E(reasonHint)}</p>");
            html.Append($"<textarea id=\"{id}-reason\" rows=\"4\" maxlength=\"{box.Max}\" autocomplete=\"off\" aria-required=\"true\" aria-describedby=\"{id}-hint {id}-error\"></textarea>");
            html.Append($"<p id=\"{id}-error\" class=\"field-error\"></p></div>");
        }

        html.Append($"<p id=\"{id}-alert\" class=\"edit-dialog-alert\" role=\"alert\"></p><div class=\"edit-dialog-actions\">");
        html.Append($"<button type=\"button\" id=\"{id}-confirm\"{(danger ? " class=\"danger\"" : string.Empty)}>{E(confirm)}</button>");
        html.Append($"<button type=\"button\" id=\"{id}-reload\" hidden>{E(AdminConsoleCopy.Reload)}</button>");
        html.Append($"<button type=\"button\" id=\"{id}-cancel\" class=\"secondary\">{E(AdminReportCopy.Cancel)}</button>");
        html.Append("</div></div></dialog>");
        return html.ToString();
    }

    /// <summary>Every word the script may show.</summary>
    public static Dictionary<string, string> Copy() => new()
    {
        ["dismissing"] = AdminReportCopy.Dismissing,
        ["suspending"] = AdminConsoleCopy.Suspending,
        ["removing"] = AdminReportCopy.Removing,
        ["dismissed"] = AdminReportCopy.Dismissed,
        ["suspended"] = AdminReportCopy.Suspended,
        ["removed"] = AdminReportCopy.Removed,
        ["photoRemoved"] = AdminReportCopy.PhotoRemoved,
        ["changed"] = AdminReportCopy.Changed,
        ["review"] = AdminReportCopy.ReviewAgain,
        ["refused"] = AdminConsoleCopy.EditRefused,
        ["pageTooOld"] = AdminReportCopy.PageTooOld,
        ["unclear"] = AdminReportCopy.Unclear
    };
}
