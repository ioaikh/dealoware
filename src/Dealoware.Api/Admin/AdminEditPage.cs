using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Admin;

/// <summary>
/// What a detail page (S-B6) lets the Core owner change, and how much of it
/// may be shown: edit mode on the same address (A7 Step 9, UXR-B14 to B17).
/// <para>
/// A control is written only when the field policy lets the owner write that
/// field (the same question the edit API asks, so there is no second list of
/// permissions), the API has a path for it, and the record is in a state
/// that takes the change: a participant's display name, Active or
/// Suspended with the reason of the change (T24), and own listing limit (T10); an artifact's subject entity name and description and its
/// owner; an open negotiation's end time while it has not lapsed; Close
/// (open, not lapsed) and Expire (open) on a negotiation; Cancel on an open
/// offer; Release on an artifact that is Held or has an open hold (T61). An offer's amount, currency and terms are never an input: on an
/// offer the console can only cancel (owner's decision, 26 Nov 2026).
/// </para>
/// <para>
/// T10: screen S-E1 (<see cref="AdminEngineSettingsPage"/>) is built of the
/// same parts (<see cref="StartSetting"/>, <see cref="ListingLimitSetting"/>,
/// <see cref="End"/>), so the same script drives its one field.
/// </para>
/// <para>
/// A soft-deleted record, and a read that carries no edit token, gets
/// nothing: the page only reads. Every control starts hidden; the page's
/// script (<see cref="ScriptPath"/>) shows the Edit button and the actions,
/// so without JavaScript the page stays read-only.
/// </para>
/// </summary>
public static class AdminEditPage
{
    public const string ScriptPath = AdminSignedInPage.AssetPrefix + "/console-edit.js";

    /// <summary>The four API paths a detail page sends its one PATCH to.</summary>
    public static string ApiPath(AdminListKind kind, Guid id) => kind switch
    {
        AdminListKind.Participants => "/admin/api/participants/",
        AdminListKind.Artifacts => "/admin/api/artifacts/",
        AdminListKind.Negotiations => "/admin/api/negotiations/",
        _ => "/admin/api/offers/"
    } + id.ToString("D");

    /// <summary>What this record's page offers. <see cref="Any"/> false: nothing, the page only reads.</summary>
    internal sealed record Plan(
        string Token,
        bool DisplayName,
        bool Active,
        bool EntityName,
        bool EntityDescription,
        bool Owner,
        bool EndsAt,
        bool Close,
        bool Expire,
        bool CancelOffer,
        bool ListingLimit = false,
        bool PauseLimit = false,
        string Suffix = "",
        string? SpeedLimitKey = null,
        string? AssistantSettingKey = null,
        string? FieldCheckSettingKey = null,
        bool Release = false)
    {
        public bool Fields => DisplayName || Active || EntityName || EntityDescription || Owner || EndsAt || ListingLimit || PauseLimit
                              || SpeedLimitKey is not null || AssistantSettingKey is not null || FieldCheckSettingKey is not null;

        /// <summary>The page has an action that asks in the confirm dialog first.</summary>
        public bool Actions => Close || Expire || CancelOffer || Release;

        public bool Any => Fields || Actions;
    }

    private static string E(string? value) => AdminSignedOutPage.Encode(value);

    private static bool Writes(IFieldPolicy policy, FieldPrincipal principal, FieldClass field)
        => policy.Evaluate(principal, field, FieldAction.Write, FieldResourceContext.ForSelfProfile(string.Empty));

    /// <summary>
    /// The plan for one record as the detail read gave it, or null when the
    /// page only reads (a deleted record, a read with no edit token). A plan
    /// with nothing in it (<see cref="Plan.Any"/> false: a closed
    /// negotiation, an offer that is not open) still lets the page announce
    /// what was just done to it.
    /// </summary>
    internal static Plan? For(
        AdminListKind kind,
        Dictionary<string, object?> record,
        string? token,
        IFieldPolicy policy,
        FieldPrincipal principal,
        DateTimeOffset now,
        bool frozenOffer = false)
    {
        if (token is null || record.TryGetValue("deletedAt", out var deleted) && deleted is DateTimeOffset)
            return null;

        bool W(FieldClass field) => Writes(policy, principal, field);
        var status = record.TryGetValue("status", out var s) ? s as string : null;
        Plan plan;
        switch (kind)
        {
            case AdminListKind.Participants:
                plan = new Plan(token,
                    DisplayName: record.ContainsKey("displayName") && W(FieldClass.DisplayName),
                    Active: record.ContainsKey("isActive") && W(FieldClass.ParticipantActive) && W(FieldClass.ParticipantSuspensionReason),
                    false, false, false, false, false, false, false,
                    ListingLimit: record.ContainsKey("listingLimitOverride") && W(FieldClass.ParticipantListingLimit));
                break;
            case AdminListKind.Artifacts:
                var entities = Entities(record);
                plan = new Plan(token, false, false,
                    EntityName: entities.Count > 0 && entities.All(e => e.Name is not null) && W(FieldClass.ArtifactName),
                    EntityDescription: entities.Count > 0 && entities.All(e => e.HasDescription) && W(FieldClass.ArtifactDescription),
                    Owner: record.ContainsKey("ownerParticipantId") && W(FieldClass.ArtifactOwnerParticipantId),
                    false, false, false, false,
                    Release: (status == nameof(Domain.Artifacts.ListingStatus.Held) || record.GetValueOrDefault("hold") is not null)
                             && W(FieldClass.ListingHold));
                break;
            case AdminListKind.Negotiations:
                // T13 (spec §11.2): Close on Open or Paused, not lapsed; Expire and the end time
                // on Open only; nothing on Agreed.
                var open = status == "Open";
                var paused = status == "Paused";
                var lapsed = record.TryGetValue("endsAt", out var e) && e is DateTimeOffset endsAt && now >= endsAt;
                var statusWrite = record.ContainsKey("openOfferCount") && W(FieldClass.NegotiationStatus)
                                  && (Count(record) == 0 || W(FieldClass.OfferStatus));
                plan = new Plan(token, false, false, false, false, false,
                    EndsAt: open && !lapsed && record.ContainsKey("endsAt") && W(FieldClass.NegotiationEndsAt),
                    Close: (open || paused) && !lapsed && statusWrite,
                    Expire: open && statusWrite,
                    false);
                break;
            default:
                plan = new Plan(token, false, false, false, false, false, false, false, false,
                    CancelOffer: status == "Open" && !frozenOffer && W(FieldClass.OfferStatus));
                break;
        }

        return plan;
    }

    private sealed record EntityRow(Guid Id, string? Name, bool HasDescription, string? Description);

    private static List<EntityRow> Entities(Dictionary<string, object?> record)
    {
        if (!record.TryGetValue("entities", out var e) || e is not IEnumerable<Dictionary<string, object?>> entities)
            return [];
        return entities.Select(x => new EntityRow(
            x.TryGetValue("id", out var id) && id is Guid g ? g : Guid.Empty,
            x.TryGetValue("name", out var n) ? n as string : null,
            x.ContainsKey("description"),
            x.TryGetValue("description", out var d) ? d as string : null)).ToList();
    }

    private static int Count(Dictionary<string, object?> record)
        => record.TryGetValue("openOfferCount", out var c) && c is int n ? n : 0;

    private static Guid IdOf(Dictionary<string, object?> record)
        => record.TryGetValue("id", out var v) && v is Guid g ? g : Guid.Empty;

    // ---- markup ----

    /// <summary>
    /// Before the details list: the record's settings for the script (its API
    /// path and edit token, the shared sentences), the Edit button and the
    /// actions, and, when a field can change, the start of the edit form with
    /// its error summary. Everything the script shows starts hidden.
    /// </summary>
    /// <param name="deleteButton">The record's Delete (T06b, <see cref="AdminDeletePage"/>), last in the actions bar; null for none.</param>
    internal static string Start(AdminListKind kind, Dictionary<string, object?> record, Plan plan, string? deleteButton = null)
    {
        var id = IdOf(record);
        var html = new StringBuilder(2048);
        html.Append(RecordOpen(id, ApiPath(kind, id), plan.Token, plan.Suffix));
        // What the page says after it has loaded itself anew over a change it made (#edit-{note}).
        var shortId = id.ToString("D");
        if (kind != AdminListKind.Offers)
            html.Append($" data-note-saved=\"{E(AdminConsoleCopy.ChangesSaved)}\"");
        if (kind == AdminListKind.Negotiations)
        {
            html.Append($" data-note-closed=\"{E(AdminConsoleCopy.NegotiationClosed(shortId))}\"");
            html.Append($" data-note-expired=\"{E(AdminConsoleCopy.NegotiationExpired(shortId))}\"");
        }

        if (kind == AdminListKind.Offers)
            html.Append($" data-note-cancelled=\"{E(AdminConsoleCopy.OfferCancelled(shortId))}\"");
        if (kind == AdminListKind.Artifacts)
            html.Append($" data-note-released=\"{E(AdminConsoleCopy.ListingReleased)}\"");
        html.Append('>');

        if (!plan.Any && deleteButton is null)
            return html.ToString();

        html.Append("<div id=\"record-actions\" class=\"record-actions\" hidden>");
        if (plan.Fields)
            html.Append($"<button type=\"button\" id=\"edit-button\">{E(AdminConsoleCopy.Edit)}</button>");
        if (plan.Close)
        {
            html.Append(ActionButton("close-button", AdminConsoleCopy.CloseNegotiation, "Closed",
                AdminConsoleCopy.CloseNegotiationTitle(shortId), AdminConsoleCopy.OpenOffersCancelled(Count(record)),
                AdminConsoleCopy.CloseNegotiation, AdminConsoleCopy.DialogCancel, AdminConsoleCopy.Closing, "closed"));
        }

        if (plan.Expire)
        {
            html.Append(ActionButton("expire-button", AdminConsoleCopy.ExpireNegotiation, "Expired",
                AdminConsoleCopy.ExpireNegotiationTitle(shortId), AdminConsoleCopy.OpenOffersCancelled(Count(record)),
                AdminConsoleCopy.ExpireNegotiation, AdminConsoleCopy.DialogCancel, AdminConsoleCopy.Expiring, "expired"));
        }

        if (plan.CancelOffer)
        {
            html.Append(ActionButton("cancel-offer-button", AdminConsoleCopy.CancelOffer, "Cancelled",
                AdminConsoleCopy.CancelOfferTitle(shortId), AdminConsoleCopy.CancelOfferBody,
                AdminConsoleCopy.CancelOffer, AdminConsoleCopy.KeepOffer, AdminConsoleCopy.Cancelling, "cancelled"));
        }

        if (plan.Release)
        {
            // T61 (task document 2.6): a Held listing becomes Active; one in another status keeps it and loses the hold.
            var listingStatus = record.GetValueOrDefault("status") as string ?? string.Empty;
            var held = listingStatus == nameof(Domain.Artifacts.ListingStatus.Held);
            html.Append(ActionButton("release-button", AdminConsoleCopy.ReleaseListing,
                held ? nameof(Domain.Artifacts.ListingStatus.Active) : listingStatus,
                AdminConsoleCopy.ReleaseListingTitle,
                held ? AdminConsoleCopy.ReleaseHeldBody : AdminConsoleCopy.ReleaseKeepsStatusBody(listingStatus),
                AdminConsoleCopy.ReleaseListing, AdminConsoleCopy.KeepOnHold, AdminConsoleCopy.Releasing, "released",
                post: AdminListingHoldEndpoints.ReleaseSuffix));
        }

        html.Append(deleteButton);
        html.Append("</div>");

        if (plan.Fields)
            html.Append(FormStart(plan.Suffix));

        return html.ToString();
    }

    /// <summary>
    /// The record's settings for the script, up to the notes: its id, its API
    /// path and edit token, and the shared sentences. The element is left open.
    /// A further record of the page (T13, S-E1) has a <paramref name="suffix"/>:
    /// its element says it, and every id of its parts ends with it.
    /// </summary>
    private static string RecordOpen(Guid id, string api, string token, string suffix = "")
    {
        var html = new StringBuilder(1024);
        html.Append($"<div id=\"record{suffix}\" class=\"record\"");
        if (suffix.Length > 0)
            html.Append($" data-record-suffix=\"{E(suffix)}\"");
        html.Append($" data-id=\"{id:D}\" data-api=\"{E(api)}\" data-etag=\"{E(AdminEditToken.ToHeader(token))}\"");
        html.Append($" data-retry=\"{E(AdminSignInCopy.SubmitRetry)}\" data-refused=\"{E(AdminConsoleCopy.EditRefused)}\"");
        html.Append($" data-nothing=\"{E(AdminConsoleCopy.NothingChanged)}\" data-retry-label=\"{E(AdminConsoleCopy.Retry)}\"");
        html.Append($" data-conflict=\"{E(AdminEditCopy.Conflict)}\"");
        html.Append($" data-saving=\"{E(AdminConsoleCopy.Saving)}\" data-save=\"{E(AdminConsoleCopy.Save)}\"");
        return html.ToString();
    }

    /// <summary>The start of the edit form, with its error summary.</summary>
    private static string FormStart(string suffix = "")
        => $"<form id=\"edit-form{suffix}\" class=\"edit-form\" autocomplete=\"off\" novalidate>"
           + $"<div id=\"edit-summary{suffix}\" class=\"error-summary\" tabindex=\"-1\" hidden>"
           + $"<h2 id=\"edit-summary-title{suffix}\">{E(AdminConsoleCopy.ErrorSummaryTitle)}</h2>"
           + $"<ul id=\"edit-summary-list{suffix}\"></ul></div>";

    /// <summary>
    /// T10, S-E1: before the setting's details list, as <see cref="Start"/>
    /// writes a record's: the setting's id, its API and edit token, the Edit
    /// button and the start of the form. The page then says "Changes saved."
    /// after a save, as a detail page does.
    /// </summary>
    internal static string StartSetting(Guid id, string api, Plan plan, string? editName = null)
    {
        var html = new StringBuilder(2048);
        var x = plan.Suffix;
        html.Append(RecordOpen(id, api, plan.Token, x));
        html.Append($" data-note-saved=\"{E(AdminConsoleCopy.ChangesSaved)}\">");
        if (!plan.Fields)
            return html.ToString();
        html.Append($"<div id=\"record-actions{x}\" class=\"record-actions\" hidden>");
        // A page with more than one record (T13, S-E1) names each Edit by its row; the first keeps "Edit".
        var named = editName is null ? string.Empty : $" aria-label=\"{E(editName)}\"";
        html.Append($"<button type=\"button\" id=\"edit-button{x}\"{named}>{E(AdminConsoleCopy.Edit)}</button>");
        html.Append("</div>");
        html.Append(FormStart(x));
        return html.ToString();
    }

    /// <summary>
    /// A button that opens the confirm dialog, its words carried for the script. Confirmed, the
    /// script sends the PATCH of the status; with <paramref name="post"/> it sends instead one POST
    /// with no body to that address under the record's (T61's release).
    /// </summary>
    /// <param name="status">The status the record then has: what the script checks in the answer.</param>
    private static string ActionButton(
        string id, string label, string status, string title, string body, string confirm, string cancel, string busy, string note,
        string? post = null)
        => $"<button type=\"button\" id=\"{id}\" class=\"secondary record-action\" data-status=\"{status}\""
           + (post is null ? string.Empty : $" data-post=\"{post}\"")
           + DialogWords(title, body, confirm, cancel, busy) + $" data-note=\"{note}\">{E(label)}</button>";

    /// <summary>What the confirm dialog says, carried for the script by the control that opens it.</summary>
    private static string DialogWords(string title, string body, string confirm, string cancel, string busy)
        => $" data-title=\"{E(title)}\" data-body=\"{E(body)}\" data-confirm=\"{E(confirm)}\" data-cancel=\"{E(cancel)}\""
           + $" data-busy=\"{E(busy)}\"";

    /// <summary>
    /// After the details list: the conflict notice, Save and Cancel, the end
    /// of the form, and the two dialogs (the action's confirm, which a
    /// participant's save asks in too when it suspends or reinstates, and
    /// "Discard your changes?").
    /// </summary>
    internal static string End(Plan plan)
    {
        if (!plan.Any)
            return "</div>";
        var html = new StringBuilder(2048);
        var x = plan.Suffix;
        if (plan.Fields)
        {
            html.Append($"<div id=\"edit-conflict{x}\" class=\"edit-conflict\" tabindex=\"-1\" hidden>");
            html.Append($"<p id=\"edit-conflict-text{x}\"></p>");
            html.Append($"<button type=\"button\" id=\"edit-reload{x}\" class=\"secondary\">{E(AdminConsoleCopy.Reload)}</button></div>");
            html.Append($"<p id=\"edit-alert{x}\" class=\"edit-alert\" tabindex=\"-1\" hidden></p>");
            html.Append($"<div id=\"edit-buttons{x}\" class=\"edit-buttons\" hidden>");
            html.Append($"<button type=\"submit\" id=\"edit-save{x}\" disabled>{E(AdminConsoleCopy.Save)}</button>");
            html.Append($"<button type=\"button\" id=\"edit-cancel{x}\" class=\"secondary\">{E(AdminConsoleCopy.CancelEdit)}</button>");
            html.Append("</div></form>");
        }

        html.Append("</div>");

        // T24: a save that suspends or reinstates asks in this dialog too.
        if (plan.Actions || plan.Active)
        {
            html.Append($"<dialog id=\"action-dialog{x}\" class=\"edit-dialog\" aria-modal=\"true\" aria-labelledby=\"action-dialog-title{x}\" aria-describedby=\"action-dialog-body{x}\">");
            html.Append("<div class=\"edit-dialog-inner\">");
            html.Append($"<h2 id=\"action-dialog-title{x}\"></h2>");
            html.Append($"<p id=\"action-dialog-body{x}\"></p>");
            html.Append($"<p id=\"action-dialog-alert{x}\" class=\"edit-dialog-alert\" role=\"alert\"></p>");
            html.Append("<div class=\"edit-dialog-actions\">");
            html.Append($"<button type=\"button\" id=\"action-dialog-confirm{x}\"></button>");
            html.Append($"<button type=\"button\" id=\"action-dialog-reload{x}\" hidden>{E(AdminConsoleCopy.Reload)}</button>");
            html.Append($"<button type=\"button\" id=\"action-dialog-cancel{x}\" class=\"secondary\"></button>");
            html.Append("</div></div></dialog>");
        }

        if (plan.Fields)
        {
            html.Append($"<dialog id=\"discard-dialog{x}\" class=\"edit-dialog\" aria-modal=\"true\" aria-labelledby=\"discard-dialog-title{x}\">");
            html.Append("<div class=\"edit-dialog-inner\">");
            html.Append($"<h2 id=\"discard-dialog-title{x}\">{E(AdminConsoleCopy.DiscardTitle)}</h2>");
            html.Append("<div class=\"edit-dialog-actions\">");
            html.Append($"<button type=\"button\" id=\"discard-confirm{x}\">{E(AdminConsoleCopy.Discard)}</button>");
            html.Append($"<button type=\"button\" id=\"discard-keep{x}\" class=\"secondary\">{E(AdminConsoleCopy.KeepEditing)}</button>");
            html.Append("</div></div></dialog>");
        }

        return html.ToString();
    }

    /// <summary>The hidden edit part of a row: a control and the line its error goes into.</summary>
    private static string Edit(string controls) => $"<div class=\"edit\" hidden>{controls}</div>";

    private static string Error(string key, string suffix = "") => $"<p id=\"edit-{key}-error{suffix}\" class=\"field-error\"></p>";

    /// <summary>Participant: the display name (optional, 256 characters).</summary>
    internal static string? DisplayName(Plan plan, Dictionary<string, object?> record)
    {
        if (!plan.DisplayName)
            return null;
        var value = record.TryGetValue("displayName", out var v) ? v as string : null;
        return Edit(
            $"<label for=\"edit-displayName\">{E(AdminConsoleCopy.DisplayNameLabel)}</label>"
            + $"<input type=\"text\" id=\"edit-displayName\" data-key=\"displayName\" maxlength=\"{AdminEditEndpoints.MaxDisplayNameLength}\""
            + $" autocomplete=\"off\" spellcheck=\"false\" aria-describedby=\"edit-displayName-error\" value=\"{E(value)}\">"
            + Error("displayName"));
    }

    /// <summary>
    /// Participant: Active or Suspended, as two radio buttons, and the reason of the change (T24,
    /// task document 4.1). The script shows the reason's box while the choice differs from the
    /// page's (<c>data-with</c>), so its words are known here: an active participant can only be
    /// suspended, and a suspended one reinstated. The same words open the confirm dialog when such a
    /// choice is saved: they ride on the choice, as an action's ride on its button.
    /// </summary>
    internal static string? Active(Plan plan, Dictionary<string, object?> record)
    {
        if (!plan.Active)
            return null;
        var active = record.TryGetValue("isActive", out var a) && a is true;
        var name = AdminDeletePage.NameOf(AdminListKind.Participants, record);
        var asks = active
            ? DialogWords(AdminConsoleCopy.SuspendTitle(name), AdminConsoleCopy.SuspendEffects,
                AdminConsoleCopy.SuspendParticipant, AdminConsoleCopy.DialogCancel, AdminConsoleCopy.Suspending)
            : DialogWords(AdminConsoleCopy.ReinstateTitle(name), AdminConsoleCopy.ReinstateEffects,
                AdminConsoleCopy.ReinstateParticipant, AdminConsoleCopy.DialogCancel, AdminConsoleCopy.Reinstating);
        string Radio(string id, string value, string label, bool on)
            => $"<span class=\"check\"><input type=\"radio\" id=\"{id}\" name=\"isActive\" value=\"{value}\"{(on ? " checked" : string.Empty)}"
               + $" aria-describedby=\"edit-isActive-error\"><label for=\"{id}\">{E(label)}</label></span>";
        return Edit(
            $"<fieldset id=\"edit-isActive\" class=\"edit-choice\" data-key=\"isActive\" data-asks{asks}>"
            + $"<legend>{E(AdminConsoleCopy.ColumnStatus)}</legend>"
            + Radio("edit-isActive-active", "true", AdminConsoleCopy.StatusActive, active)
            + Radio("edit-isActive-suspended", "false", AdminConsoleCopy.StatusSuspended, !active)
            + "</fieldset>"
            + Error("isActive")
            + "<div id=\"edit-reason-box\" class=\"edit-field edit-with\" hidden>"
            + $"<label for=\"edit-reason\">{E((active ? AdminConsoleCopy.SuspensionReasonLabel : AdminConsoleCopy.ReinstatementReasonLabel) + AdminConsoleCopy.RequiredSuffix)}</label>"
            + $"<p id=\"edit-reason-hint\" class=\"hint\">{E(active ? AdminConsoleCopy.SuspensionReasonHint : AdminConsoleCopy.ReinstatementReasonHint)}</p>"
            + $"<textarea id=\"edit-reason\" data-key=\"reason\" data-with=\"isActive\" rows=\"3\" maxlength=\"{Domain.Participants.Participant.SuspensionReasonMax}\""
            + $" autocomplete=\"off\" aria-required=\"true\" data-required=\"{E(AdminEditCopy.ReasonRequired)}\" aria-describedby=\"edit-reason-hint edit-reason-error\"></textarea>"
            + Error("reason")
            + "</div>");
    }

    /// <summary>
    /// Artifact: the subject entity's name (required, 4096) and description
    /// (optional, 4096). With several entities, which one is picked first;
    /// picking another loads its stored words.
    /// </summary>
    internal static string? SubjectEntity(Plan plan, Dictionary<string, object?> record)
    {
        if (!plan.EntityName && !plan.EntityDescription)
            return null;
        var entities = Entities(record);
        var first = entities[0];
        var html = new StringBuilder();
        if (entities.Count > 1)
        {
            html.Append("<div class=\"edit-field\">");
            html.Append($"<label for=\"edit-entityId\">{E(AdminConsoleCopy.SubjectEntity)}</label>");
            html.Append("<select id=\"edit-entityId\">");
            foreach (var entity in entities)
            {
                html.Append($"<option value=\"{entity.Id:D}\" data-name=\"{E(entity.Name)}\" data-description=\"{E(entity.Description)}\"");
                html.Append(entity == first ? " selected>" : ">");
                html.Append(E(string.IsNullOrEmpty(entity.Name) ? entity.Id.ToString("D") : entity.Name));
                html.Append("</option>");
            }

            html.Append("</select></div>");
        }
        else
        {
            html.Append($"<input type=\"hidden\" id=\"edit-entityId\" value=\"{first.Id:D}\">");
        }

        if (plan.EntityName)
        {
            html.Append("<div class=\"edit-field\">");
            html.Append($"<label for=\"edit-name\">{E(AdminConsoleCopy.EntityNameLabel + AdminConsoleCopy.RequiredSuffix)}</label>");
            html.Append($"<input type=\"text\" id=\"edit-name\" data-key=\"name\" maxlength=\"{Domain.Artifacts.SubjectEntity.MaxTextLength}\"");
            html.Append($" autocomplete=\"off\" aria-required=\"true\" aria-describedby=\"edit-name-error\" value=\"{E(first.Name)}\">");
            html.Append(Error("name"));
            html.Append("</div>");
        }

        if (plan.EntityDescription)
        {
            html.Append("<div class=\"edit-field\">");
            html.Append($"<label for=\"edit-description\">{E(AdminConsoleCopy.Description)}</label>");
            // The parser drops one line break straight after the start tag: this one, never the text's own.
            html.Append($"<textarea id=\"edit-description\" data-key=\"description\" rows=\"4\" maxlength=\"{Domain.Artifacts.SubjectEntity.MaxTextLength}\"");
            html.Append($" aria-describedby=\"edit-description-error\">\n{E(first.Description)}</textarea>");
            html.Append(Error("description"));
            html.Append("</div>");
        }

        return Edit(html.ToString());
    }

    /// <summary>
    /// Artifact: the owner, as a typeahead over the participants that are
    /// not deleted (one page of matches from the read API). The value sent
    /// is the chosen participant's Core identifier.
    /// </summary>
    internal static string? Owner(Plan plan, Dictionary<string, object?> record, string shown)
    {
        if (!plan.Owner)
            return null;
        var sub = record.TryGetValue("ownerParticipantId", out var o) ? o as string : null;
        return Edit(
            "<div class=\"edit-field\">"
            + $"<label for=\"edit-owner-picker\">{E(AdminConsoleCopy.ColumnOwner)}</label>"
            + $"<div class=\"picker\" id=\"edit-owner\" data-source=\"/admin/api/participants\" data-no-matches=\"{E(AdminConsoleCopy.NoMatches)}\">"
            + "<input type=\"text\" id=\"edit-owner-picker\" role=\"combobox\" aria-autocomplete=\"list\" aria-expanded=\"false\""
            + $" aria-controls=\"edit-owner-options\" autocomplete=\"off\" spellcheck=\"false\" maxlength=\"{AdminListQuery.MaxQueryLength}\""
            + $" aria-describedby=\"edit-ownerParticipantId-error\" value=\"{E(shown)}\">"
            + $"<input type=\"hidden\" id=\"edit-ownerParticipantId\" data-key=\"ownerParticipantId\" value=\"{E(sub)}\" data-initial=\"{E(sub)}\">"
            + $"<ul id=\"edit-owner-options\" class=\"options\" role=\"listbox\" aria-label=\"{E(AdminConsoleCopy.ColumnOwner)}\" hidden></ul>"
            + "</div>"
            + Error("ownerParticipantId")
            + "</div>");
    }

    /// <summary>
    /// A listing limit typed as text (T10): whole numbers only, up to 10,000.
    /// The script sends the digits as a number and an empty box as null, and
    /// anything else as typed, which the server answers with its rule.
    /// </summary>
    private static string LimitInput(string key, string hint, string? value, string label = AdminConsoleCopy.ListingLimit, string x = "", int maxLength = 5)
        => $"<label for=\"edit-{key}{x}\">{E(label)}</label>"
           + $"<p id=\"edit-{key}-hint{x}\" class=\"hint\">{E(hint)}</p>"
           + $"<input type=\"text\" id=\"edit-{key}{x}\" data-key=\"{key}\" data-number inputmode=\"numeric\" maxlength=\"{maxLength}\""
           + $" autocomplete=\"off\" spellcheck=\"false\" aria-describedby=\"edit-{key}-hint{x} edit-{key}-error{x}\" value=\"{E(value)}\">"
           + Error(key, x);

    /// <summary>Participant (T10, spec §8.4): the own listing limit; empty for "the setting applies".</summary>
    internal static string? ListingLimitOverride(Plan plan, Dictionary<string, object?> record)
    {
        if (!plan.ListingLimit)
            return null;
        var value = record.TryGetValue("listingLimitOverride", out var v) && v is int limit
            ? limit.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        return Edit(LimitInput("listingLimitOverride", AdminConsoleCopy.ListingLimitOverrideHint, value));
    }

    /// <summary>S-E1 (T10, spec §8.3): the listing-limit setting.</summary>
    internal static string? ListingLimitSetting(Plan plan, int value)
        => plan.ListingLimit
            ? Edit(LimitInput("value", AdminConsoleCopy.ListingLimitHint, value.ToString(CultureInfo.InvariantCulture)))
            : null;

    /// <summary>T13 (spec §11.4): the pause-limit setting, in days, on its own page.</summary>
    internal static string? PauseLimitSetting(Plan plan, int days)
        => plan.PauseLimit
            ? Edit(LimitInput("value", AdminConsoleCopy.PauseLimitHint, days.ToString(CultureInfo.InvariantCulture), AdminConsoleCopy.PauseLimit, plan.Suffix))
            : null;

    /// <summary>T18 (task document §2.12): a speed limit, up to 1,000,000 (seven digits), on S-E1.</summary>
    internal static string? SpeedLimitSetting(Plan plan, int value)
        => plan.SpeedLimitKey is { } key
            ? Edit(LimitInput("value", AdminConsoleCopy.SpeedLimitHint(key), value.ToString(CultureInfo.InvariantCulture),
                AdminConsoleCopy.SpeedLimitName(key), plan.Suffix, maxLength: 7))
            : null;

    /// <summary>T22 (task document 2.9): one of the assistant's three limits on S-E1, up to seven digits.</summary>
    internal static string? AssistantLimitSetting(Plan plan, int value)
        => plan.AssistantSettingKey is { } key && Dealoware.Domain.Settings.AssistantSetting.IsLimitKey(key)
            ? Edit(LimitInput("value", AdminConsoleCopy.AssistantSettingHint(key), value.ToString(CultureInfo.InvariantCulture),
                AdminConsoleCopy.AssistantSettingName(key), plan.Suffix, maxLength: 7))
            : null;

    /// <summary>
    /// T22 (task document 2.9): "every accept waits" on S-E1, as two radio buttons, On and Off; the
    /// script sends the checked one's value, <c>on</c> or <c>off</c>.
    /// </summary>
    internal static string? EveryAcceptWaitsSetting(Plan plan, bool on)
        => plan.AssistantSettingKey == Dealoware.Domain.Settings.AssistantSetting.EveryAcceptWaitsKey
            ? Edit(OnOffInput(
                AdminConsoleCopy.AssistantSettingName(plan.AssistantSettingKey),
                $"<p id=\"edit-value-hint{plan.Suffix}\" class=\"hint\">{E(AdminConsoleCopy.AssistantSettingHint(plan.AssistantSettingKey))}</p>",
                "edit-value-hint" + plan.Suffix, on, plan.Suffix))
            : null;

    /// <summary>
    /// A setting that is on or off, as two radio buttons whose values are the texts the API takes.
    /// <paramref name="hintHtml"/> is written inside, or empty when the words <paramref name="hintId"/>
    /// names stand elsewhere on the page.
    /// </summary>
    private static string OnOffInput(string label, string hintHtml, string hintId, bool on, string x)
    {
        string Radio(string value, string choice, bool chosen)
            => $"<span class=\"check\"><input type=\"radio\" id=\"edit-value-{value}{x}\" name=\"value{x}\" value=\"{value}\"{(chosen ? " checked" : string.Empty)}"
               + $" aria-describedby=\"{hintId} edit-value-error{x}\"><label for=\"edit-value-{value}{x}\">{E(choice)}</label></span>";
        return $"<fieldset id=\"edit-value{x}\" class=\"edit-choice\" data-key=\"value\">"
               + $"<legend>{E(label)}</legend>"
               + hintHtml
               + Radio("on", AdminConsoleCopy.SettingOn, on)
               + Radio("off", AdminConsoleCopy.SettingOff, !on)
               + "</fieldset>"
               + Error("value", x);
    }

    /// <summary>
    /// T61 (task document 3.3): one of the four field check switches on S-E1, on or off. Its words
    /// (<see cref="AdminConsoleCopy.FieldCheckSettingAbout"/>) stand on the page above it, in view
    /// before anyone edits, and the two buttons name them.
    /// </summary>
    internal static string? FieldCheckSwitch(Plan plan, bool on)
        => plan.FieldCheckSettingKey is { } key && key != Dealoware.Domain.Settings.FieldCheckSetting.DailyCallsKey
            ? Edit(OnOffInput(AdminConsoleCopy.FieldCheckSettingName(key), string.Empty, "field-check-about" + plan.Suffix, on, plan.Suffix))
            : null;

    /// <summary>T61 (task document 2.4): the daily cap of outside calls on S-E1, up to six digits.</summary>
    internal static string? FieldCheckDailyCalls(Plan plan, int calls)
        => plan.FieldCheckSettingKey == Dealoware.Domain.Settings.FieldCheckSetting.DailyCallsKey
            ? Edit(
                $"<label for=\"edit-value{plan.Suffix}\">{E(AdminConsoleCopy.FieldCheckSettingName(plan.FieldCheckSettingKey))}</label>"
                + $"<input type=\"text\" id=\"edit-value{plan.Suffix}\" data-key=\"value\" data-number inputmode=\"numeric\" maxlength=\"6\""
                + $" autocomplete=\"off\" spellcheck=\"false\" aria-describedby=\"field-check-about{plan.Suffix} edit-value-error{plan.Suffix}\" value=\"{calls.ToString(CultureInfo.InvariantCulture)}\">"
                + Error("value", plan.Suffix))
            : null;

    /// <summary>Negotiation: the end time, typed as an ET date and time; empty for none.</summary>
    internal static string? EndsAt(Plan plan, Dictionary<string, object?> record)
    {
        if (!plan.EndsAt)
            return null;
        var value = record.TryGetValue("endsAt", out var e) && e is DateTimeOffset at
            ? EasternTime.ToEastern(at).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)
            : string.Empty;
        return Edit(
            $"<label for=\"edit-endsAt\">{E(AdminConsoleCopy.EndsAt)}</label>"
            + $"<p id=\"edit-endsAt-hint\" class=\"hint\">{E(AdminConsoleCopy.EndsAtHint)}</p>"
            + $"<input type=\"datetime-local\" id=\"edit-endsAt\" data-key=\"endsAt\" aria-describedby=\"edit-endsAt-hint edit-endsAt-error\" value=\"{value}\">"
            + Error("endsAt"));
    }
}
