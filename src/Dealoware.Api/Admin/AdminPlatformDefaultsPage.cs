using System.Globalization;
using System.Text;
using System.Text.Json;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Admin;

/// <summary>
/// T63c (A8, E5.9, task document 2.5, 3.1): screen S-E2 "Default strategies" at
/// <see cref="AdminSignedInPage.DefaultStrategies"/>, in the nav after "Engine settings", one call
/// to the signed-in shell (<see cref="AdminSignedInPage"/>), as S-E1 is mapped. It lists every
/// platform default strategy not deleted, by type, the one in use first, each a record of its
/// own with its edit token, and drives the API (<see cref="AdminPlatformDefaultsEndpoints"/>)
/// through its script (<see cref="ScriptPath"/>): Add (a create, not in use), Edit (a change of the
/// text and the fixed guardrails), "Use for its type" (the in-use choice) and Delete (the intent,
/// a confirm dialog, then the delete with the intent's token). Without JavaScript the page only
/// reads: every control starts hidden and the script shows it.
/// <para>
/// Every text the operator wrote (a name, the guidance, an accepted term) is shown back encoded,
/// as text, never as markup; the guidance keeps its line breaks. Nothing on the page is inline:
/// the shell's nonce, policy and anti-forgery token are the page's. The page's words travel as one
/// JSON object in an attribute, every one of them from <see cref="AdminPlatformDefaultsCopy"/>.
/// </para>
/// </summary>
public static class AdminPlatformDefaultsPage
{
    public const string ScriptPath = AdminSignedInPage.AssetPrefix + "/console-platform-defaults.js";

    private static string E(string? value) => AdminSignedOutPage.Encode(value);

    /// <summary>The id of a row's record on the page: the audit viewer links an entry to it.</summary>
    public static string RowId(Guid id) => "pd-" + id.ToString("D");

    public static async Task<IResult> RenderAsync(
        HttpContext http,
        AdminAntiForgeryService antiforgery,
        DealowareDbContext db,
        IFieldPolicy policy,
        CancellationToken cancellationToken)
    {
        var principal = AdminReadProjection.CoreOwnerFrom(http);
        var rows = await AdminPlatformDefaultsEndpoints.LiveRowsAsync(db, cancellationToken);
        var editable = Editable(policy, principal);

        var html = new StringBuilder(16384);
        html.Append($"<p class=\"lede\">{E(AdminPlatformDefaultsCopy.Lede)}</p>");
        html.Append($"<div id=\"pd-root\" class=\"platform-defaults\" data-api=\"{AdminPlatformDefaultsEndpoints.BasePath}\" data-copy=\"{E(CopyJson())}\">");
        if (editable)
            html.Append(CreateSection());

        foreach (var type in NegotiationTypes.All)
        {
            html.Append($"<section class=\"pd-type\" aria-labelledby=\"pd-type-{type}\">");
            html.Append($"<h2 id=\"pd-type-{type}\">{E(AdminPlatformDefaultsCopy.TypeHeading(type))}</h2>");
            foreach (var row in rows.Where(r => r.NegotiationType == type))
                html.Append(Record(AdminPlatformDefaultsEndpoints.Detail(row, policy, principal), row, editable));
            html.Append("</section>");
        }

        html.Append("</div>");
        if (editable)
            html.Append(DeleteDialog());

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavDefaultStrategies),
            Heading = AdminConsoleCopy.NavDefaultStrategies,
            Section = AdminConsoleSection.DefaultStrategies,
            BodyHtml = html.ToString(),
            Scripts = editable ? [AdminSignedOutPage.DomScriptPath, ScriptPath] : [],
            // The note console-platform-defaults.js says a moment after a change has loaded the page
            // anew: its space is kept, so the list does not move (the owner's answer of 25 December
            // 2026). Without the controls no script says anything, so no space is kept.
            ReservesLiveRegion = editable
        });
    }

    /// <summary>The controls are written only where the field policy lets the Core owner write both classes and read the version.</summary>
    private static bool Editable(IFieldPolicy policy, FieldPrincipal principal)
    {
        var console = FieldResourceContext.ForSelfProfile(string.Empty);
        return policy.Evaluate(principal, FieldClass.PlatformDefaultStrategy, FieldAction.Write, console)
               && policy.Evaluate(principal, FieldClass.PlatformDefaultGuidance, FieldAction.Write, console)
               && AdminReadProjection.CanReadEditToken(policy, principal);
    }

    // ---- One row ----

    private static string Record(AdminReadEndpoints.Detail detail, PlatformDefaultStrategy row, bool editable)
    {
        var dto = detail.Dto;
        var id = RowId(row.Id);
        var shown = dto.ContainsKey("type");
        var name = shown && row.Name is { Length: > 0 } ? row.Name : AdminPlatformDefaultsCopy.NoName;
        var html = new StringBuilder(4096);
        html.Append($"<section id=\"{id}\" class=\"pd-record\" aria-labelledby=\"{id}-heading\" data-id=\"{row.Id:D}\"");
        if (editable && detail.EditToken is not null)
            html.Append($" data-etag=\"{E(AdminEditToken.ToHeader(detail.EditToken))}\"");
        html.Append('>');
        html.Append($"<h3 id=\"{id}-heading\" class=\"pd-name\">{E(name)}</h3>");

        if (shown)
        {
            html.Append("<p class=\"badges\">");
            html.Append(row.InUse
                ? $"<span class=\"badge badge-in-use\">{E(AdminPlatformDefaultsCopy.InUse)}</span>"
                : $"<span class=\"badge\">{E(AdminPlatformDefaultsCopy.NotInUse)}</span>");
            if (row.IsBuiltIn)
                html.Append($" <span class=\"badge\">{E(AdminPlatformDefaultsCopy.BuiltIn)}</span>");
            html.Append("</p>");
        }

        html.Append($"<dl id=\"{id}-details\" class=\"details\">");
        if (shown)
        {
            Item(html, AdminPlatformDefaultsCopy.MaxRounds,
                E(row.MaxRounds is { } rounds ? rounds.ToString(CultureInfo.InvariantCulture) : AdminPlatformDefaultsCopy.NoLimit));
            Item(html, AdminPlatformDefaultsCopy.EndsAfter, E(AdminPlatformDefaultsCopy.Minutes(row.EndsAfterMinutes)));
            var terms = AcceptedTerms.FromStored(row.AcceptedTermsJson).Entries;
            Item(html, AdminPlatformDefaultsCopy.AcceptedTerms, terms.Count == 0
                ? E(AdminPlatformDefaultsCopy.NoTerms)
                : "<ul class=\"entities\">" + string.Concat(terms.Select(t => $"<li><span class=\"free-text\">{E(t)}</span></li>")) + "</ul>");
            Item(html, AdminPlatformDefaultsCopy.StricterAfterDeal, E(row.StricterAfterDeal ? AdminPlatformDefaultsCopy.Yes : AdminPlatformDefaultsCopy.No));
            Item(html, AdminPlatformDefaultsCopy.Accepts, E(AdminPlatformDefaultsCopy.AcceptsAlwaysWait));
        }

        if (dto.ContainsKey("strategyBody"))
        {
            Item(html, AdminPlatformDefaultsCopy.Guidance, row.StrategyBody is { Length: > 0 } body
                ? $"<span class=\"free-text pd-guidance\">{E(body)}</span>"
                : E(AdminPlatformDefaultsCopy.NoGuidance));
        }

        if (dto.TryGetValue("version", out var version))
            Item(html, AdminPlatformDefaultsCopy.Version, E(Convert.ToString(version, CultureInfo.InvariantCulture)));
        if (dto.TryGetValue("updatedAt", out var updated) && updated is DateTimeOffset at)
            Item(html, AdminPlatformDefaultsCopy.Updated, AdminListPages.TimeHtml(at));
        html.Append("</dl>");

        if (editable && shown && detail.EditToken is not null)
        {
            var label = $"<span class=\"visually-hidden\"> {E(name)}</span>";
            html.Append($"<div id=\"{id}-actions\" class=\"record-actions pd-actions\" hidden>");
            html.Append($"<button type=\"button\" class=\"pd-edit\" aria-expanded=\"false\" aria-controls=\"{id}-form\">{E(AdminPlatformDefaultsCopy.Edit)}{label}</button>");
            if (!row.InUse)
            {
                html.Append($"<button type=\"button\" class=\"secondary pd-use\">{E(AdminPlatformDefaultsCopy.Use)}{label}</button>");
                html.Append($"<button type=\"button\" class=\"secondary pd-delete\">{E(AdminPlatformDefaultsCopy.Delete)}{label}</button>");
            }

            html.Append("</div>");
            html.Append(Form(id + "-form", id, row, create: false));
        }

        html.Append("</section>");
        return html.ToString();
    }

    private static void Item(StringBuilder html, string term, string valueHtml)
        => html.Append($"<div class=\"detail\"><dt>{E(term)}</dt><dd>{valueHtml}</dd></div>");

    // ---- The forms: a row's change, and the create ----

    /// <summary>
    /// A form of the text and the fixed guardrails, filled with <paramref name="row"/>'s values
    /// (none for the create, but the built-ins' end time and rounds), each field with its label, its
    /// hint and its error line, which the field names in <c>aria-describedby</c>.
    /// </summary>
    private static string Form(string formId, string prefix, PlatformDefaultStrategy? row, bool create)
    {
        var html = new StringBuilder(4096);
        html.Append($"<form id=\"{formId}\" class=\"edit edit-form pd-form\" autocomplete=\"off\" novalidate hidden>");
        if (create)
        {
            html.Append(Field(prefix, "type", AdminPlatformDefaultsCopy.Type, AdminPlatformDefaultsCopy.TypeHint,
                (control, described) =>
                {
                    var options = string.Concat(NegotiationTypes.All.Select(t => $"<option value=\"{t}\">{E(AdminPlatformDefaultsCopy.TypeHeading(t))}</option>"));
                    return $"<select id=\"{control}\" data-key=\"type\" aria-describedby=\"{described}\">{options}</select>";
                }));
        }

        html.Append(Field(prefix, "name", AdminPlatformDefaultsCopy.Name, AdminPlatformDefaultsCopy.NameHint,
            (control, described) => $"<input type=\"text\" id=\"{control}\" data-key=\"name\" maxlength=\"{StrategyRules.NameMax}\" spellcheck=\"false\" aria-describedby=\"{described}\" value=\"{E(row?.Name)}\">"));
        html.Append(Field(prefix, "strategyBody", AdminPlatformDefaultsCopy.Guidance, AdminPlatformDefaultsCopy.GuidanceHint,
            (control, described) => $"<textarea id=\"{control}\" data-key=\"strategyBody\" rows=\"8\" maxlength=\"{StrategyRules.BodyMax}\" aria-describedby=\"{described}\">{E(row?.StrategyBody)}</textarea>"));
        var rounds = row is null ? PlatformDefaultBuiltIns.MaxRounds : row.MaxRounds;
        html.Append(Field(prefix, "maxRounds", AdminPlatformDefaultsCopy.MaxRounds, AdminPlatformDefaultsCopy.MaxRoundsHint,
            (control, described) => $"<input type=\"text\" id=\"{control}\" data-key=\"maxRounds\" data-number inputmode=\"numeric\" maxlength=\"3\" spellcheck=\"false\" aria-describedby=\"{described}\" value=\"{rounds?.ToString(CultureInfo.InvariantCulture)}\">"));
        var minutes = row?.EndsAfterMinutes ?? PlatformDefaultBuiltIns.EndsAfterMinutes;
        html.Append(Field(prefix, "endsAfterMinutes", AdminPlatformDefaultsCopy.EndsAfter, AdminPlatformDefaultsCopy.EndsAfterHint,
            (control, described) => $"<input type=\"text\" id=\"{control}\" data-key=\"endsAfterMinutes\" data-number inputmode=\"numeric\" maxlength=\"6\" spellcheck=\"false\" aria-describedby=\"{described}\" value=\"{minutes.ToString(CultureInfo.InvariantCulture)}\">"));
        IReadOnlyList<string> terms = row is null ? [] : AcceptedTerms.FromStored(row.AcceptedTermsJson).Entries;
        html.Append(Field(prefix, "acceptedTerms", AdminPlatformDefaultsCopy.AcceptedTerms, AdminPlatformDefaultsCopy.AcceptedTermsHint,
            (control, described) => $"<textarea id=\"{control}\" data-key=\"acceptedTerms\" data-lines rows=\"3\" aria-describedby=\"{described}\">{E(string.Join("\n", terms))}</textarea>"));
        var stricter = row?.StricterAfterDeal == true ? " checked" : string.Empty;
        html.Append($"<div class=\"edit-field check\"><input type=\"checkbox\" id=\"{prefix}-stricterAfterDeal\" data-key=\"stricterAfterDeal\" aria-describedby=\"{prefix}-stricterAfterDeal-error\"{stricter}>");
        html.Append($"<label for=\"{prefix}-stricterAfterDeal\">{E(AdminPlatformDefaultsCopy.StricterAfterDeal)}</label>");
        html.Append($"<p id=\"{prefix}-stricterAfterDeal-error\" class=\"field-error\"></p></div>");

        html.Append($"<p id=\"{prefix}-form-error\" class=\"field-error\"></p>");
        html.Append("<div class=\"edit-buttons\">");
        html.Append($"<button type=\"submit\" class=\"pd-save\">{E(create ? AdminPlatformDefaultsCopy.Add : AdminPlatformDefaultsCopy.Save)}</button>");
        html.Append($"<button type=\"button\" class=\"secondary pd-cancel\">{E(AdminPlatformDefaultsCopy.Cancel)}</button>");
        html.Append("</div></form>");
        return html.ToString();
    }

    private static string Field(string prefix, string key, string label, string hint, Func<string, string, string> control)
    {
        var id = $"{prefix}-{key}";
        return $"<div class=\"edit-field\"><label for=\"{id}\">{E(label)}</label>"
               + $"<p id=\"{id}-hint\" class=\"hint\">{E(hint)}</p>"
               + control(id, $"{id}-hint {id}-error")
               + $"<p id=\"{id}-error\" class=\"field-error\"></p></div>";
    }

    private static string CreateSection()
        => "<section id=\"pd-create\" class=\"pd-create\" aria-labelledby=\"pd-create-heading\" hidden>"
           + $"<h2 id=\"pd-create-heading\">{E(AdminPlatformDefaultsCopy.AddHeading)}</h2>"
           + $"<div class=\"record-actions\"><button type=\"button\" id=\"pd-create-open\" aria-expanded=\"false\" aria-controls=\"pd-new-form\">{E(AdminPlatformDefaultsCopy.AddHeading)}</button></div>"
           + Form("pd-new-form", "pd-new", null, create: true)
           + "</section>";

    private static string DeleteDialog()
        => "<dialog id=\"pd-delete-dialog\" class=\"edit-dialog delete-dialog\" aria-modal=\"true\" aria-labelledby=\"pd-delete-title\" aria-describedby=\"pd-delete-body\">"
           + $"<div class=\"edit-dialog-inner\"><h2 id=\"pd-delete-title\">{E(AdminPlatformDefaultsCopy.DeleteTitle)}</h2>"
           + "<p id=\"pd-delete-name\" class=\"delete-id\"></p>"
           + $"<p id=\"pd-delete-body\">{E(AdminPlatformDefaultsCopy.DeleteBody)}</p>"
           + "<p id=\"pd-delete-error\" class=\"edit-dialog-alert\"></p>"
           + "<div class=\"edit-dialog-actions\">"
           + $"<button type=\"button\" id=\"pd-delete-confirm\" class=\"danger\">{E(AdminPlatformDefaultsCopy.Delete)}</button>"
           + $"<button type=\"button\" id=\"pd-delete-cancel\" class=\"secondary\">{E(AdminPlatformDefaultsCopy.Cancel)}</button>"
           + "</div></div></dialog>";

    /// <summary>Every word the script may show.</summary>
    public static Dictionary<string, string> Copy() => new()
    {
        ["saving"] = AdminPlatformDefaultsCopy.Saving,
        ["adding"] = AdminPlatformDefaultsCopy.Adding,
        ["deleting"] = AdminPlatformDefaultsCopy.Deleting,
        ["saved"] = AdminPlatformDefaultsCopy.Saved,
        ["added"] = AdminPlatformDefaultsCopy.Added,
        ["chosen"] = AdminPlatformDefaultsCopy.Chosen,
        ["deleted"] = AdminPlatformDefaultsCopy.Deleted,
        ["notSaved"] = AdminPlatformDefaultsCopy.NotSaved,
        ["refused"] = AdminPlatformDefaultsCopy.Refused,
        ["retry"] = AdminPlatformDefaultsCopy.Retry,
        ["gone"] = AdminPlatformDefaultsCopy.Gone,
        ["conflict"] = AdminEditCopy.Conflict,
        ["tokenRefused"] = AdminPlatformDefaultsCopy.TokenRefused,
        ["changed"] = AdminDeleteCopy.Changed,
        ["noChanges"] = AdminEditCopy.NoChanges
    };

    private static string CopyJson() => JsonSerializer.Serialize(Copy());
}
