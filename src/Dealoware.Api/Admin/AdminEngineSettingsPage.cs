using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Admin;

/// <summary>
/// Screen S-E1 "Engine settings" at /admin/settings/engine (T10 spec §8.3),
/// one call to the signed-in shell (<see cref="AdminSignedInPage"/>). It holds
/// the listing limit (T10) and, read only, the pause limit (T13 spec §11.4),
/// with a link to the pause limit's own page
/// (<see cref="AdminSignedInPage.PauseLimitSetting"/>), where it is changed in
/// the same pattern: the edit script works on one record a page. T22 adds its
/// three to this page.
/// <para>
/// The page is a detail page in the console's edit pattern (S-B6,
/// <see cref="AdminEditPage"/>): the value as text, its input hidden beside
/// it, an Edit button only the edit script shows, and one PATCH to
/// <see cref="AdminEngineSettingsEndpoints.ListingLimitPath"/> with the edit
/// token of the read the page was written from. Without JavaScript the page
/// only reads. Nothing on it is inline: the shell's nonce, policy and
/// anti-forgery token are the page's.
/// </para>
/// <para>
/// The control is written only when the field policy lets the Core owner
/// write the value and the read carries an edit token. With the row missing
/// the page shows the default the engine then uses, says so, and offers no
/// change.
/// </para>
/// </summary>
public static class AdminEngineSettingsPage
{
    private static string E(string? value) => AdminSignedOutPage.Encode(value);

    public static async Task<IResult> RenderAsync(
        HttpContext http,
        AdminAntiForgeryService antiforgery,
        DealowareDbContext db,
        IFieldPolicy policy,
        CancellationToken cancellationToken)
    {
        var principal = AdminReadProjection.CoreOwnerFrom(http);
        var detail = await AdminEngineSettingsEndpoints.ReadListingLimitAsync(db, policy, principal, cancellationToken);
        var pause = await AdminEngineSettingsEndpoints.ReadPauseLimitAsync(db, policy, principal, cancellationToken);
        var plan = Editable(detail, policy, principal)
            ? new AdminEditPage.Plan(detail!.EditToken!, false, false, false, false, false, false, false, false, false, ListingLimit: true)
            : null;

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavEngineSettings),
            Heading = AdminConsoleCopy.NavEngineSettings,
            Section = AdminConsoleSection.EngineSettings,
            BodyHtml = Body(detail, plan) + PauseLimitRow(pause),
            Scripts = plan is null ? [] : [AdminSignedOutPage.DomScriptPath, AdminEditPage.ScriptPath]
        });
    }

    /// <summary>
    /// T13 (spec §11.4): the pause limit's own page, in the pattern of S-E1's listing limit: the
    /// value in days, its input hidden beside it, an Edit button only the edit script shows, and
    /// one PATCH to <see cref="AdminEngineSettingsEndpoints.PauseLimitPath"/>. With the row
    /// missing it shows the default, says so, and offers no change.
    /// </summary>
    public static async Task<IResult> RenderPauseLimitAsync(
        HttpContext http,
        AdminAntiForgeryService antiforgery,
        DealowareDbContext db,
        IFieldPolicy policy,
        CancellationToken cancellationToken)
    {
        var principal = AdminReadProjection.CoreOwnerFrom(http);
        var detail = await AdminEngineSettingsEndpoints.ReadPauseLimitAsync(db, policy, principal, cancellationToken);
        var plan = Editable(detail, policy, principal)
            ? new AdminEditPage.Plan(detail!.EditToken!, false, false, false, false, false, false, false, false, false, PauseLimit: true)
            : null;

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.PauseLimit),
            Heading = AdminConsoleCopy.PauseLimit,
            Section = AdminConsoleSection.EngineSettings,
            BodyHtml = PauseLimitBody(detail, plan),
            Scripts = plan is null ? [] : [AdminSignedOutPage.DomScriptPath, AdminEditPage.ScriptPath]
        });
    }

    /// <summary>
    /// The control is written only when the field policy lets the Core owner write the value and
    /// the read carries an edit token.
    /// </summary>
    private static bool Editable(AdminReadEndpoints.Detail? detail, IFieldPolicy policy, FieldPrincipal principal)
        => detail is { EditToken: not null }
           && detail.Dto.ContainsKey("value")
           && detail.Dto.TryGetValue("id", out var id) && id is Guid
           && policy.Evaluate(principal, FieldClass.EngineSettingValue, FieldAction.Write, FieldResourceContext.ForSelfProfile(string.Empty));

    private static int? ValueOf(Dictionary<string, object?>? record)
        => record is not null && record.TryGetValue("value", out var v) && v is int n ? n : null;

    private static string Body(AdminReadEndpoints.Detail? detail, AdminEditPage.Plan? plan)
    {
        var record = detail?.Dto;
        var limit = ValueOf(record);
        var html = new StringBuilder(4096);
        html.Append($"<p class=\"lede\">{E(AdminConsoleCopy.EngineSettingsLede)}</p>");
        if (record is null)
            html.Append($"<p id=\"listing-limit-missing\" class=\"hint\">{E(AdminConsoleCopy.ListingLimitSettingMissing(EngineSetting.ListingLimitDefault))}</p>");
        // The row's own id: the edit script checks that the save's answer is this record.
        if (plan is not null)
            html.Append(AdminEditPage.StartSetting((Guid)record!["id"]!, AdminEngineSettingsEndpoints.ListingLimitPath, plan));

        html.Append("<dl id=\"details\" class=\"details\">");
        var shown = limit ?? (record is null ? EngineSetting.ListingLimitDefault : null);
        var valueHtml = shown is { } value ? value.ToString(CultureInfo.InvariantCulture) : E(AdminConsoleCopy.NoValue);
        var editHtml = plan is null || limit is null ? null : AdminEditPage.ListingLimitSetting(plan, limit.Value);
        html.Append(editHtml is null
            ? $"<div class=\"detail\"><dt>{E(AdminConsoleCopy.ListingLimit)}</dt><dd>{valueHtml}</dd></div>"
            : $"<div class=\"detail editable\"><dt>{E(AdminConsoleCopy.ListingLimit)}</dt><dd><div class=\"view\">{valueHtml}</div>{editHtml}</dd></div>");
        AppendUpdated(html, record);
        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }

    private static void AppendUpdated(StringBuilder html, Dictionary<string, object?>? record)
    {
        if (record is not null && record.ContainsKey("updatedAt"))
        {
            var updated = record["updatedAt"] is DateTimeOffset at ? AdminListPages.TimeHtml(at) : E(AdminConsoleCopy.NoValue);
            html.Append($"<div class=\"detail\"><dt>{E(AdminConsoleCopy.ColumnUpdated)}</dt><dd>{updated}</dd></div>");
        }
    }

    /// <summary>
    /// S-E1's second row (T13 spec §11.4), read only: the pause limit in days, its hint, and the
    /// link to its own page; with the row missing, the default and the sentence that says so.
    /// </summary>
    private static string PauseLimitRow(AdminReadEndpoints.Detail? detail)
    {
        var record = detail?.Dto;
        var days = ValueOf(record) ?? (record is null ? EngineSetting.PauseLimitDefaultDays : null);
        var valueHtml = days is { } d ? E(AdminConsoleCopy.PauseLimitDays(d)) : E(AdminConsoleCopy.NoValue);
        var html = new StringBuilder(1024);
        html.Append("<dl id=\"pause-limit-details\" class=\"details\">");
        html.Append($"<div class=\"detail\"><dt>{E(AdminConsoleCopy.PauseLimit)}</dt><dd>{valueHtml}");
        html.Append($"<p id=\"pause-limit-hint\" class=\"hint\">{E(AdminConsoleCopy.PauseLimitHint)}</p>");
        html.Append(record is null
            ? $"<p id=\"pause-limit-missing\" class=\"hint\">{E(AdminConsoleCopy.PauseLimitSettingMissing(EngineSetting.PauseLimitDefaultDays))}</p>"
            : $"<p><a href=\"{AdminSignedInPage.PauseLimitSetting}\">{E(AdminConsoleCopy.ChangePauseLimit)}</a></p>");
        html.Append("</dd></div></dl>");
        return html.ToString();
    }

    private static string PauseLimitBody(AdminReadEndpoints.Detail? detail, AdminEditPage.Plan? plan)
    {
        var record = detail?.Dto;
        var days = ValueOf(record);
        var html = new StringBuilder(4096);
        html.Append($"<p class=\"lede\">{E(AdminConsoleCopy.EngineSettingsLede)}</p>");
        if (record is null)
            html.Append($"<p id=\"pause-limit-missing\" class=\"hint\">{E(AdminConsoleCopy.PauseLimitSettingMissing(EngineSetting.PauseLimitDefaultDays))}</p>");
        if (plan is not null)
            html.Append(AdminEditPage.StartSetting((Guid)record!["id"]!, AdminEngineSettingsEndpoints.PauseLimitPath, plan));

        html.Append("<dl id=\"details\" class=\"details\">");
        var shown = days ?? (record is null ? EngineSetting.PauseLimitDefaultDays : null);
        var valueHtml = shown is { } value ? E(AdminConsoleCopy.PauseLimitDays(value)) : E(AdminConsoleCopy.NoValue);
        var editHtml = plan is null || days is null ? null : AdminEditPage.PauseLimitSetting(plan, days.Value);
        html.Append(editHtml is null
            ? $"<div class=\"detail\"><dt>{E(AdminConsoleCopy.PauseLimit)}</dt><dd>{valueHtml}</dd></div>"
            : $"<div class=\"detail editable\"><dt>{E(AdminConsoleCopy.PauseLimit)}</dt><dd><div class=\"view\">{valueHtml}</div>{editHtml}</dd></div>");
        AppendUpdated(html, record);
        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }
}
