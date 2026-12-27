using System.Security.Claims;
using System.Text.Json;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T10 (spec §8.3, A6 for the listing limit only): the engine's listing-limit
/// setting, read and changed by the Core owner at
/// <see cref="ListingLimitPath"/>; T13 (spec §11.4): the pause limit, built
/// exactly as it, at <see cref="PauseLimitPath"/>. Behind the signed-in session, and, as every
/// PATCH under /admin, behind the Origin gate and the anti-forgery token of
/// <see cref="AdminSessionMiddleware"/>. The page is
/// <see cref="AdminEngineSettingsPage"/> (screen S-E1).
/// <para>
/// The change is the admin edit's own (<see cref="AdminEditEndpoints"/>):
/// the same checks in the same order, the same replies (200 with the setting
/// and its new <c>ETag</c>; 428 without <c>If-Match</c>; 409 when stale; the
/// generic 400; 400 with a <c>fields</c> map when the value breaks the rule),
/// the same claim on the row inside the transaction, and one
/// <c>entity_edit</c> audit row stored with the change or not at all. The
/// audit row's record type is <c>EngineSetting</c>, its id the row's, and its
/// before and after hold the value as stored (text) and the version.
/// </para>
/// <para>
/// The row is found by its key, as the engine finds it at a create
/// (<see cref="IEngineSettingRepository"/>): one handle, so the
/// console always shows and changes the value the engine uses.
/// </para>
/// <para>
/// T18 (task document §2.12): the five speed limits at <c>BasePath/{key}</c>
/// (<see cref="SpeedPaths"/>), built as the two above, each a whole number from its minimum (<c>SpeedLimit.MinOf</c>) to 1,000,000.
/// No row is seeded: while there is none, the read gives the default the engine uses, with the
/// edit token of a row at version 0, and the first change stores the row (version 1) with its
/// audit row; a second first change at once finds the row stored and is 409.
/// </para>
/// <para>
/// T22 (task document 2.9; A6) and T47 (2.9): the assistant's settings at <c>BasePath/{key}</c>
/// (<see cref="AssistantPaths"/>), built as the speed limits, none seeded: a switch
/// (<see cref="AssistantSetting.IsSwitch"/>: "every accept waits", "private additions wait")
/// takes the text <c>on</c> or <c>off</c> and reads as the one in force (on for a missing row or any
/// value but <c>off</c>); the three limits take a whole number in their range
/// (<see cref="AssistantSetting.MinOf"/> to <see cref="AssistantSetting.MaxOf"/>) and read as the
/// limit in force (the default for a missing or bad row).
/// </para>
/// <para>
/// T61 (task document 2.2, 2.4, 3.3; A6): the five field check settings at <c>BasePath/{key}</c>
/// (<see cref="FieldCheckPaths"/>), built the same way, none seeded: the two contact checks and the
/// two outside services take the text <c>on</c> or <c>off</c> and read as the one in force; the daily
/// cap takes a whole number from 0 to 100,000. An outside service is turned on only while the
/// engine has its key: without one, 400 with a sentence, and nothing changes.
/// </para>
/// </summary>
public static class AdminEngineSettingsEndpoints
{
    public const string BasePath = "/admin/api/settings/engine";
    public const string ListingLimitPath = BasePath + "/listing-limit";

    /// <summary>T13 (spec §11.4): the pause limit's read and change.</summary>
    public const string PauseLimitPath = BasePath + "/pause-limit";

    /// <summary>T18 (task document §2.12): each speed limit's read and change, by its key.</summary>
    public static readonly IReadOnlyDictionary<string, string> SpeedPaths =
        Dealoware.Domain.Speed.SpeedLimit.Keys.ToDictionary(key => key, key => BasePath + "/" + key, StringComparer.Ordinal);

    /// <summary>T22 (task document 2.9): each assistant setting's read and change, by its key.</summary>
    public static readonly IReadOnlyDictionary<string, string> AssistantPaths =
        AssistantSetting.Keys.ToDictionary(key => key, key => BasePath + "/" + key, StringComparer.Ordinal);

    /// <summary>T61 (task document 3.3): each field check setting's read and change, by its key.</summary>
    public static readonly IReadOnlyDictionary<string, string> FieldCheckPaths =
        FieldCheckSetting.Keys.ToDictionary(key => key, key => BasePath + "/" + key, StringComparer.Ordinal);

    /// <summary>The audit row's record type, as the audit viewer offers it.</summary>
    public const string AuditEntityType = "EngineSetting";

    /// <summary>The one key a change may name: the value.</summary>
    private static readonly Dictionary<string, AdminEditEndpoints.Key> ValueKeys = new(StringComparer.Ordinal)
    {
        ["value"] = new(FieldClass.EngineSettingValue, HasEditPath: true)
    };

    /// <summary>One setting of S-E1: its key, its rule, its refusal and its projection.</summary>
    /// <param name="Parse">The value sent, as the row stores it (text), or null when the rule refuses it.</param>
    /// <param name="MissingRowId">
    /// T18: set for a setting with no seeded row; a missing row then reads as the default and the
    /// first change stores it under this id. Null: a missing row is 404, as before.
    /// </param>
    /// <param name="Refuse">
    /// T61: the sentence that refuses a value the rule allows, for what the engine has or has not
    /// (a service's key); null when nothing is in its way.
    /// </param>
    private sealed record Kind(
        string Key,
        Func<JsonElement, string?> Parse,
        string Invalid,
        Func<EngineSetting, IFieldPolicy, FieldPrincipal, IServiceProvider, Dictionary<string, object?>> Project,
        Guid? MissingRowId = null,
        Func<string, IServiceProvider, string?>? Refuse = null);

    private static readonly Kind ListingLimit = new(
        EngineSetting.ListingLimitKey,
        value => AdminEditEndpoints.TryListingLimit(value, out var limit) ? EngineSetting.ListingLimitText(limit) : null,
        AdminEditCopy.ListingLimitInvalid,
        (setting, policy, principal, _) => AdminReadProjection.ListingLimitSetting(setting, policy, principal));

    private static readonly Kind PauseLimit = new(
        EngineSetting.PauseLimitKey,
        value => AdminEditEndpoints.TryPauseLimit(value, out var days) ? EngineSetting.PauseLimitText(days) : null,
        AdminEditCopy.PauseLimitInvalid,
        (setting, policy, principal, _) => AdminReadProjection.PauseLimitSetting(setting, policy, principal));

    /// <summary>T18: the five speed limits, by key.</summary>
    private static readonly IReadOnlyDictionary<string, Kind> SpeedKinds = Dealoware.Domain.Speed.SpeedLimit.Keys.ToDictionary(
        key => key,
        key => new Kind(
            key,
            value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var limit) && Dealoware.Domain.Speed.SpeedLimit.IsLimit(key, limit)
                ? Dealoware.Domain.Speed.SpeedLimit.Text(limit)
                : null,
            AdminEditCopy.SpeedLimitInvalid(key),
            (setting, policy, principal, services) => AdminReadProjection.SpeedSetting(
                setting,
                Dealoware.Domain.Speed.SpeedLimit.Parse(key, setting.Value)
                    ?? services.GetRequiredService<Dealoware.Infrastructure.Speed.SpeedSettings>().DefaultOf(key),
                policy,
                principal),
            Dealoware.Domain.Speed.SpeedLimit.RowIds[key]),
        StringComparer.Ordinal);

    /// <summary>
    /// T22 (task document 2.9), T47 (2.9): the assistant's settings, by key. A switch takes the JSON
    /// text <c>on</c> or <c>off</c>, exactly; each limit a whole number in its range.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Kind> AssistantKinds = AssistantSetting.Keys.ToDictionary(
        key => key,
        key => AssistantSetting.IsSwitch(key)
            ? new Kind(
                key,
                value => value.ValueKind == JsonValueKind.String && AssistantSetting.IsSwitchValue(value.GetString())
                    ? value.GetString()
                    : null,
                AdminEditCopy.AssistantSwitchInvalid(key),
                (setting, policy, principal, _) => AdminReadProjection.TextSetting(
                    setting, AssistantSetting.SwitchText(AssistantSetting.SwitchFrom(setting.Value)), policy, principal),
                AssistantSetting.RowIds[key])
            : new Kind(
                key,
                value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var limit) && AssistantSetting.IsLimit(key, limit)
                    ? AssistantSetting.Text(limit)
                    : null,
                AdminEditCopy.AssistantLimitInvalid(key),
                (setting, policy, principal, _) => AdminReadProjection.AssistantLimitSetting(
                    setting, AssistantSetting.LimitFrom(key, setting.Value), policy, principal),
                AssistantSetting.RowIds[key]),
        StringComparer.Ordinal);

    /// <summary>
    /// T61 (task document 2.2, 2.4, 3.3): the five field check settings, by key: four that take the
    /// JSON text <c>on</c> or <c>off</c>, exactly, and the daily cap, a whole number in its range.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Kind> FieldCheckKinds = FieldCheckSetting.Keys.ToDictionary(
        key => key,
        key => key == FieldCheckSetting.DailyCallsKey
            ? new Kind(
                key,
                value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var calls)
                         && calls is >= FieldCheckSetting.DailyCallsMin and <= FieldCheckSetting.DailyCallsMax
                    ? calls.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : null,
                AdminEditCopy.FieldCheckDailyCallsInvalid,
                (setting, policy, principal, _) => AdminReadProjection.AssistantLimitSetting(
                    setting, FieldCheckSetting.DailyCallsFrom(setting.Value), policy, principal),
                FieldCheckSetting.RowIds[key])
            : new Kind(
                key,
                value => value.ValueKind == JsonValueKind.String && FieldCheckSetting.IsValue(key, value.GetString())
                    ? value.GetString()
                    : null,
                AdminEditCopy.FieldCheckSwitchInvalid,
                (setting, policy, principal, _) => AdminReadProjection.TextSetting(
                    setting, SwitchFrom(key, setting.Value) ? FieldCheckSetting.On : FieldCheckSetting.Off, policy, principal),
                FieldCheckSetting.RowIds[key],
                (value, services) => FieldCheckSetting.IsServiceKey(key) && value == FieldCheckSetting.On
                                     && !AdminFieldChecksEndpoints.HasKey(services, AdapterOf(key))
                    ? AdminEditCopy.FieldCheckNoKey
                    : null),
        StringComparer.Ordinal);

    /// <summary>
    /// Whether a field check switch is on, as a write reads it: the contact checks unless "off", the
    /// services only when "on". A row not stored yet has the empty value, which is the default of each.
    /// </summary>
    internal static bool SwitchFrom(string key, string value)
        => FieldCheckSetting.IsServiceKey(key) ? FieldCheckSetting.ServiceFrom(value) : FieldCheckSetting.ContactCheckFrom(value);

    private static string AdapterOf(string key)
        => Dealoware.Domain.FieldChecks.FieldCheckAdapters.Outside.Single(adapter => AdminFieldChecksEndpoints.SwitchOf(adapter) == key);

    public static void MapAdminEngineSettings(this WebApplication app)
    {
        var api = app.MapGroup(BasePath)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);

        api.MapGet("/listing-limit", GetListingLimit).WithName("AdminGetListingLimit");
        api.MapPatch("/listing-limit", PatchListingLimit).WithName("AdminPatchListingLimit");
        api.MapGet("/pause-limit", GetPauseLimit).WithName("AdminGetPauseLimit");
        api.MapPatch("/pause-limit", PatchPauseLimit).WithName("AdminPatchPauseLimit");

        // T18 (task document §2.12): the five speed limits; T22 and T47 (2.9): the assistant's; T61
        // (task document 3.3): the field checks' five.
        foreach (var kind in SpeedKinds.Values.Concat(AssistantKinds.Values).Concat(FieldCheckKinds.Values))
        {
            api.MapGet("/" + kind.Key, (HttpContext context, DealowareDbContext db, IFieldPolicy fieldPolicy, CancellationToken cancellationToken)
                    => GetAsync(kind, context, db, fieldPolicy, cancellationToken))
                .WithName("AdminGetSetting-" + kind.Key);
            api.MapPatch("/" + kind.Key, (HttpContext context, DealowareDbContext db, IFieldPolicy fieldPolicy, IAdminAuditUnitOfWork unitOfWork,
                        IAdminAuditRecorder recorder, IAdminClock clock, CancellationToken cancellationToken)
                    => PatchAsync(kind, context, db, fieldPolicy, unitOfWork, recorder, clock, cancellationToken))
                .WithName("AdminPatchSetting-" + kind.Key);
        }
    }

    private static Task<IResult> GetListingLimit(HttpContext context, DealowareDbContext db, IFieldPolicy fieldPolicy, CancellationToken cancellationToken)
        => GetAsync(ListingLimit, context, db, fieldPolicy, cancellationToken);

    private static Task<IResult> GetPauseLimit(HttpContext context, DealowareDbContext db, IFieldPolicy fieldPolicy, CancellationToken cancellationToken)
        => GetAsync(PauseLimit, context, db, fieldPolicy, cancellationToken);

    private static async Task<IResult> GetAsync(
        Kind kind,
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var email = context.User.FindFirstValue(ClaimTypes.Email)
                    ?? context.User.FindFirstValue(ClaimTypes.Name)
                    ?? string.Empty;
        if (string.IsNullOrEmpty(email) || !context.User.IsInRole(AdminSessionMiddleware.CoreOwnerRole))
            return AdminDeny.UnauthorizedResult();

        return AdminReadEndpoints.DetailResult(
            context, await ReadAsync(kind, db, fieldPolicy, AdminReadProjection.CoreOwnerFrom(context), context.RequestServices, cancellationToken));
    }

    /// <summary>
    /// The setting as the read gives it, with its edit token (null where the
    /// policy does not let the reader see the version), or null when its row
    /// is missing; the engine then uses the default (spec §8.2). Found by its
    /// key, as the engine finds it.
    /// </summary>
    internal static Task<AdminReadEndpoints.Detail?> ReadListingLimitAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        CancellationToken cancellationToken)
        => ReadAsync(ListingLimit, db, fieldPolicy, principal, services: null, cancellationToken);

    /// <summary>T13 (spec §11.4): the pause limit, as <see cref="ReadListingLimitAsync"/>.</summary>
    internal static Task<AdminReadEndpoints.Detail?> ReadPauseLimitAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        CancellationToken cancellationToken)
        => ReadAsync(PauseLimit, db, fieldPolicy, principal, services: null, cancellationToken);

    /// <summary>
    /// T18 (task document §2.12): a speed limit, as <see cref="ReadListingLimitAsync"/>; never null:
    /// with no row, the default the engine uses, and the edit token of a row at version 0.
    /// </summary>
    internal static async Task<AdminReadEndpoints.Detail> ReadSpeedLimitAsync(
        string key,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        IServiceProvider services,
        CancellationToken cancellationToken)
        => (await ReadAsync(SpeedKinds[key], db, fieldPolicy, principal, services, cancellationToken))!;

    /// <summary>T22 (task document 2.9): an assistant setting, as <see cref="ReadSpeedLimitAsync"/>; never null.</summary>
    internal static async Task<AdminReadEndpoints.Detail> ReadAssistantSettingAsync(
        string key,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        IServiceProvider services,
        CancellationToken cancellationToken)
        => (await ReadAsync(AssistantKinds[key], db, fieldPolicy, principal, services, cancellationToken))!;

    /// <summary>T61 (task document 3.3): a field check setting, as <see cref="ReadSpeedLimitAsync"/>; never null.</summary>
    internal static async Task<AdminReadEndpoints.Detail> ReadFieldCheckSettingAsync(
        string key,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        IServiceProvider services,
        CancellationToken cancellationToken)
        => (await ReadAsync(FieldCheckKinds[key], db, fieldPolicy, principal, services, cancellationToken))!;

    private static async Task<AdminReadEndpoints.Detail?> ReadAsync(
        Kind kind,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        IServiceProvider? services,
        CancellationToken cancellationToken)
    {
        var setting = await db.EngineSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == kind.Key, cancellationToken);
        if (setting is null && kind.MissingRowId is { } missingId)
            setting = EngineSetting.Unsaved(missingId, kind.Key);
        if (setting is null)
            return null;

        return new AdminReadEndpoints.Detail(
            kind.Project(setting, fieldPolicy, principal, services!),
            AdminReadProjection.CanReadEditToken(fieldPolicy, principal) ? AdminEditToken.For(setting) : null);
    }

    private static Task<IResult> PatchListingLimit(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
        => PatchAsync(ListingLimit, context, db, fieldPolicy, unitOfWork, recorder, clock, cancellationToken);

    private static Task<IResult> PatchPauseLimit(
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
        => PatchAsync(PauseLimit, context, db, fieldPolicy, unitOfWork, recorder, clock, cancellationToken);

    private static async Task<IResult> PatchAsync(
        Kind kind,
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        var (request, refusal) = await AdminEditEndpoints.ReadRequestAsync(context, fieldPolicy, ValueKeys, cancellationToken);
        if (request is null)
            return refusal!;

        if (kind.Parse(request.Fields["value"]) is not { } value)
        {
            return AdminDeny.ValidationResult(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["value"] = kind.Invalid
            });
        }

        if (kind.Refuse?.Invoke(value, context.RequestServices) is { } refused)
        {
            return AdminDeny.ValidationResult(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["value"] = refused
            });
        }

        var setting = await db.EngineSettings
            .FirstOrDefaultAsync(s => s.Key == kind.Key, cancellationToken);
        if (setting is null && kind.MissingRowId is { } missingId)
            return await PatchMissingAsync(kind, missingId, value, request, context, db, fieldPolicy, unitOfWork, recorder, clock, cancellationToken);
        if (setting is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(setting)))
            return AdminDeny.ConflictResult();

        // The row as this write was prepared against it.
        var id = setting.Id;
        var version = setting.Version;
        var hadValue = setting.Value;
        var wasUpdatedAt = setting.UpdatedAt;

        if (string.Equals(value, hadValue, StringComparison.Ordinal))
            return AdminEditEndpoints.NoChanges(db);

        // Before and after as stored: a value written by hand that is not in the rule shows as
        // it was, and saving the default over it is a change, not "No changes".
        var now = AdminEditEndpoints.EditTime(clock);
        setting.Edit(value, now);
        var audit = AdminEditEndpoints.Audit(
            context, request, recorder, fieldPolicy, AuditEntityType, id,
            new Dictionary<FieldClass, object?> { [FieldClass.EngineSettingValue] = hadValue },
            version,
            new Dictionary<FieldClass, object?> { [FieldClass.EngineSettingValue] = value },
            setting.Version,
            correlationId: null,
            now);

        return await AdminEditEndpoints.SaveAsync(
            context,
            db,
            unitOfWork,
            [audit],
            ct => AdminEditEndpoints.ClaimAsync(
                db.EngineSettings
                    .Where(s => s.Id == id
                                && s.Version == version
                                && s.Value == hadValue
                                && s.UpdatedAt == wasUpdatedAt)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, x => x.Version), ct)),
            () => ReadAsync(kind, db, fieldPolicy, request.Principal, context.RequestServices, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// T18 (task document §2.12): the first change of a setting with no row. The token must be the
    /// one the read gave for the missing row (version 0); the row is stored at version 1 with its
    /// audit row, whose before holds no value. A row stored meanwhile by another change makes the
    /// insert fail on the row's fixed id: 409, nothing written.
    /// </summary>
    private static async Task<IResult> PatchMissingAsync(
        Kind kind,
        Guid id,
        string value,
        AdminEditEndpoints.EditRequest request,
        HttpContext context,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        var setting = EngineSetting.Unsaved(id, kind.Key);
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(setting)))
            return AdminDeny.ConflictResult();

        var now = AdminEditEndpoints.EditTime(clock);
        setting.Edit(value, now);
        db.EngineSettings.Add(setting);
        var audit = AdminEditEndpoints.Audit(
            context, request, recorder, fieldPolicy, AuditEntityType, id,
            new Dictionary<FieldClass, object?> { [FieldClass.EngineSettingValue] = null },
            0,
            new Dictionary<FieldClass, object?> { [FieldClass.EngineSettingValue] = value },
            setting.Version,
            correlationId: null,
            now);

        try
        {
            return await AdminEditEndpoints.SaveAsync(
                context,
                db,
                unitOfWork,
                [audit],
                _ => Task.CompletedTask,
                () => ReadAsync(kind, db, fieldPolicy, request.Principal, context.RequestServices, cancellationToken),
                cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return AdminDeny.ConflictResult();
        }
    }
}
