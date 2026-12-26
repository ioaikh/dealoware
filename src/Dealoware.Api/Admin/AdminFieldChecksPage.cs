using System.Text;
using System.Text.Json;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T61 (A6, E1.8, task document 3.3): screen S-E3 "Field checks" at
/// <see cref="AdminSignedInPage.FieldChecks"/>, in the nav after "Default strategies", one call to
/// the signed-in shell (<see cref="AdminSignedInPage"/>), built as S-E2. It shows whether each outside
/// service is on, the chain of each kind of field with its end rule, the accepted intents, the two
/// word lists and the queue of proposed words, and drives the API
/// (<see cref="AdminFieldChecksEndpoints"/>) through its script (<see cref="ScriptPath"/>): a chain's
/// Edit (one PUT), Add a word, an entry's Delete (a confirm dialog first), and a proposal's Approve
/// and Reject. Without JavaScript the page only reads: every control starts hidden and the script
/// shows it.
/// <para>
/// Every word of a list is shown encoded, as text, never as markup. Nothing on the page is inline:
/// the shell's nonce, policy and anti-forgery token are the page's. The page's words travel as one
/// JSON object in an attribute, every one of them from <see cref="AdminFieldChecksCopy"/>.
/// </para>
/// </summary>
public static class AdminFieldChecksPage
{
    public const string ScriptPath = AdminSignedInPage.AssetPrefix + "/console-field-checks.js";

    private static string E(string? value) => AdminSignedOutPage.Encode(value);

    /// <summary>The id of a chain's, an entry's or a proposal's record on the page: the audit viewer links to it.</summary>
    public static string RowId(Guid id) => "fc-" + id.ToString("D");

    public static async Task<IResult> RenderAsync(
        HttpContext http,
        AdminAntiForgeryService antiforgery,
        DealowareDbContext db,
        IFieldPolicy policy,
        CancellationToken cancellationToken)
    {
        var principal = AdminReadProjection.CoreOwnerFrom(http);
        var console = FieldResourceContext.ForSelfProfile(string.Empty);
        var readable = policy.Evaluate(principal, FieldClass.FieldCheckSetup, FieldAction.Read, console);
        // The controls are written only where the field policy lets the Core owner write the setup and read a version.
        var editable = readable
                       && policy.Evaluate(principal, FieldClass.FieldCheckSetup, FieldAction.Write, console)
                       && AdminReadProjection.CanReadEditToken(policy, principal);

        var html = new StringBuilder(32768);
        html.Append($"<p class=\"lede\">{E(AdminFieldChecksCopy.Lede)}</p>");
        if (readable)
        {
            var outside = await AdminFieldChecksEndpoints.OutsideAsync(db, http.RequestServices, cancellationToken);
            var chains = await AdminFieldChecksEndpoints.ChainsAsync(db, cancellationToken);
            var terms = await AdminFieldChecksEndpoints.Terms(db, kind: null, list: null).ToListAsync(cancellationToken);
            var proposals = await AdminFieldChecksEndpoints.Pending(db).ToListAsync(cancellationToken);
            var asks = outside.Any(a => a.State == AdminFieldChecksEndpoints.Ready);

            html.Append($"<div id=\"fc-root\" class=\"field-checks\" data-api=\"{AdminFieldChecksEndpoints.BasePath}\" data-copy=\"{E(CopyJson())}\">");
            html.Append(OutsideSection(outside));
            html.Append($"<section id=\"fc-chains\" class=\"fc-section\" aria-labelledby=\"fc-chains-heading\"><h2 id=\"fc-chains-heading\">{E(AdminFieldChecksCopy.ChainsHeading)}</h2>");
            foreach (var chain in chains)
                html.Append(Chain(chain, asks, editable));
            html.Append("</section>");
            html.Append(TermsSection(terms, editable));
            html.Append(QueueSection(proposals, editable));
            html.Append("</div>");
            if (editable)
                html.Append(DeleteDialog());
        }

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavFieldChecks),
            Heading = AdminConsoleCopy.NavFieldChecks,
            Section = AdminConsoleSection.FieldChecks,
            BodyHtml = html.ToString(),
            Scripts = editable ? [AdminSignedOutPage.DomScriptPath, ScriptPath] : [],
            // As S-E2: the note said a moment after a change has loaded the page anew keeps its space.
            ReservesLiveRegion = editable
        });
    }

    // ---- The outside services ----

    private static string OutsideSection(IReadOnlyList<(string Name, string State)> outside)
    {
        var html = new StringBuilder(1024);
        html.Append($"<section id=\"fc-outside\" class=\"fc-section\" aria-labelledby=\"fc-outside-heading\"><h2 id=\"fc-outside-heading\">{E(AdminFieldChecksCopy.OutsideHeading)}</h2>");
        html.Append("<dl class=\"details\">");
        foreach (var (name, state) in outside)
        {
            var sentence = state switch
            {
                AdminFieldChecksEndpoints.Ready => AdminFieldChecksCopy.OutsideOn,
                AdminFieldChecksEndpoints.NoKey => AdminFieldChecksCopy.OutsideNoKey,
                _ => AdminFieldChecksCopy.OutsideOff
            };
            html.Append($"<div class=\"detail\"><dt>{E(AdminFieldChecksCopy.AdapterName(name))}</dt><dd id=\"fc-outside-{name}\" data-state=\"{state}\">{E(sentence)}</dd></div>");
        }

        html.Append("</dl>");
        html.Append($"<p><a href=\"{AdminSignedInPage.EngineSettings}#{AdminEngineSettingsPage.FieldChecksHeadingId}\">{E(AdminFieldChecksCopy.OutsideLinkText)}</a></p>");
        html.Append("</section>");
        return html.ToString();
    }

    // ---- One kind's chain ----

    private static string Chain(AdminFieldChecksEndpoints.ChainInForce chain, bool asksOutside, bool editable)
    {
        var id = RowId(chain.Row.Id);
        var kind = chain.Row.Kind;
        var name = AdminFieldChecksCopy.KindName(kind);
        var html = new StringBuilder(4096);
        html.Append($"<section id=\"{id}\" class=\"fc-chain\" aria-labelledby=\"{id}-heading\" data-kind=\"{E(kind)}\"");
        if (editable)
            html.Append($" data-etag=\"{E(AdminEditToken.ToHeader(AdminEditToken.For(chain.Row)))}\"");
        html.Append('>');
        html.Append($"<h3 id=\"{id}-heading\">{E(name)}</h3>");
        html.Append($"<p class=\"badges\"><span class=\"badge\">{E(chain.Stored ? AdminFieldChecksCopy.Changed : AdminFieldChecksCopy.StartingSetup)}</span></p>");
        if (!chain.Readable)
            html.Append($"<p class=\"hint fc-unreadable\">{E(AdminFieldChecksCopy.Unreadable)}</p>");

        html.Append("<dl class=\"details\">");
        html.Append($"<div class=\"detail\"><dt>{E(AdminFieldChecksCopy.Steps)}</dt><dd><ol class=\"fc-steps\">");
        foreach (var step in chain.Steps)
            html.Append($"<li>{E(AdminFieldChecksCopy.AdapterName(step.Adapter))} <span class=\"sub\">{E(AdminFieldChecksCopy.StepMoves(step))}</span></li>");
        html.Append("</ol></dd></div>");
        html.Append($"<div class=\"detail\"><dt>{E(AdminFieldChecksCopy.EndRule)}</dt><dd class=\"fc-end-rule\">{E(AdminFieldChecksCopy.EndRuleName(chain.EndRule))}</dd></div>");
        if (chain.Stored)
            html.Append($"<div class=\"detail\"><dt>{E(AdminFieldChecksCopy.Updated)}</dt><dd>{AdminListPages.TimeHtml(chain.Row.UpdatedAt)}</dd></div>");
        html.Append("</dl>");
        if (asksOutside && chain.EndRule == FieldCheckEndRules.Allow)
            html.Append($"<p class=\"hint fc-unchecked\">{E(AdminFieldChecksCopy.Unchecked)}</p>");

        if (editable)
        {
            html.Append("<div class=\"record-actions fc-actions\" hidden>");
            html.Append($"<button type=\"button\" class=\"fc-edit\" aria-expanded=\"false\" aria-controls=\"{id}-form\">{E(AdminFieldChecksCopy.Edit)}<span class=\"visually-hidden\"> {E(name)}</span></button></div>");
            html.Append(ChainForm(id, chain));
        }

        html.Append("</section>");
        return html.ToString();
    }

    /// <summary>
    /// The form of a chain, filled with the one in force: five steps, each its check (or none) and
    /// what follows its three answers, and the end rule. The steps share one hint and one error line.
    /// </summary>
    private static string ChainForm(string id, AdminFieldChecksEndpoints.ChainInForce chain)
    {
        var html = new StringBuilder(4096);
        var stepsDescribed = $"{id}-steps-hint {id}-steps-error";
        html.Append($"<form id=\"{id}-form\" class=\"edit edit-form fc-form\" autocomplete=\"off\" novalidate hidden>");
        html.Append($"<p id=\"{id}-steps-hint\" class=\"hint\">{E(AdminFieldChecksCopy.StepsHint)}</p>");
        for (var i = 0; i < FieldCheckChain.MaxSteps; i++)
        {
            var step = i < chain.Steps.Count ? chain.Steps[i] : null;
            var n = $"{id}-step{i + 1}";
            html.Append($"<fieldset class=\"fc-step\"><legend>{E(AdminFieldChecksCopy.StepLabel(i + 1))}</legend>");
            html.Append($"<div class=\"edit-field\"><label for=\"{n}-adapter\">{E(AdminFieldChecksCopy.Check)}</label>");
            html.Append($"<select id=\"{n}-adapter\" data-step=\"adapter\" aria-describedby=\"{stepsDescribed}\"><option value=\"\">{E(AdminFieldChecksCopy.NoStep)}</option>");
            foreach (var adapter in FieldCheckAdapters.All)
                html.Append(Option(adapter, AdminFieldChecksCopy.AdapterName(adapter), step?.Adapter));
            html.Append("</select></div>");
            var starting = FieldCheckChain.StartingSteps[0];
            html.Append(Move(n, "onAllow", AdminFieldChecksCopy.OnAllow, step?.OnAllow ?? starting.OnAllow));
            html.Append(Move(n, "onDeny", AdminFieldChecksCopy.OnDeny, step?.OnDeny ?? starting.OnDeny));
            html.Append(Move(n, "onUnsure", AdminFieldChecksCopy.OnUnsure, step?.OnUnsure ?? starting.OnUnsure));
            html.Append("</fieldset>");
        }

        html.Append($"<p id=\"{id}-steps-error\" class=\"field-error\"></p>");
        html.Append($"<div class=\"edit-field\"><label for=\"{id}-endRule\">{E(AdminFieldChecksCopy.EndRule)}</label>");
        html.Append($"<p id=\"{id}-endRule-hint\" class=\"hint\">{E(AdminFieldChecksCopy.EndRuleHint)}</p>");
        html.Append($"<select id=\"{id}-endRule\" data-key=\"endRule\" aria-describedby=\"{id}-endRule-hint {id}-endRule-error\">");
        foreach (var rule in FieldCheckEndRules.All)
            html.Append(Option(rule, AdminFieldChecksCopy.EndRuleName(rule), chain.EndRule));
        html.Append($"</select><p id=\"{id}-endRule-error\" class=\"field-error\"></p></div>");
        html.Append(Buttons(AdminFieldChecksCopy.Save));
        html.Append("</form>");
        return html.ToString();
    }

    private static string Move(string step, string answer, string label, string move)
        => $"<div class=\"edit-field\"><label for=\"{step}-{answer}\">{E(label)}</label><select id=\"{step}-{answer}\" data-step=\"{answer}\">"
           + Option(FieldCheckMoves.Stop, AdminFieldChecksCopy.StopOption, move)
           + Option(FieldCheckMoves.Next, AdminFieldChecksCopy.NextOption, move)
           + "</select></div>";

    private static string Option(string value, string label, string? chosen)
        => $"<option value=\"{E(value)}\"{(value == chosen ? " selected" : string.Empty)}>{E(label)}</option>";

    private static string Buttons(string submit)
        => "<p class=\"field-error fc-form-error\"></p><div class=\"edit-buttons\">"
           + $"<button type=\"submit\" class=\"fc-save\">{E(submit)}</button>"
           + $"<button type=\"button\" class=\"secondary fc-cancel\">{E(AdminFieldChecksCopy.Cancel)}</button></div>";

    // ---- The word lists ----

    private static string TermsSection(IReadOnlyList<FieldCheckTerm> terms, bool editable)
    {
        var html = new StringBuilder(16384);
        html.Append($"<section id=\"fc-terms\" class=\"fc-section\" aria-labelledby=\"fc-terms-heading\"><h2 id=\"fc-terms-heading\">{E(AdminFieldChecksCopy.TermsHeading)}</h2>");
        html.Append($"<p class=\"lede\">{E(AdminFieldChecksCopy.TermsLede)}</p>");
        if (editable)
            html.Append(AddForm());
        html.Append(TermList(FieldTermLists.Refuse, AdminFieldChecksCopy.NoRefused, terms, editable));
        html.Append(TermList(FieldTermLists.Accept, AdminFieldChecksCopy.NoAccepted, terms, editable));

        html.Append($"<h3 id=\"fc-intents-heading\">{E(AdminFieldChecksCopy.IntentsHeading)}</h3><p>{E(AdminFieldChecksCopy.IntentsLede)}</p>");
        html.Append("<ul id=\"fc-intents\" class=\"fc-intents\" aria-labelledby=\"fc-intents-heading\">");
        foreach (var intent in IntentComplement.GetAllIntents())
            html.Append($"<li>{E(intent)}</li>");
        html.Append("</ul></section>");
        return html.ToString();
    }

    private static string AddForm()
    {
        const string id = "fc-new";
        var html = new StringBuilder(2048);
        html.Append("<div id=\"fc-add\" hidden>");
        html.Append($"<div class=\"record-actions\"><button type=\"button\" id=\"fc-add-open\" aria-expanded=\"false\" aria-controls=\"{id}-form\">{E(AdminFieldChecksCopy.AddHeading)}</button></div>");
        html.Append($"<form id=\"{id}-form\" class=\"edit edit-form fc-form\" aria-label=\"{E(AdminFieldChecksCopy.AddHeading)}\" autocomplete=\"off\" novalidate hidden>");
        html.Append($"<div class=\"edit-field\"><label for=\"{id}-term\">{E(AdminFieldChecksCopy.Word)}</label><p id=\"{id}-term-hint\" class=\"hint\">{E(AdminFieldChecksCopy.WordHint)}</p>");
        html.Append($"<input type=\"text\" id=\"{id}-term\" data-key=\"term\" spellcheck=\"false\" aria-describedby=\"{id}-term-hint {id}-term-error\"><p id=\"{id}-term-error\" class=\"field-error\"></p></div>");
        html.Append($"<div class=\"edit-field\"><label for=\"{id}-list\">{E(AdminFieldChecksCopy.List)}</label><select id=\"{id}-list\" data-key=\"list\" aria-describedby=\"{id}-list-error\">");
        html.Append(Option(FieldTermLists.Refuse, AdminFieldChecksCopy.ListName(FieldTermLists.Refuse), FieldTermLists.Refuse));
        html.Append(Option(FieldTermLists.Accept, AdminFieldChecksCopy.ListName(FieldTermLists.Accept), FieldTermLists.Refuse));
        html.Append($"</select><p id=\"{id}-list-error\" class=\"field-error\"></p></div>");
        html.Append($"<div class=\"edit-field\"><label for=\"{id}-kind\">{E(AdminFieldChecksCopy.Kind)}</label><select id=\"{id}-kind\" data-key=\"kind\" aria-describedby=\"{id}-kind-error\">");
        foreach (var kind in FieldKinds.All.Prepend(FieldKinds.Every))
            html.Append(Option(kind, AdminFieldChecksCopy.KindName(kind), FieldKinds.Every));
        html.Append($"</select><p id=\"{id}-kind-error\" class=\"field-error\"></p></div>");
        html.Append(Buttons(AdminFieldChecksCopy.Add));
        html.Append("</form></div>");
        return html.ToString();
    }

    private static string TermList(string list, string none, IReadOnlyList<FieldCheckTerm> terms, bool editable)
    {
        var rows = terms.Where(t => t.List == list).ToList();
        var html = new StringBuilder(8192);
        html.Append($"<h3 id=\"fc-list-{list}-heading\">{E(AdminFieldChecksCopy.ListName(list))}</h3>");
        if (rows.Count == 0)
            return html.Append($"<p id=\"fc-list-{list}\">{E(none)}</p>").ToString();

        html.Append($"<div class=\"table-wrap\" role=\"region\" aria-labelledby=\"fc-list-{list}-heading\" tabindex=\"0\"><table id=\"fc-list-{list}\" class=\"list\" aria-labelledby=\"fc-list-{list}-heading\"><thead><tr>");
        html.Append(Head(AdminFieldChecksCopy.Word) + Head(AdminFieldChecksCopy.Kind) + Head(AdminFieldChecksCopy.Added));
        if (editable)
            html.Append(ActionsHead());
        html.Append("</tr></thead><tbody>");
        foreach (var term in rows)
        {
            html.Append($"<tr id=\"{RowId(term.Id)}\" class=\"fc-term\" data-id=\"{term.Id:D}\"><td class=\"fc-word\">{E(term.Term)}</td><td>{E(AdminFieldChecksCopy.KindName(term.Kind))}</td><td>{AdminListPages.TimeHtml(term.CreatedAt)}</td>");
            if (editable)
                html.Append($"<td><div class=\"row-actions\" hidden><button type=\"button\" class=\"secondary fc-delete\">{E(AdminFieldChecksCopy.Delete)}{Hidden(term.Term)}</button></div></td>");
            html.Append("</tr>");
        }

        return html.Append("</tbody></table></div>").ToString();
    }

    // ---- The queue ----

    private static string QueueSection(IReadOnlyList<FieldTermProposal> proposals, bool editable)
    {
        var html = new StringBuilder(8192);
        html.Append($"<section id=\"fc-queue\" class=\"fc-section\" aria-labelledby=\"fc-queue-heading\"><h2 id=\"fc-queue-heading\">{E(AdminFieldChecksCopy.QueueHeading)}</h2>");
        html.Append($"<p class=\"lede\">{E(AdminFieldChecksCopy.QueueLede)}</p>");
        if (proposals.Count == 0)
            return html.Append($"<p id=\"fc-proposals\">{E(AdminFieldChecksCopy.NoProposals)}</p></section>").ToString();

        html.Append("<div class=\"table-wrap\" role=\"region\" aria-labelledby=\"fc-queue-heading\" tabindex=\"0\"><table id=\"fc-proposals\" class=\"list\" aria-labelledby=\"fc-queue-heading\"><thead><tr>");
        html.Append(Head(AdminFieldChecksCopy.Word) + Head(AdminFieldChecksCopy.Kind) + Head(AdminFieldChecksCopy.ProposedFor)
                    + Head(AdminFieldChecksCopy.ProposedBy) + Head(AdminFieldChecksCopy.ProposedAt));
        if (editable)
            html.Append(ActionsHead());
        html.Append("</tr></thead><tbody>");
        foreach (var proposal in proposals)
        {
            html.Append($"<tr id=\"{RowId(proposal.Id)}\" class=\"fc-proposal\" data-id=\"{proposal.Id:D}\"");
            if (editable)
                html.Append($" data-etag=\"{E(AdminEditToken.ToHeader(AdminEditToken.For(proposal)))}\"");
            html.Append($"><td class=\"fc-word\">{E(proposal.Term)}</td><td>{E(AdminFieldChecksCopy.KindName(proposal.Kind))}</td><td>{E(AdminFieldChecksCopy.ListName(proposal.List))}</td>");
            html.Append($"<td>{E(AdminFieldChecksCopy.AdapterName(proposal.Adapter))}</td><td>{AdminListPages.TimeHtml(proposal.CreatedAt)}</td>");
            if (editable)
            {
                html.Append($"<td><div class=\"row-actions\" hidden><button type=\"button\" class=\"fc-approve\">{E(AdminFieldChecksCopy.Approve)}{Hidden(proposal.Term)}</button>");
                html.Append($"<button type=\"button\" class=\"secondary fc-reject\">{E(AdminFieldChecksCopy.Reject)}{Hidden(proposal.Term)}</button></div></td>");
            }

            html.Append("</tr>");
        }

        return html.Append("</tbody></table></div></section>").ToString();
    }

    private static string Head(string label) => $"<th scope=\"col\">{E(label)}</th>";

    private static string ActionsHead() => $"<th scope=\"col\"><span class=\"visually-hidden\">{E(AdminFieldChecksCopy.Actions)}</span></th>";

    private static string Hidden(string? word) => $"<span class=\"visually-hidden\"> {E(word)}</span>";

    private static string DeleteDialog()
        => "<dialog id=\"fc-delete-dialog\" class=\"edit-dialog delete-dialog\" aria-modal=\"true\" aria-labelledby=\"fc-delete-title\" aria-describedby=\"fc-delete-body\">"
           + $"<div class=\"edit-dialog-inner\"><h2 id=\"fc-delete-title\">{E(AdminFieldChecksCopy.DeleteTitle)}</h2>"
           + "<p id=\"fc-delete-word\" class=\"delete-id\"></p>"
           + $"<p id=\"fc-delete-body\">{E(AdminFieldChecksCopy.DeleteBody)}</p>"
           + "<p id=\"fc-delete-error\" class=\"edit-dialog-alert\"></p>"
           + "<div class=\"edit-dialog-actions\">"
           + $"<button type=\"button\" id=\"fc-delete-confirm\" class=\"danger\">{E(AdminFieldChecksCopy.Delete)}</button>"
           + $"<button type=\"button\" id=\"fc-delete-cancel\" class=\"secondary\">{E(AdminFieldChecksCopy.Cancel)}</button>"
           + "</div></div></dialog>";

    /// <summary>Every word the script may show.</summary>
    public static Dictionary<string, string> Copy() => new()
    {
        ["saving"] = AdminFieldChecksCopy.Saving,
        ["adding"] = AdminFieldChecksCopy.Adding,
        ["deleting"] = AdminFieldChecksCopy.Deleting,
        ["saved"] = AdminFieldChecksCopy.Saved,
        ["added"] = AdminFieldChecksCopy.TermAdded,
        ["deleted"] = AdminFieldChecksCopy.TermDeleted,
        ["approved"] = AdminFieldChecksCopy.Approved,
        ["rejected"] = AdminFieldChecksCopy.Rejected,
        ["notSaved"] = AdminFieldChecksCopy.NotSaved,
        ["refused"] = AdminFieldChecksCopy.Refused,
        ["retry"] = AdminFieldChecksCopy.Retry,
        ["gone"] = AdminFieldChecksCopy.Gone,
        ["conflict"] = AdminEditCopy.Conflict
    };

    private static string CopyJson() => JsonSerializer.Serialize(Copy());
}
