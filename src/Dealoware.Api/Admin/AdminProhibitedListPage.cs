using System.Text;
using System.Text.Json;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Prohibited;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Admin;

/// <summary>
/// T23e (A5, task document 3.11): screen S-E4 "Prohibited list" at
/// <see cref="AdminSignedInPage.ProhibitedList"/>, in the nav after "Field checks", one call to the
/// signed-in shell (<see cref="AdminSignedInPage"/>), built as S-E2 and S-E3. It shows the categories
/// with their outcome and their words, then the words without a category, and drives the API
/// (<see cref="AdminProhibitedListEndpoints"/>) through its script (<see cref="ScriptPath"/>): add and
/// edit, each in a dialog with its own form for a word and for a category, and Delete (the intent, a
/// confirm dialog, then the delete with the intent's token). The dialogs are one each, filled from the
/// row, since the list can hold 1,000. Without JavaScript the page only reads: every control starts
/// hidden and the script shows it.
/// <para>
/// Every word and name is shown encoded, as text, never as markup. Nothing on the page is inline: the
/// shell's nonce, policy and anti-forgery token are the page's. The page's words travel as one JSON
/// object in an attribute, every one of them from <see cref="AdminProhibitedListCopy"/>.
/// </para>
/// </summary>
public static class AdminProhibitedListPage
{
    public const string ScriptPath = AdminSignedInPage.AssetPrefix + "/console-prohibited-list.js";

    private static string E(string? value) => AdminSignedOutPage.Encode(value);

    /// <summary>The id of a row's record on the page: the audit viewer links an entry to it.</summary>
    public static string RowId(Guid id) => "pl-" + id.ToString("D");

    public static async Task<IResult> RenderAsync(
        HttpContext http,
        AdminAntiForgeryService antiforgery,
        DealowareDbContext db,
        IFieldPolicy policy,
        CancellationToken cancellationToken)
    {
        var principal = AdminReadProjection.CoreOwnerFrom(http);
        var console = FieldResourceContext.ForSelfProfile(string.Empty);
        var readable = policy.Evaluate(principal, FieldClass.ProhibitedEntry, FieldAction.List, console);
        // The controls are written only where the field policy lets the Core owner write the list and read a version.
        var editable = readable
                       && policy.Evaluate(principal, FieldClass.ProhibitedEntry, FieldAction.Write, console)
                       && AdminReadProjection.CanReadEditToken(policy, principal);

        var html = new StringBuilder(65536);
        html.Append($"<p class=\"lede\">{E(AdminProhibitedListCopy.Lede)}</p>");
        html.Append($"<p id=\"pl-from-now-on\">{E(AdminProhibitedListCopy.FromNowOn)}</p>");
        if (readable)
        {
            var live = await AdminProhibitedListEndpoints.LiveAsync(db, cancellationToken);
            var categories = AdminProhibitedListEndpoints.Categories(live).ToList();
            html.Append($"<div id=\"pl-root\" class=\"prohibited-list\" data-api=\"{AdminProhibitedListEndpoints.BasePath}\" data-copy=\"{E(CopyJson())}\">");
            if (editable)
            {
                html.Append("<div id=\"pl-add\" class=\"record-actions\" hidden>");
                html.Append($"<button type=\"button\" id=\"pl-add-term\">{E(AdminProhibitedListCopy.AddWord)}</button>");
                html.Append($"<button type=\"button\" id=\"pl-add-category\" class=\"secondary\">{E(AdminProhibitedListCopy.AddCategory)}</button></div>");
            }

            foreach (var category in categories)
                html.Append(CategorySection(category, AdminProhibitedListEndpoints.WordsIn(live, category.Id).ToList(), editable));
            html.Append("<section id=\"pl-none\" class=\"pl-category\" aria-labelledby=\"pl-none-heading\">");
            html.Append($"<h2 id=\"pl-none-heading\">{E(AdminProhibitedListCopy.NoCategoryHeading)}</h2>");
            html.Append(Words("pl-none", category: null, AdminProhibitedListEndpoints.WordsIn(live, categoryId: null).ToList(), editable));
            html.Append("</section></div>");
            if (editable)
                html.Append(FormDialog(ProhibitedEntry.KindTerm, categories)).Append(FormDialog(ProhibitedEntry.KindCategory, categories)).Append(DeleteDialog());
        }

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavProhibitedList),
            Heading = AdminConsoleCopy.NavProhibitedList,
            Section = AdminConsoleSection.ProhibitedList,
            BodyHtml = html.ToString(),
            Scripts = editable ? [AdminSignedOutPage.DomScriptPath, ScriptPath] : [],
            // As S-E2: the note said a moment after a change has loaded the page anew keeps its space.
            ReservesLiveRegion = editable
        });
    }

    // ---- A category and its words ----

    private static string CategorySection(ProhibitedEntry category, IReadOnlyList<ProhibitedEntry> words, bool editable)
    {
        var id = RowId(category.Id);
        var html = new StringBuilder(8192);
        html.Append($"<section id=\"{id}\" class=\"pl-category pl-entry\" aria-labelledby=\"{id}-heading\"{(editable ? RowData(category) : string.Empty)}>");
        html.Append($"<h2 id=\"{id}-heading\" class=\"pl-text\">{E(category.Text)}</h2>");
        html.Append($"<p class=\"badges\"><span class=\"badge\">{E(AdminProhibitedListCopy.OutcomeName(category.Outcome!))}</span></p>");
        if (AdminProhibitedListCopy.PhotosOf(category) is { } photos)
            html.Append($"<p class=\"hint pl-photos\">{E(photos)}</p>");
        if (editable)
        {
            // A category the photo check uses is never deleted, so it offers no Delete.
            html.Append("<div class=\"record-actions pl-actions\" hidden>");
            html.Append(Actions(category, withDelete: !ProhibitedListStart.PhotoCheckCategories.Contains(category.Id)));
            html.Append("</div>");
        }

        html.Append(Words(id, category, words, editable));
        return html.Append("</section>").ToString();
    }

    private static string Words(string id, ProhibitedEntry? category, IReadOnlyList<ProhibitedEntry> words, bool editable)
    {
        if (words.Count == 0)
            return $"<p id=\"{id}-words\">{E(AdminProhibitedListCopy.NoWords)}</p>";

        var html = new StringBuilder(8192);
        html.Append($"<div class=\"table-wrap\" role=\"region\" aria-labelledby=\"{id}-heading\" tabindex=\"0\"><table id=\"{id}-words\" class=\"list\" aria-labelledby=\"{id}-heading\"><thead><tr>");
        html.Append($"<th scope=\"col\">{E(AdminProhibitedListCopy.Word)}</th><th scope=\"col\">{E(AdminProhibitedListCopy.Outcome)}</th>");
        if (editable)
            html.Append($"<th scope=\"col\"><span class=\"visually-hidden\">{E(AdminProhibitedListCopy.Actions)}</span></th>");
        html.Append("</tr></thead><tbody>");
        foreach (var word in words)
        {
            var outcome = AdminProhibitedListCopy.OutcomeName(AdminProhibitedListEndpoints.EffectiveOutcome(word, category));
            html.Append($"<tr id=\"{RowId(word.Id)}\" class=\"pl-entry\"{(editable ? RowData(word) : string.Empty)}><td class=\"pl-text\">{E(word.Text)}</td><td class=\"pl-outcome\">{E(outcome)}");
            if (word.Outcome is null)
                html.Append($" <span class=\"sub\">{E(AdminProhibitedListCopy.FromCategory)}</span>");
            html.Append("</td>");
            if (editable)
                html.Append($"<td><div class=\"row-actions pl-actions\" hidden>{Actions(word, withDelete: true)}</div></td>");
            html.Append("</tr>");
        }

        return html.Append("</tbody></table></div>").ToString();
    }

    /// <summary>What the script needs of a row: which it is, its edit token and its values; its text is in its <c>pl-text</c>.</summary>
    private static string RowData(ProhibitedEntry row)
        => $" data-id=\"{row.Id:D}\" data-etag=\"{E(AdminEditToken.ToHeader(AdminEditToken.For(row)))}\" data-kind=\"{row.Kind}\""
           + $" data-category=\"{row.CategoryId?.ToString("D")}\" data-outcome=\"{row.Outcome}\"";

    private static string Actions(ProhibitedEntry row, bool withDelete)
    {
        var label = $"<span class=\"visually-hidden\"> {E(row.Text)}</span>";
        var edit = $"<button type=\"button\" class=\"secondary pl-edit\">{E(AdminProhibitedListCopy.Edit)}{label}</button>";
        return withDelete ? edit + $"<button type=\"button\" class=\"secondary pl-delete\">{E(AdminProhibitedListCopy.Delete)}{label}</button>" : edit;
    }

    // ---- The dialogs ----

    /// <summary>The form of a word or of a category, for an add and for a change; each field has its label, its hint and its error line.</summary>
    private static string FormDialog(string kind, IReadOnlyList<ProhibitedEntry> categories)
    {
        var id = "pl-" + kind;
        var word = kind == ProhibitedEntry.KindTerm;
        var html = new StringBuilder(4096);
        html.Append($"<dialog id=\"{id}-dialog\" class=\"edit-dialog\" aria-modal=\"true\" aria-labelledby=\"{id}-title\"><div class=\"edit-dialog-inner\">");
        html.Append($"<h2 id=\"{id}-title\">{E(word ? AdminProhibitedListCopy.AddWord : AdminProhibitedListCopy.AddCategory)}</h2>");
        html.Append($"<form id=\"{id}-form\" class=\"edit\" autocomplete=\"off\" novalidate>");
        html.Append(Field(id + "-text", word ? AdminProhibitedListCopy.Word : AdminProhibitedListCopy.CategoryName,
            word ? AdminProhibitedListCopy.WordHint : AdminProhibitedListCopy.CategoryNameHint,
            (control, described) => $"<input type=\"text\" id=\"{control}\" data-key=\"text\" spellcheck=\"false\" aria-describedby=\"{described}\">"));
        if (word)
        {
            html.Append(Field(id + "-categoryId", AdminProhibitedListCopy.Category, hint: null, (control, described) =>
                $"<select id=\"{control}\" data-key=\"categoryId\" aria-describedby=\"{described}\">{Option(string.Empty, AdminProhibitedListCopy.NoCategory)}"
                + string.Concat(categories.Select(c => Option(c.Id.ToString("D"), c.Text))) + "</select>"));
        }

        html.Append(Field(id + "-outcome", AdminProhibitedListCopy.Outcome, word ? null : AdminProhibitedListCopy.CategoryOutcomeHint, (control, described) =>
            $"<select id=\"{control}\" data-key=\"outcome\" aria-describedby=\"{described}\">"
            + (word ? Option(string.Empty, AdminProhibitedListCopy.ItsCategorys) : string.Empty)
            + Option(ProhibitedOutcome.Hold, AdminProhibitedListCopy.Hold) + Option(ProhibitedOutcome.Block, AdminProhibitedListCopy.Block) + "</select>"));
        html.Append($"<p id=\"{id}-error\" class=\"edit-dialog-alert\" role=\"alert\"></p><div class=\"edit-dialog-actions\">");
        html.Append($"<button type=\"submit\" class=\"pl-save\">{E(AdminProhibitedListCopy.Save)}</button>");
        html.Append($"<button type=\"button\" class=\"secondary pl-cancel\">{E(AdminProhibitedListCopy.Cancel)}</button>");
        return html.Append("</div></form></div></dialog>").ToString();
    }

    private static string Option(string value, string label) => $"<option value=\"{value}\">{E(label)}</option>";

    private static string Field(string id, string label, string? hint, Func<string, string, string> control)
        => $"<div class=\"edit-field\"><label for=\"{id}\">{E(label)}</label>"
           + (hint is null ? string.Empty : $"<p id=\"{id}-hint\" class=\"hint\">{E(hint)}</p>")
           + control(id, hint is null ? $"{id}-error" : $"{id}-hint {id}-error")
           + $"<p id=\"{id}-error\" class=\"field-error\"></p></div>";

    private static string DeleteDialog()
        => "<dialog id=\"pl-delete-dialog\" class=\"edit-dialog delete-dialog\" aria-modal=\"true\" aria-labelledby=\"pl-delete-title\" aria-describedby=\"pl-delete-body\">"
           + $"<div class=\"edit-dialog-inner\"><h2 id=\"pl-delete-title\">{E(AdminProhibitedListCopy.DeleteTitle)}</h2>"
           + "<p id=\"pl-delete-text\" class=\"delete-id pl-text\"></p>"
           + $"<p id=\"pl-delete-body\">{E(AdminProhibitedListCopy.DeleteBody)}</p>"
           + "<p id=\"pl-delete-error\" class=\"edit-dialog-alert\" role=\"alert\"></p>"
           + "<div class=\"edit-dialog-actions\">"
           + $"<button type=\"button\" id=\"pl-delete-confirm\" class=\"danger\">{E(AdminProhibitedListCopy.Delete)}</button>"
           + $"<button type=\"button\" id=\"pl-delete-cancel\" class=\"secondary\">{E(AdminProhibitedListCopy.Cancel)}</button>"
           + "</div></div></dialog>";

    /// <summary>Every word the script may show.</summary>
    public static Dictionary<string, string> Copy() => new()
    {
        ["addTerm"] = AdminProhibitedListCopy.AddWord,
        ["addCategory"] = AdminProhibitedListCopy.AddCategory,
        ["editTerm"] = AdminProhibitedListCopy.EditWord,
        ["editCategory"] = AdminProhibitedListCopy.EditCategory,
        ["saving"] = AdminProhibitedListCopy.Saving,
        ["deleting"] = AdminProhibitedListCopy.Deleting,
        ["added"] = AdminProhibitedListCopy.Added,
        ["saved"] = AdminProhibitedListCopy.Saved,
        ["deleted"] = AdminProhibitedListCopy.Deleted,
        ["notSaved"] = AdminProhibitedListCopy.NotSaved,
        ["refused"] = AdminProhibitedListCopy.Refused,
        ["retry"] = AdminProhibitedListCopy.Retry,
        ["gone"] = AdminProhibitedListCopy.Gone,
        ["conflict"] = AdminEditCopy.Conflict,
        ["tokenRefused"] = AdminProhibitedListCopy.TokenRefused
    };

    private static string CopyJson() => JsonSerializer.Serialize(Copy());
}
