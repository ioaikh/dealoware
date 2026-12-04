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
/// </summary>
public static class AdminEngineSettingsEndpoints
{
    public const string BasePath = "/admin/api/settings/engine";
    public const string ListingLimitPath = BasePath + "/listing-limit";

    /// <summary>T13 (spec §11.4): the pause limit's read and change.</summary>
    public const string PauseLimitPath = BasePath + "/pause-limit";

    /// <summary>The audit row's record type, as the audit viewer offers it.</summary>
    public const string AuditEntityType = "EngineSetting";

    /// <summary>The one key a change may name: the value.</summary>
    private static readonly Dictionary<string, AdminEditEndpoints.Key> ValueKeys = new(StringComparer.Ordinal)
    {
        ["value"] = new(FieldClass.EngineSettingValue, HasEditPath: true)
    };

    /// <summary>One setting of S-E1: its key, its rule, its refusal and its projection.</summary>
    private sealed record Kind(
        string Key,
        Func<JsonElement, int?> Parse,
        string Invalid,
        Func<int, string> Text,
        Func<EngineSetting, IFieldPolicy, FieldPrincipal, Dictionary<string, object?>> Project);

    private static readonly Kind ListingLimit = new(
        EngineSetting.ListingLimitKey,
        value => AdminEditEndpoints.TryListingLimit(value, out var limit) ? limit : null,
        AdminEditCopy.ListingLimitInvalid,
        EngineSetting.ListingLimitText,
        AdminReadProjection.ListingLimitSetting);

    private static readonly Kind PauseLimit = new(
        EngineSetting.PauseLimitKey,
        value => AdminEditEndpoints.TryPauseLimit(value, out var days) ? days : null,
        AdminEditCopy.PauseLimitInvalid,
        EngineSetting.PauseLimitText,
        AdminReadProjection.PauseLimitSetting);

    public static void MapAdminEngineSettings(this WebApplication app)
    {
        var api = app.MapGroup(BasePath)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);

        api.MapGet("/listing-limit", GetListingLimit).WithName("AdminGetListingLimit");
        api.MapPatch("/listing-limit", PatchListingLimit).WithName("AdminPatchListingLimit");
        api.MapGet("/pause-limit", GetPauseLimit).WithName("AdminGetPauseLimit");
        api.MapPatch("/pause-limit", PatchPauseLimit).WithName("AdminPatchPauseLimit");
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
            context, await ReadAsync(kind, db, fieldPolicy, AdminReadProjection.CoreOwnerFrom(context), cancellationToken));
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
        => ReadAsync(ListingLimit, db, fieldPolicy, principal, cancellationToken);

    /// <summary>T13 (spec §11.4): the pause limit, as <see cref="ReadListingLimitAsync"/>.</summary>
    internal static Task<AdminReadEndpoints.Detail?> ReadPauseLimitAsync(
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        CancellationToken cancellationToken)
        => ReadAsync(PauseLimit, db, fieldPolicy, principal, cancellationToken);

    private static async Task<AdminReadEndpoints.Detail?> ReadAsync(
        Kind kind,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        FieldPrincipal principal,
        CancellationToken cancellationToken)
    {
        var setting = await db.EngineSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == kind.Key, cancellationToken);
        if (setting is null)
            return null;

        return new AdminReadEndpoints.Detail(
            kind.Project(setting, fieldPolicy, principal),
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

        if (kind.Parse(request.Fields["value"]) is not { } parsed)
        {
            return AdminDeny.ValidationResult(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["value"] = kind.Invalid
            });
        }

        var setting = await db.EngineSettings
            .FirstOrDefaultAsync(s => s.Key == kind.Key, cancellationToken);
        if (setting is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(request.IfMatch, AdminEditToken.For(setting)))
            return AdminDeny.ConflictResult();

        // The row as this write was prepared against it.
        var id = setting.Id;
        var version = setting.Version;
        var hadValue = setting.Value;
        var wasUpdatedAt = setting.UpdatedAt;

        var value = kind.Text(parsed);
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
            () => ReadAsync(kind, db, fieldPolicy, request.Principal, cancellationToken),
            cancellationToken);
    }
}
