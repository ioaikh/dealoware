using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Admin;

/// <summary>
/// Screen S-E1 "Engine settings" at /admin/settings/engine (T10 spec §8.3),
/// one call to the signed-in shell (<see cref="AdminSignedInPage"/>). It holds
/// two settings, each its own record in the edit pattern below, with its own
/// edit token, Edit, PATCH and errors: the listing limit (T10, <c>#record</c>)
/// and the pause limit (T13 spec §11.4, <c>#record-pause</c>, whose parts'
/// ids end in <see cref="PauseSuffix"/>). T18 (task document §2.12) adds the five speed
/// limits, each a record of its own whose parts' ids end in <see cref="SpeedSuffix"/> of its key;
/// with no row stored, each shows the default the engine uses, says so, and offers the change that
/// stores it. T22 (task document 2.9) adds the assistant's four under a heading of their own,
/// "The assistant", each a record whose parts' ids end in <see cref="AssistantSuffix"/> of its key,
/// built as the speed limits ("every accept waits" as two radio buttons, On and Off). T61 (task
/// document 3.3) adds the field checks' five under the heading "Field checks", each a record whose
/// parts' ids end in <see cref="FieldCheckSuffix"/> of its key; what each does, and for an outside
/// service what is sent and to whom, stands beside it as text, in view before anyone edits.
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

    /// <summary>The pause limit's record's suffix: every id of its parts ends with it.</summary>
    public const string PauseSuffix = "-pause";

    /// <summary>T18: a speed limit's record's suffix, from its key.</summary>
    public static string SpeedSuffix(string key) => "-" + key;

    /// <summary>T22: an assistant setting's record's suffix, from its key.</summary>
    public static string AssistantSuffix(string key) => "-" + key;

    /// <summary>T61: a field check setting's record's suffix, from its key.</summary>
    public static string FieldCheckSuffix(string key) => "-" + key;

    /// <summary>T61: the id of the heading "Field checks", which screen S-E3 links to.</summary>
    public const string FieldChecksHeadingId = "field-checks-heading";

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
        var pausePlan = Editable(pause, policy, principal)
            ? new AdminEditPage.Plan(pause!.EditToken!, false, false, false, false, false, false, false, false, false, PauseLimit: true, Suffix: PauseSuffix)
            : null;

        // T18: the five speed limits, each with its default when no row is stored.
        var speedSettings = http.RequestServices.GetRequiredService<Dealoware.Infrastructure.Speed.SpeedSettings>();
        var speedHtml = new StringBuilder();
        var speedEditable = false;
        foreach (var key in Dealoware.Domain.Speed.SpeedLimit.Keys)
        {
            var speed = await AdminEngineSettingsEndpoints.ReadSpeedLimitAsync(key, db, policy, principal, http.RequestServices, cancellationToken);
            var speedPlan = Editable(speed, policy, principal)
                ? new AdminEditPage.Plan(speed.EditToken!, false, false, false, false, false, false, false, false, false, Suffix: SpeedSuffix(key), SpeedLimitKey: key)
                : null;
            speedEditable |= speedPlan is not null;
            speedHtml.Append(SpeedLimitBody(key, speed, speedPlan, speedSettings.DefaultOf(key)));
        }

        // T22 (task document 2.9): the assistant's four, under their own heading.
        speedHtml.Append($"<h2 id=\"assistant-heading\">{E(AdminConsoleCopy.AssistantHeading)}</h2>");
        foreach (var key in AssistantSetting.Keys)
        {
            var setting = await AdminEngineSettingsEndpoints.ReadAssistantSettingAsync(key, db, policy, principal, http.RequestServices, cancellationToken);
            var settingPlan = Editable(setting, policy, principal)
                ? new AdminEditPage.Plan(setting.EditToken!, false, false, false, false, false, false, false, false, false, Suffix: AssistantSuffix(key), AssistantSettingKey: key)
                : null;
            speedEditable |= settingPlan is not null;
            speedHtml.Append(AssistantSettingBody(key, setting, settingPlan));
        }

        // T61 (task document 3.3): the field checks' five, under theirs.
        speedHtml.Append($"<h2 id=\"{FieldChecksHeadingId}\">{E(AdminConsoleCopy.FieldChecksHeading)}</h2>");
        foreach (var key in FieldCheckSetting.Keys)
        {
            var setting = await AdminEngineSettingsEndpoints.ReadFieldCheckSettingAsync(key, db, policy, principal, http.RequestServices, cancellationToken);
            var settingPlan = Editable(setting, policy, principal)
                ? new AdminEditPage.Plan(setting.EditToken!, false, false, false, false, false, false, false, false, false, Suffix: FieldCheckSuffix(key), FieldCheckSettingKey: key)
                : null;
            speedEditable |= settingPlan is not null;
            speedHtml.Append(FieldCheckSettingBody(key, setting, settingPlan));
        }

        return AdminSignedInPage.Render(http, antiforgery, new AdminSignedInPageContent
        {
            Title = AdminConsoleCopy.Title(AdminConsoleCopy.NavEngineSettings),
            Heading = AdminConsoleCopy.NavEngineSettings,
            Section = AdminConsoleSection.EngineSettings,
            BodyHtml = Body(detail, plan) + PauseLimitBody(pause, pausePlan) + speedHtml,
            Scripts = plan is null && pausePlan is null && !speedEditable ? [] : [AdminSignedOutPage.DomScriptPath, AdminEditPage.ScriptPath]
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

    /// <summary>
    /// S-E1's second row (T13 spec §11.4): the pause limit in days, a record of its own in the
    /// same pattern, its hint under its input. With the row missing, the default and the
    /// sentence that says so, and no change offered.
    /// </summary>
    private static string PauseLimitBody(AdminReadEndpoints.Detail? detail, AdminEditPage.Plan? plan)
    {
        var record = detail?.Dto;
        var days = ValueOf(record);
        var html = new StringBuilder(4096);
        if (record is null)
            html.Append($"<p id=\"pause-limit-missing\" class=\"hint\">{E(AdminConsoleCopy.PauseLimitSettingMissing(EngineSetting.PauseLimitDefaultDays))}</p>");
        if (plan is not null)
            html.Append(AdminEditPage.StartSetting((Guid)record!["id"]!, AdminEngineSettingsEndpoints.PauseLimitPath, plan, AdminConsoleCopy.EditPauseLimit));

        html.Append($"<dl id=\"details{PauseSuffix}\" class=\"details\">");
        var shown = days ?? (record is null ? EngineSetting.PauseLimitDefaultDays : null);
        var valueHtml = shown is { } value ? E(AdminConsoleCopy.PauseLimitDays(value)) : E(AdminConsoleCopy.NoValue);
        var editHtml = plan is null || days is null ? null : AdminEditPage.PauseLimitSetting(plan, days.Value);
        html.Append(editHtml is null
            ? $"<div class=\"detail\"><dt>{E(AdminConsoleCopy.PauseLimit)}</dt><dd>{valueHtml}</dd></div>"
            : $"<div class=\"detail editable\"><dt>{E(AdminConsoleCopy.PauseLimit)}</dt><dd><div class=\"view\">{valueHtml}</div>{editHtml}</dd></div>");
        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }

    /// <summary>
    /// T22 (task document 2.9): one assistant setting, a record of its own, as a speed limit. With no
    /// row stored (version 0), the default and the sentence that says so; the change is offered and
    /// stores the row.
    /// </summary>
    private static string AssistantSettingBody(string key, AdminReadEndpoints.Detail detail, AdminEditPage.Plan? plan)
    {
        var record = detail.Dto;
        var x = AssistantSuffix(key);
        var waits = key == AssistantSetting.EveryAcceptWaitsKey;
        var html = new StringBuilder(4096);
        var missing = record.TryGetValue("version", out var version) ? version is 0u : record.GetValueOrDefault("updatedAt") is null;
        if (missing)
        {
            var sentence = waits
                ? AdminConsoleCopy.EveryAcceptWaitsSettingMissing
                : AdminConsoleCopy.SpeedLimitSettingMissing(AssistantSetting.DefaultOf(key));
            html.Append($"<p id=\"assistant-missing{x}\" class=\"hint\">{E(sentence)}</p>");
        }

        if (plan is not null)
            html.Append(AdminEditPage.StartSetting((Guid)record["id"]!, AdminEngineSettingsEndpoints.AssistantPaths[key], plan, AdminConsoleCopy.EditAssistantSetting(key)));

        html.Append($"<dl id=\"details{x}\" class=\"details\">");
        string? valueHtml;
        string? editHtml;
        if (waits)
        {
            var on = record.TryGetValue("value", out var v) && v is string text ? (bool?)AssistantSetting.EveryAcceptWaitsFrom(text) : null;
            valueHtml = E(on switch { true => AdminConsoleCopy.EveryAcceptWaitsOn, false => AdminConsoleCopy.EveryAcceptWaitsOff, null => AdminConsoleCopy.NoValue });
            editHtml = plan is null || on is null ? null : AdminEditPage.EveryAcceptWaitsSetting(plan, on.Value);
        }
        else
        {
            var limit = ValueOf(record);
            valueHtml = limit is { } value ? E(value.ToString("N0", CultureInfo.InvariantCulture)) : E(AdminConsoleCopy.NoValue);
            editHtml = plan is null || limit is null ? null : AdminEditPage.AssistantLimitSetting(plan, limit.Value);
        }

        var name = E(AdminConsoleCopy.AssistantSettingName(key));
        html.Append(editHtml is null
            ? $"<div class=\"detail\"><dt>{name}</dt><dd>{valueHtml}</dd></div>"
            : $"<div class=\"detail editable\"><dt>{name}</dt><dd><div class=\"view\">{valueHtml}</div>{editHtml}</dd></div>");
        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }

    /// <summary>
    /// T61 (task document 3.3): one field check setting, a record of its own, as an assistant
    /// setting. Its words come first, always in view: for an outside service they say what is sent
    /// and to whom. With no row stored, the default and the sentence that says so.
    /// </summary>
    private static string FieldCheckSettingBody(string key, AdminReadEndpoints.Detail detail, AdminEditPage.Plan? plan)
    {
        var record = detail.Dto;
        var x = FieldCheckSuffix(key);
        var calls = key == FieldCheckSetting.DailyCallsKey;
        var html = new StringBuilder(4096);
        html.Append($"<p id=\"field-check-about{x}\">{E(AdminConsoleCopy.FieldCheckSettingAbout(key))}</p>");
        var missing = record.TryGetValue("version", out var version) ? version is 0u : record.GetValueOrDefault("updatedAt") is null;
        if (missing)
        {
            var sentence = calls
                ? AdminConsoleCopy.SpeedLimitSettingMissing(FieldCheckSetting.DailyCallsDefault)
                : AdminConsoleCopy.SwitchSettingMissing(on: FieldCheckSetting.IsContactCheckKey(key));
            html.Append($"<p id=\"field-check-missing{x}\" class=\"hint\">{E(sentence)}</p>");
        }

        if (plan is not null)
            html.Append(AdminEditPage.StartSetting((Guid)record["id"]!, AdminEngineSettingsEndpoints.FieldCheckPaths[key], plan, AdminConsoleCopy.EditFieldCheckSetting(key)));

        html.Append($"<dl id=\"details{x}\" class=\"details\">");
        string valueHtml;
        string? editHtml;
        if (calls)
        {
            var limit = ValueOf(record);
            valueHtml = E(limit is { } value ? value.ToString("N0", CultureInfo.InvariantCulture) : AdminConsoleCopy.NoValue);
            editHtml = plan is null || limit is null ? null : AdminEditPage.FieldCheckDailyCalls(plan, limit.Value);
        }
        else
        {
            var on = record.TryGetValue("value", out var v) && v is string text ? (bool?)(text == FieldCheckSetting.On) : null;
            valueHtml = E(on switch { true => AdminConsoleCopy.SettingOn, false => AdminConsoleCopy.SettingOff, null => AdminConsoleCopy.NoValue });
            editHtml = plan is null || on is null ? null : AdminEditPage.FieldCheckSwitch(plan, on.Value);
        }

        var name = E(AdminConsoleCopy.FieldCheckSettingName(key));
        html.Append(editHtml is null
            ? $"<div class=\"detail\"><dt>{name}</dt><dd>{valueHtml}</dd></div>"
            : $"<div class=\"detail editable\"><dt>{name}</dt><dd><div class=\"view\">{valueHtml}</div>{editHtml}</dd></div>");
        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }

    /// <summary>
    /// T18 (task document §2.12): one speed limit, a record of its own in the same pattern. With
    /// no row stored (version 0), the default and the sentence that says so; the change is offered
    /// and stores the row.
    /// </summary>
    private static string SpeedLimitBody(string key, AdminReadEndpoints.Detail detail, AdminEditPage.Plan? plan, int defaultValue)
    {
        var record = detail.Dto;
        var x = SpeedSuffix(key);
        var limit = ValueOf(record);
        var html = new StringBuilder(4096);
        var missing = record.TryGetValue("version", out var version) ? version is 0u : record.GetValueOrDefault("updatedAt") is null;
        if (missing)
            html.Append($"<p id=\"speed-missing{x}\" class=\"hint\">{E(AdminConsoleCopy.SpeedLimitSettingMissing(defaultValue))}</p>");
        if (plan is not null)
            html.Append(AdminEditPage.StartSetting((Guid)record["id"]!, AdminEngineSettingsEndpoints.SpeedPaths[key], plan, AdminConsoleCopy.EditSpeedLimit(key)));

        html.Append($"<dl id=\"details{x}\" class=\"details\">");
        var valueHtml = limit is { } value ? E(value.ToString("N0", CultureInfo.InvariantCulture)) : E(AdminConsoleCopy.NoValue);
        var editHtml = plan is null || limit is null ? null : AdminEditPage.SpeedLimitSetting(plan, limit.Value);
        var name = E(AdminConsoleCopy.SpeedLimitName(key));
        html.Append(editHtml is null
            ? $"<div class=\"detail\"><dt>{name}</dt><dd>{valueHtml}</dd></div>"
            : $"<div class=\"detail editable\"><dt>{name}</dt><dd><div class=\"view\">{valueHtml}</div>{editHtml}</dd></div>");
        html.Append("</dl>");
        if (plan is not null)
            html.Append(AdminEditPage.End(plan));
        return html.ToString();
    }
}
