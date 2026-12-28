using System.Globalization;
using Dealoware.Domain.Settings;

namespace Dealoware.Application.FieldChecks;

/// <summary>T61 (task document 2.4): the three settings of one checked write.</summary>
/// <param name="JevOn">The second lock of Jev.</param>
/// <param name="ModelOn">The second lock of the AI model.</param>
/// <param name="DailyCalls">The calls a UTC day for each outside adapter.</param>
public sealed record FieldCheckSwitches(bool JevOn, bool ModelOn, int DailyCalls)
{
    public bool IsOn(string adapter) => adapter switch
    {
        Domain.FieldChecks.FieldCheckAdapters.Jev => JevOn,
        Domain.FieldChecks.FieldCheckAdapters.Model => ModelOn,
        _ => false
    };
}

/// <summary>
/// T61 (E1.8, A6, task document 2.4): the engine's one handle on the field checks' three settings
/// (<see cref="FieldCheckSetting"/>). Each write reads them once, so a change acts on the next
/// write. An outside service is off for a missing row and for a value that is not allowed; the copy
/// says so of the second at most once a minute.
/// </summary>
public sealed class FieldCheckSettings
{
    private readonly FieldCheckWarnings _warnings;

    public FieldCheckSettings(FieldCheckWarnings warnings)
    {
        _warnings = warnings;
    }

    /// <summary>The three settings of a checked write, by one read.</summary>
    public async Task<FieldCheckSwitches> ReadAsync(IEngineSettingRepository settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var values = await settings.GetValuesAsync(FieldCheckSetting.Keys, cancellationToken);
        foreach (var key in FieldCheckSetting.Keys)
            WarnIfBad(key, values.GetValueOrDefault(key));

        return new FieldCheckSwitches(
            FieldCheckSetting.ServiceFrom(values.GetValueOrDefault(FieldCheckSetting.JevKey)),
            FieldCheckSetting.ServiceFrom(values.GetValueOrDefault(FieldCheckSetting.ModelKey)),
            FieldCheckSetting.DailyCallsFrom(values.GetValueOrDefault(FieldCheckSetting.DailyCallsKey)));
    }

    private void WarnIfBad(string key, string? value)
    {
        if (value is null || FieldCheckSetting.IsValue(key, value))
            return;
        _warnings.BadSetting(key, FieldCheckSetting.IsServiceKey(key)
            ? FieldCheckSetting.Off
            : FieldCheckSetting.DailyCallsDefault.ToString(CultureInfo.InvariantCulture));
    }
}
