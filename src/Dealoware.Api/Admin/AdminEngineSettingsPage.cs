using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Admin;

/// <summary>
/// Screen S-E1 "Engine settings" at /admin/settings/engine (T10 spec §8.3),
/// one call to the signed-in shell (<see cref="AdminSignedInPage"/>). It holds
/// one setting in T10, the listing limit; T22 adds its three to this page.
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
        var editable = detail is { EditToken: not null }
                       && detail.Dto.ContainsKey("value")
                       && detail.Dto.TryGetValue("id", out var id) && id is Guid
                       && policy.Evaluate(principal, FieldClass.EngineSettingValue, FieldAction.Write, FieldResourceContext.ForSelfProfile(string.Empty));
        var plan = editable
            ? new AdminEditPage.Plan(detail!.EditToken!, false, false, false, false, false, false, false, false, false, ListingLimit: true)
            : null;

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavEngineSettings),
            Heading = AdminConsoleCopy.NavEngineSettings,
            Section = AdminConsoleSection.EngineSettings,
            BodyHtml = Body(detail, plan),
            Scripts = plan is null ? [] : [AdminSignedOutPage.DomScriptPath, AdminEditPage.ScriptPath]
        });
    }

    private static string Body(AdminReadEndpoints.Detail? detail, AdminEditPage.Plan? plan)
    {
        var record = detail?.Dto;
        var limit = record is not null && record.TryGetValue("value", out var v) && v is int n ? n : (int?)null;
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
        if (record is not null && record.ContainsKey("updatedAt"))
        {
            var updated = record["updatedAt"] is DateTimeOffset at ? AdminListPages.TimeHtml(at) : E(AdminConsoleCopy.NoValue);
            html.Append($"<div class=\"detail\"><dt>{E(AdminConsoleCopy.ColumnUpdated)}</dt><dd>{updated}</dd></div>");
        }

        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }
}
