using System.Globalization;
using Dealoware.Domain.Settings;

namespace Dealoware.Application.FieldChecks;

/// <summary>T61 (task document 2.2, 2.4): the four settings of one checked listing write or start.</summary>
/// <param name="ListingContactCheck">Whether the contact rules refuse; off, the outside adapters do not look for hidden contact details either.</param>
/// <param name="JevOn">The second lock of Jev.</param>
/// <param name="ModelOn">The second lock of the AI model.</param>
/// <param name="DailyCalls">The calls a UTC day for each outside adapter.</param>
public sealed record FieldCheckSwitches(bool ListingContactCheck, bool JevOn, bool ModelOn, int DailyCalls)
{
    public bool IsOn(string adapter) => adapter switch
    {
        Domain.FieldChecks.FieldCheckAdapters.Jev => JevOn,
        Domain.FieldChecks.FieldCheckAdapters.Model => ModelOn,
        _ => false
    };
}

/// <summary>
/// T61 (E1.8, E3.12, A6, task document 2.2, 2.4): the engine's one handle on the field checks' five
/// settings (<see cref="FieldCheckSetting"/>). Each write reads them once, so a change acts on the
/// next write. A contact check is on, and an outside service off, for a missing row and for a value
/// that is not allowed; the copy says so of the second at most once a minute.
/// </summary>
public sealed class FieldCheckSettings
{
    private readonly FieldCheckWarnings _warnings;

    public FieldCheckSettings(FieldCheckWarnings warnings)
    {
        _warnings = warnings;
    }

    /// <summary>
    /// Whether offer terms, and a strategy's accepted terms, are checked for contact details: one
    /// read of the setting's row through <paramref name="settings"/>, the caller's own.
    /// </summary>
    public async Task<bool> OfferTermsContactCheckAsync(IEngineSettingRepository settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        const string key = FieldCheckSetting.OfferTermsContactCheckKey;
        var value = await settings.GetValueAsync(key, cancellationToken);
        WarnIfBad(key, value);
        return FieldCheckSetting.ContactCheckFrom(value);
    }

    /// <summary>The four settings of a checked listing write or start, by one read.</summary>
    public async Task<FieldCheckSwitches> ForListingsAsync(IEngineSettingRepository settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var values = await settings.GetValuesAsync(FieldCheckSetting.ListingKeys, cancellationToken);
        foreach (var key in FieldCheckSetting.ListingKeys)
            WarnIfBad(key, values.GetValueOrDefault(key));

        return new FieldCheckSwitches(
            FieldCheckSetting.ContactCheckFrom(values.GetValueOrDefault(FieldCheckSetting.ListingContactCheckKey)),
            FieldCheckSetting.ServiceFrom(values.GetValueOrDefault(FieldCheckSetting.JevKey)),
            FieldCheckSetting.ServiceFrom(values.GetValueOrDefault(FieldCheckSetting.ModelKey)),
            FieldCheckSetting.DailyCallsFrom(values.GetValueOrDefault(FieldCheckSetting.DailyCallsKey)));
    }

    private void WarnIfBad(string key, string? value)
    {
        if (value is null || FieldCheckSetting.IsValue(key, value))
            return;
        _warnings.BadSetting(key, FieldCheckSetting.IsContactCheckKey(key)
            ? FieldCheckSetting.On
            : FieldCheckSetting.IsServiceKey(key)
                ? FieldCheckSetting.Off
                : FieldCheckSetting.DailyCallsDefault.ToString(CultureInfo.InvariantCulture));
    }
}
